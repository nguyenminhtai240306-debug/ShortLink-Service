using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using ShortLinkService.Data;
using ShortLinkService.DTOs;
using ShortLinkService.Entities;
using ShortLinkService.Validators;

namespace ShortLinkService.Services;

public class LinkService : IShortLinkService
{
    private const string Alphabet = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const int DefaultCodeLength = 6;
    private const int MaxPageSize = 100;
    private const int MaxCreateRetries = 5;

    private readonly AppDbContext _dbContext;
    private readonly IShortLinkCache _cache;
    private readonly ILogger<LinkService> _logger;

    public LinkService(AppDbContext dbContext, IShortLinkCache cache, ILogger<LinkService> logger)
    {
        _dbContext = dbContext;
        _cache = cache;
        _logger = logger;
    }

    public async Task<List<ShortLinkResponse>> GetAllAsync(
        string baseUrl,
        UserContext currentUser,
        string? search = null,
        string? status = null,
        string? sort = null,
        bool onlyMine = false)
    {
        var query = BuildFilteredQuery(currentUser, search, status, sort, onlyMine);

        var items = await query.Include(x => x.OwnerUser).ToListAsync();
        if (items.Count == 0)
        {
            return new List<ShortLinkResponse>();
        }

        var dailyClicksMap = await GetDailyClicksMapAsync(items.Select(x => x.Id).ToList());

        return items
            .Select(item => MapToResponse(item, baseUrl, dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7]))
            .ToList();
    }

    public async Task<PagedShortLinksResponse> GetPagedAsync(
        string baseUrl,
        UserContext currentUser,
        int page = 1,
        int pageSize = 10,
        string? search = null,
        string? status = null,
        string? sort = null,
        bool onlyMine = false)
    {
        var normalizedPageSize = Math.Clamp(pageSize, 1, MaxPageSize);
        var query = BuildFilteredQuery(currentUser, search, status, sort, onlyMine);

        var totalItems = await query.CountAsync();
        var totalPages = totalItems == 0 ? 1 : (int)Math.Ceiling(totalItems / (double)normalizedPageSize);
        var normalizedPage = Math.Clamp(page, 1, totalPages);

        var items = await query
            .Include(x => x.OwnerUser)
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .ToListAsync();

        var dailyClicksMap = items.Count > 0
            ? await GetDailyClicksMapAsync(items.Select(x => x.Id).ToList())
            : new Dictionary<int, int[]>();

        return new PagedShortLinksResponse
        {
            Items = items
                .Select(item => MapToResponse(item, baseUrl, dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7]))
                .ToList(),
            Page = normalizedPage,
            PageSize = normalizedPageSize,
            TotalItems = totalItems,
            TotalPages = totalPages
        };
    }

    public async Task<ShortLinkSummaryResponse> GetSummaryAsync(UserContext currentUser, bool onlyMine = false)
    {
        var query = ApplyScopeFilter(_dbContext.ShortLinks.AsNoTracking(), currentUser, onlyMine);

        var totalLinks = await query.CountAsync();
        if (totalLinks == 0)
        {
            return new ShortLinkSummaryResponse();
        }

        var activeLinks = await query.CountAsync(x => x.IsActive);
        var totalClicks = await query.SumAsync(x => (long)x.ClickCount);
        var topLink = await query
            .OrderByDescending(x => x.ClickCount)
            .ThenByDescending(x => x.CreatedAt)
            .Select(x => new { x.ShortCode, x.ClickCount })
            .FirstOrDefaultAsync();

        return new ShortLinkSummaryResponse
        {
            TotalLinks = totalLinks,
            TotalClicks = totalClicks,
            ActiveLinks = activeLinks,
            PausedLinks = totalLinks - activeLinks,
            TopLinkCode = topLink?.ShortCode,
            TopLinkClicks = topLink?.ClickCount ?? 0
        };
    }

    public async Task<ShortCodeAvailabilityResponse> CheckShortCodeAvailabilityAsync(string shortCode, int? excludeId = null)
    {
        var code = (shortCode ?? string.Empty).Trim();

        if (code.Length < 3)
        {
            return new ShortCodeAvailabilityResponse
            {
                ShortCode = code,
                IsValid = false,
                IsAvailable = false,
                Message = $"Mã rút gọn chưa đủ 3 ký tự (hiện tại {code.Length}/3–40 ký tự)."
            };
        }

        if (code.Length > 40)
        {
            return new ShortCodeAvailabilityResponse
            {
                ShortCode = code,
                IsValid = false,
                IsAvailable = false,
                Message = $"Mã rút gọn vượt quá 40 ký tự (hiện tại {code.Length}/40 ký tự)."
            };
        }

        if (!ShortLinkValidationRules.IsValidShortCodeFormat(code))
        {
            return new ShortCodeAvailabilityResponse
            {
                ShortCode = code,
                IsValid = false,
                IsAvailable = false,
                Message = "Mã chỉ được gồm chữ không dấu (a-z, A-Z), số (0-9), dấu gạch ngang (-) hoặc gạch dưới (_)."
            };
        }

        if (!ShortLinkValidationRules.IsNotReservedCode(code))
        {
            return new ShortCodeAvailabilityResponse
            {
                ShortCode = code,
                IsValid = false,
                IsAvailable = false,
                Message = $"Mã '{code}' trùng với đường dẫn hệ thống. Vui lòng chọn mã khác."
            };
        }

        var exists = await _dbContext.ShortLinks
            .AsNoTracking()
            .AnyAsync(x => x.ShortCode == code && (!excludeId.HasValue || x.Id != excludeId.Value));

        if (exists)
        {
            var suggested = await SuggestAvailableShortCodeAsync(code);
            return new ShortCodeAvailabilityResponse
            {
                ShortCode = code,
                IsValid = true,
                IsAvailable = false,
                Message = $"Mã '{code}' đã tồn tại.",
                SuggestedShortCode = suggested
            };
        }

        return new ShortCodeAvailabilityResponse
        {
            ShortCode = code,
            IsValid = true,
            IsAvailable = true,
            Message = $"Mã '{code}' chưa tồn tại — có thể sử dụng!"
        };
    }

    public async Task<ServiceResult<ShortLinkResponse>> GetByIdAsync(int id, string baseUrl, UserContext currentUser)
    {
        var item = await _dbContext.ShortLinks
            .AsNoTracking()
            .Include(x => x.OwnerUser)
            .FirstOrDefaultAsync(x => x.Id == id);

        if (item is null)
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: $"Không tìm thấy liên kết với Id = {id}.", StatusCode: 404);
        }

        if (!CanAccess(item, currentUser))
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "Bạn không có quyền xem liên kết của người dùng khác.", StatusCode: 403);
        }

        var dailyClicksMap = await GetDailyClicksMapAsync(new List<int> { item.Id });
        return new ServiceResult<ShortLinkResponse>(true, Data: MapToResponse(item, baseUrl, dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7]), StatusCode: 200);
    }

    public async Task<ServiceResult<ShortLinkStatsResponse>> GetStatsAsync(int id, UserContext currentUser)
    {
        var item = await _dbContext.ShortLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (item is null)
        {
            return new ServiceResult<ShortLinkStatsResponse>(false, ErrorMessage: $"Không tìm thấy liên kết với Id = {id}.", StatusCode: 404);
        }

        if (!CanAccess(item, currentUser))
        {
            return new ServiceResult<ShortLinkStatsResponse>(false, ErrorMessage: "Bạn không có quyền xem thống kê liên kết của người dùng khác.", StatusCode: 403);
        }

        var dailyClicksMap = await GetDailyClicksMapAsync(new List<int> { item.Id });
        var counts = dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7];

        var todayUtc = DateTime.UtcNow.Date;
        var last7Days = new List<DailyClickStat>(7);
        for (int i = 0; i < 7; i++)
        {
            var date = todayUtc.AddDays(i - 6);
            last7Days.Add(new DailyClickStat
            {
                Date = date.ToString("yyyy-MM-dd"),
                Clicks = counts[i]
            });
        }

        return new ServiceResult<ShortLinkStatsResponse>(true, Data: new ShortLinkStatsResponse
        {
            Id = item.Id,
            ShortCode = item.ShortCode,
            OriginalUrl = item.OriginalUrl,
            TotalClicks = item.ClickCount,
            Last7Days = last7Days
        }, StatusCode: 200);
    }

    public async Task<ServiceResult<ShortLinkResponse>> CreateAsync(CreateShortLinkRequest request, string baseUrl, UserContext currentUser)
    {
        var originalUrl = request.OriginalUrl.Trim();
        if (!ShortLinkValidationRules.IsValidHttpUrl(originalUrl))
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "URL gốc không hợp lệ. URL phải bắt đầu bằng http:// hoặc https://.", StatusCode: 400);
        }

        var isCustomAlias = !string.IsNullOrWhiteSpace(request.ShortCode);
        string shortCode;

        if (isCustomAlias)
        {
            shortCode = request.ShortCode!.Trim();
            var aliasError = ValidateShortCode(shortCode);
            if (aliasError is not null)
            {
                return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: aliasError, StatusCode: 400);
            }

            var exists = await _dbContext.ShortLinks.AnyAsync(x => x.ShortCode == shortCode);
            if (exists)
            {
                var suggested = await SuggestAvailableShortCodeAsync(shortCode);
                _logger.LogWarning("Tạo link thất bại: mã rút gọn {ShortCode} đã tồn tại. Gợi ý: {SuggestedCode}", shortCode, suggested);
                return new ServiceResult<ShortLinkResponse>(
                    false,
                    ErrorMessage: $"Mã rút gọn '{shortCode}' đã tồn tại. Bạn có thể dùng mã gợi ý '{suggested}'.",
                    StatusCode: 409,
                    SuggestedShortCode: suggested);
            }
        }
        else
        {
            shortCode = await GenerateUniqueCodeAsync();
        }

        var ownerUsername = await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == currentUser.UserId)
            .Select(u => u.Username)
            .FirstOrDefaultAsync();

        // Bảo vệ chống trùng kể cả khi nhiều request tạo đồng thời (race condition với UNIQUE INDEX SQL Server)
        for (int attempt = 0; attempt < MaxCreateRetries; attempt++)
        {
            var entity = new ShortLink
            {
                ShortCode = shortCode,
                OriginalUrl = originalUrl,
                Title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim(),
                ExpiresAt = NormalizeExpiresAt(request.ExpiresAt),
                OwnerUserId = currentUser.UserId > 0 ? currentUser.UserId : null,
                IsActive = true,
                ClickCount = 0,
                CreatedAt = DateTime.UtcNow
            };

            _dbContext.ShortLinks.Add(entity);
            try
            {
                await _dbContext.SaveChangesAsync();

                await _cache.SetAsync(ToCachedItem(entity));
                _logger.LogInformation("UserId={UserId} đã tạo ShortLink Id={Id}, ShortCode={ShortCode} -> {OriginalUrl}", currentUser.UserId, entity.Id, entity.ShortCode, entity.OriginalUrl);

                var response = MapToResponse(entity, baseUrl, new int[7], ownerUsername);
                return new ServiceResult<ShortLinkResponse>(true, Data: response, StatusCode: 201);
            }
            catch (DbUpdateException ex)
            {
                _dbContext.Entry(entity).State = EntityState.Detached;

                if (isCustomAlias)
                {
                    var suggested = await SuggestAvailableShortCodeAsync(shortCode);
                    _logger.LogWarning(ex, "Xung đột đồng thời khi tạo alias tùy chỉnh {ShortCode}. Gợi ý: {SuggestedCode}", shortCode, suggested);
                    return new ServiceResult<ShortLinkResponse>(
                        false,
                        ErrorMessage: $"Mã rút gọn '{shortCode}' vừa được sử dụng. Bạn có thể dùng mã gợi ý '{suggested}'.",
                        StatusCode: 409,
                        SuggestedShortCode: suggested);
                }

                _logger.LogWarning(ex, "Mã tự sinh {ShortCode} bị xung đột đồng thời (lần {Attempt}), tự sinh mã khác...", shortCode, attempt + 1);
                shortCode = await GenerateUniqueCodeAsync();
            }
        }

        return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "Không thể sinh mã rút gọn duy nhất lúc này. Vui lòng thử lại.", StatusCode: 500);
    }

    public async Task<ServiceResult<PublicShortenResponse>> CreatePublicAsync(PublicShortenRequest request, string baseUrl)
    {
        var originalUrl = request.OriginalUrl.Trim();
        if (!ShortLinkValidationRules.IsValidHttpUrl(originalUrl))
        {
            return new ServiceResult<PublicShortenResponse>(false, ErrorMessage: "URL gốc không hợp lệ. URL phải bắt đầu bằng http:// hoặc https://.", StatusCode: 400);
        }

        var expiresAt = DateTime.UtcNow.AddDays(7);
        var shortCode = await GenerateUniqueCodeAsync();

        for (int attempt = 0; attempt < MaxCreateRetries; attempt++)
        {
            var entity = new ShortLink
            {
                ShortCode = shortCode,
                OriginalUrl = originalUrl,
                Title = null,
                ExpiresAt = expiresAt,
                OwnerUserId = null,
                IsActive = true,
                ClickCount = 0,
                CreatedAt = DateTime.UtcNow
            };

            _dbContext.ShortLinks.Add(entity);
            try
            {
                await _dbContext.SaveChangesAsync();
                await _cache.SetAsync(ToCachedItem(entity));

                _logger.LogInformation("Khách vãng lai tạo link nhanh ShortCode={ShortCode} -> {OriginalUrl} (hết hạn {ExpiresAt})", entity.ShortCode, entity.OriginalUrl, expiresAt);

                return new ServiceResult<PublicShortenResponse>(true, Data: new PublicShortenResponse
                {
                    ShortCode = entity.ShortCode,
                    ShortUrl = $"{baseUrl.TrimEnd('/')}/{entity.ShortCode}",
                    OriginalUrl = entity.OriginalUrl,
                    ExpiresAt = expiresAt
                }, StatusCode: 201);
            }
            catch (DbUpdateException ex)
            {
                _dbContext.Entry(entity).State = EntityState.Detached;
                _logger.LogWarning(ex, "Xung đột mã tự sinh cho khách vãng lai ({ShortCode}), thử lại lần {Attempt}...", shortCode, attempt + 1);
                shortCode = await GenerateUniqueCodeAsync();
            }
        }

        return new ServiceResult<PublicShortenResponse>(false, ErrorMessage: "Không thể sinh mã rút gọn lúc này. Vui lòng thử lại.", StatusCode: 500);
    }

    public async Task<ServiceResult<ShortLinkResponse>> UpdateAsync(int id, UpdateShortLinkRequest request, string baseUrl, UserContext currentUser)
    {
        var entity = await _dbContext.ShortLinks
            .Include(x => x.OwnerUser)
            .FirstOrDefaultAsync(x => x.Id == id);

        if (entity is null)
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: $"Không tìm thấy liên kết với Id = {id}.", StatusCode: 404);
        }

        if (!CanAccess(entity, currentUser))
        {
            _logger.LogWarning("Từ chối cập nhật (403): UserId={UserId} cố sửa link Id={Id} của OwnerUserId={OwnerId}", currentUser.UserId, id, entity.OwnerUserId);
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "Bạn không có quyền chỉnh sửa liên kết của người dùng khác.", StatusCode: 403);
        }

        var originalUrl = request.OriginalUrl.Trim();
        if (!ShortLinkValidationRules.IsValidHttpUrl(originalUrl))
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "URL gốc không hợp lệ. URL phải bắt đầu bằng http:// hoặc https://.", StatusCode: 400);
        }

        var shortCode = request.ShortCode.Trim();
        var aliasError = ValidateShortCode(shortCode);
        if (aliasError is not null)
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: aliasError, StatusCode: 400);
        }

        var duplicateExists = await _dbContext.ShortLinks.AnyAsync(x => x.Id != id && x.ShortCode == shortCode);
        if (duplicateExists)
        {
            var suggested = await SuggestAvailableShortCodeAsync(shortCode);
            return new ServiceResult<ShortLinkResponse>(
                false,
                ErrorMessage: $"Mã rút gọn '{shortCode}' đã được sử dụng bởi liên kết khác. Gợi ý: '{suggested}'.",
                StatusCode: 409,
                SuggestedShortCode: suggested);
        }

        var previousShortCode = entity.ShortCode;

        entity.OriginalUrl = originalUrl;
        entity.ShortCode = shortCode;
        entity.Title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim();
        entity.ExpiresAt = NormalizeExpiresAt(request.ExpiresAt);
        if (request.IsActive.HasValue)
        {
            entity.IsActive = request.IsActive.Value;
        }

        try
        {
            await _dbContext.SaveChangesAsync();
        }
        catch (DbUpdateException ex)
        {
            var suggested = await SuggestAvailableShortCodeAsync(shortCode);
            _logger.LogWarning(ex, "Xung đột đồng thời khi cập nhật ShortCode={ShortCode} cho Id={Id}", shortCode, id);
            return new ServiceResult<ShortLinkResponse>(
                false,
                ErrorMessage: $"Mã rút gọn '{shortCode}' vừa được sử dụng bởi liên kết khác. Gợi ý: '{suggested}'.",
                StatusCode: 409,
                SuggestedShortCode: suggested);
        }

        if (!string.Equals(previousShortCode, entity.ShortCode, StringComparison.OrdinalIgnoreCase))
        {
            await _cache.RemoveAsync(previousShortCode);
        }
        await _cache.SetAsync(ToCachedItem(entity));

        _logger.LogInformation("UserId={UserId} đã cập nhật ShortLink Id={Id}, ShortCode={ShortCode}", currentUser.UserId, entity.Id, entity.ShortCode);

        var dailyClicksMap = await GetDailyClicksMapAsync(new List<int> { entity.Id });
        var response = MapToResponse(entity, baseUrl, dailyClicksMap.GetValueOrDefault(entity.Id) ?? new int[7]);
        return new ServiceResult<ShortLinkResponse>(true, Data: response, StatusCode: 200);
    }

    public async Task<ServiceResult<ShortLinkResponse>> ToggleStatusAsync(int id, string baseUrl, UserContext currentUser)
    {
        var entity = await _dbContext.ShortLinks
            .Include(x => x.OwnerUser)
            .FirstOrDefaultAsync(x => x.Id == id);

        if (entity is null)
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: $"Không tìm thấy liên kết với Id = {id}.", StatusCode: 404);
        }

        if (!CanAccess(entity, currentUser))
        {
            _logger.LogWarning("Từ chối đổi trạng thái (403): UserId={UserId} cố thao tác link Id={Id} của OwnerUserId={OwnerId}", currentUser.UserId, id, entity.OwnerUserId);
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "Bạn không có quyền thay đổi trạng thái liên kết của người dùng khác.", StatusCode: 403);
        }

        entity.IsActive = !entity.IsActive;
        await _dbContext.SaveChangesAsync();

        await _cache.RemoveAsync(entity.ShortCode);

        _logger.LogInformation("UserId={UserId} đã đổi trạng thái ShortLink Id={Id} ({ShortCode}) -> IsActive={IsActive}", currentUser.UserId, entity.Id, entity.ShortCode, entity.IsActive);

        var dailyClicksMap = await GetDailyClicksMapAsync(new List<int> { entity.Id });
        return new ServiceResult<ShortLinkResponse>(true, Data: MapToResponse(entity, baseUrl, dailyClicksMap.GetValueOrDefault(entity.Id) ?? new int[7]), StatusCode: 200);
    }

    public async Task<ServiceResult<bool>> DeleteAsync(int id, UserContext currentUser)
    {
        var entity = await _dbContext.ShortLinks.FirstOrDefaultAsync(x => x.Id == id);
        if (entity is null)
        {
            return new ServiceResult<bool>(false, ErrorMessage: $"Không tìm thấy liên kết với Id = {id}.", StatusCode: 404);
        }

        if (!CanAccess(entity, currentUser))
        {
            _logger.LogWarning("Từ chối xóa (403): UserId={UserId} cố xóa link Id={Id} của OwnerUserId={OwnerId}", currentUser.UserId, id, entity.OwnerUserId);
            return new ServiceResult<bool>(false, ErrorMessage: "Bạn không có quyền xóa liên kết của người dùng khác.", StatusCode: 403);
        }

        var deletedCode = entity.ShortCode;
        _dbContext.ShortLinks.Remove(entity);
        await _dbContext.SaveChangesAsync();

        await _cache.RemoveAsync(deletedCode);

        _logger.LogInformation("UserId={UserId} đã xóa ShortLink Id={Id} ({ShortCode})", currentUser.UserId, entity.Id, deletedCode);
        return new ServiceResult<bool>(true, Data: true, StatusCode: 204);
    }

    public async Task<RedirectResult> ResolveAndTrackClickAsync(string shortCode, string? ipAddress, string? userAgent, string? referer)
    {
        // Bước 1: Kiểm tra Redis Cache trước (Cache-Aside)
        var cached = await _cache.GetByCodeAsync(shortCode);
        if (cached is not null)
        {
            if (!cached.IsActive)
            {
                _logger.LogWarning("Redirect bị chặn (410 Inactive - Cache): mã {ShortCode} đang tạm ngưng", shortCode);
                return new RedirectResult(false, null, RedirectFailureReason.Inactive);
            }

            if (cached.ExpiresAt.HasValue && cached.ExpiresAt.Value < DateTime.UtcNow)
            {
                _logger.LogWarning("Redirect bị chặn (410 Expired - Cache): mã {ShortCode} đã hết hạn lúc {ExpiresAt}", shortCode, cached.ExpiresAt);
                return new RedirectResult(false, null, RedirectFailureReason.Expired);
            }

            await TrackClickForCachedLinkAsync(cached.Id, ipAddress, userAgent, referer);
            _logger.LogInformation("Redirect (Cache HIT) {ShortCode} -> {OriginalUrl} (IP={IpAddress})", cached.ShortCode, cached.OriginalUrl, ipAddress ?? "unknown");
            return new RedirectResult(true, cached.OriginalUrl);
        }

        // Bước 2: Cache MISS -> truy vấn SQL Server rồi nạp lại vào Redis
        var entity = await _dbContext.ShortLinks.FirstOrDefaultAsync(x => x.ShortCode == shortCode);
        if (entity is null)
        {
            _logger.LogWarning("Redirect thất bại (404): không tìm thấy mã rút gọn {ShortCode}", shortCode);
            return new RedirectResult(false, null, RedirectFailureReason.NotFound);
        }

        await _cache.SetAsync(ToCachedItem(entity));

        if (!entity.IsActive)
        {
            _logger.LogWarning("Redirect bị chặn (410 Inactive): mã {ShortCode} đang tạm ngưng", shortCode);
            return new RedirectResult(false, null, RedirectFailureReason.Inactive);
        }

        if (entity.ExpiresAt.HasValue && entity.ExpiresAt.Value < DateTime.UtcNow)
        {
            _logger.LogWarning("Redirect bị chặn (410 Expired): mã {ShortCode} đã hết hạn lúc {ExpiresAt}", shortCode, entity.ExpiresAt);
            return new RedirectResult(false, null, RedirectFailureReason.Expired);
        }

        entity.ClickCount += 1;
        _dbContext.ClickLogs.Add(new ClickLog
        {
            ShortLinkId = entity.Id,
            ClickedAt = DateTime.UtcNow,
            IpAddress = Truncate(ipAddress, 64),
            UserAgent = Truncate(userAgent, 512),
            Referer = Truncate(referer, 1024)
        });

        await _dbContext.SaveChangesAsync();

        _logger.LogInformation("Redirect (Cache MISS) {ShortCode} -> {OriginalUrl} (TotalClicks={ClickCount}, IP={IpAddress})", entity.ShortCode, entity.OriginalUrl, entity.ClickCount, ipAddress ?? "unknown");

        return new RedirectResult(true, entity.OriginalUrl);
    }

    private static bool CanAccess(ShortLink entity, UserContext currentUser)
    {
        return currentUser.IsAdmin || entity.OwnerUserId == currentUser.UserId;
    }

    private static IQueryable<ShortLink> ApplyScopeFilter(IQueryable<ShortLink> query, UserContext currentUser, bool onlyMine)
    {
        if (!currentUser.IsAdmin || onlyMine)
        {
            return query.Where(x => x.OwnerUserId == currentUser.UserId);
        }

        return query;
    }

    private IQueryable<ShortLink> BuildFilteredQuery(UserContext currentUser, string? search, string? status, string? sort, bool onlyMine)
    {
        var query = ApplyScopeFilter(_dbContext.ShortLinks.AsNoTracking(), currentUser, onlyMine);

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x =>
                x.ShortCode.Contains(term) ||
                x.OriginalUrl.Contains(term) ||
                (x.Title != null && x.Title.Contains(term)) ||
                (currentUser.IsAdmin && x.OwnerUser != null && x.OwnerUser.Username.Contains(term)));
        }

        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(x => x.IsActive);
        }
        else if (string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(x => !x.IsActive);
        }

        return string.Equals(sort, "most_clicks", StringComparison.OrdinalIgnoreCase)
            ? query.OrderByDescending(x => x.ClickCount).ThenByDescending(x => x.CreatedAt)
            : query.OrderByDescending(x => x.CreatedAt);
    }

    private async Task TrackClickForCachedLinkAsync(int shortLinkId, string? ipAddress, string? userAgent, string? referer)
    {
        if (_dbContext.Database.IsRelational())
        {
            await _dbContext.ShortLinks
                .Where(x => x.Id == shortLinkId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.ClickCount, s => s.ClickCount + 1));
        }
        else
        {
            var entity = await _dbContext.ShortLinks.FirstOrDefaultAsync(x => x.Id == shortLinkId);
            if (entity is not null)
            {
                entity.ClickCount += 1;
            }
        }

        _dbContext.ClickLogs.Add(new ClickLog
        {
            ShortLinkId = shortLinkId,
            ClickedAt = DateTime.UtcNow,
            IpAddress = Truncate(ipAddress, 64),
            UserAgent = Truncate(userAgent, 512),
            Referer = Truncate(referer, 1024)
        });

        await _dbContext.SaveChangesAsync();
    }

    private static CachedShortLink ToCachedItem(ShortLink entity) =>
        new(entity.Id, entity.ShortCode, entity.OriginalUrl, entity.IsActive, entity.ExpiresAt);

    private async Task<Dictionary<int, int[]>> GetDailyClicksMapAsync(List<int> linkIds)
    {
        var todayUtc = DateTime.UtcNow.Date;
        var startDateUtc = todayUtc.AddDays(-6);

        var grouped = await _dbContext.ClickLogs
            .AsNoTracking()
            .Where(c => linkIds.Contains(c.ShortLinkId) && c.ClickedAt >= startDateUtc)
            .GroupBy(c => new { c.ShortLinkId, Date = c.ClickedAt.Date })
            .Select(g => new { g.Key.ShortLinkId, g.Key.Date, Count = g.Count() })
            .ToListAsync();

        var result = new Dictionary<int, int[]>();
        foreach (var id in linkIds)
        {
            result[id] = new int[7];
        }

        foreach (var row in grouped)
        {
            var dayIndex = (int)(row.Date - startDateUtc).TotalDays;
            if (dayIndex is >= 0 and < 7 && result.TryGetValue(row.ShortLinkId, out var arr))
            {
                arr[dayIndex] = row.Count;
            }
        }

        return result;
    }

    private async Task<string> GenerateUniqueCodeAsync()
    {
        int[] lengths = [DefaultCodeLength, 7, 8, 10];
        foreach (var length in lengths)
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                var code = GenerateRandomCode(length);
                if (ShortLinkValidationRules.IsNotReservedCode(code) &&
                    !await _dbContext.ShortLinks.AnyAsync(x => x.ShortCode == code))
                {
                    return code;
                }
            }
        }

        while (true)
        {
            var fallback = GenerateRandomCode(12);
            if (!await _dbContext.ShortLinks.AnyAsync(x => x.ShortCode == fallback))
            {
                return fallback;
            }
        }
    }

    private async Task<string> SuggestAvailableShortCodeAsync(string baseCode)
    {
        var prefix = baseCode.Length > 34 ? baseCode[..34] : baseCode;

        for (int suffix = 2; suffix <= 9; suffix++)
        {
            var candidate = $"{prefix}-{suffix}";
            if (ShortLinkValidationRules.IsValidShortCodeFormat(candidate) &&
                ShortLinkValidationRules.IsNotReservedCode(candidate) &&
                !await _dbContext.ShortLinks.AnyAsync(x => x.ShortCode == candidate))
            {
                return candidate;
            }
        }

        for (int attempt = 0; attempt < 10; attempt++)
        {
            var candidate = $"{prefix}-{GenerateRandomCode(4)}";
            if (ShortLinkValidationRules.IsValidShortCodeFormat(candidate) &&
                ShortLinkValidationRules.IsNotReservedCode(candidate) &&
                !await _dbContext.ShortLinks.AnyAsync(x => x.ShortCode == candidate))
            {
                return candidate;
            }
        }

        return await GenerateUniqueCodeAsync();
    }

    private static string GenerateRandomCode(int length)
    {
        var chars = new char[length];
        for (int i = 0; i < length; i++)
        {
            chars[i] = Alphabet[RandomNumberGenerator.GetInt32(Alphabet.Length)];
        }
        return new string(chars);
    }

    private static string? ValidateShortCode(string code)
    {
        if (!ShortLinkValidationRules.IsValidShortCodeFormat(code))
        {
            return "Mã rút gọn chỉ được gồm chữ cái, số, dấu gạch ngang (-) hoặc gạch dưới (_), dài từ 3 đến 40 ký tự.";
        }

        if (!ShortLinkValidationRules.IsNotReservedCode(code))
        {
            return $"Mã '{code}' trùng với đường dẫn hệ thống. Vui lòng chọn mã khác.";
        }

        return null;
    }

    private static DateTime? NormalizeExpiresAt(DateTime? expiresAt)
    {
        if (!expiresAt.HasValue) return null;

        var dt = expiresAt.Value;
        if (dt.TimeOfDay == TimeSpan.Zero)
        {
            return DateTime.SpecifyKind(dt.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
        }

        return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
    }

    private static ShortLinkResponse MapToResponse(ShortLink entity, string baseUrl, int[] dailyClicks, string? overrideOwnerUsername = null)
    {
        return new ShortLinkResponse
        {
            Id = entity.Id,
            ShortCode = entity.ShortCode,
            ShortUrl = $"{baseUrl.TrimEnd('/')}/{entity.ShortCode}",
            OriginalUrl = entity.OriginalUrl,
            Title = entity.Title,
            Clicks = entity.ClickCount,
            IsActive = entity.IsActive,
            CreatedAt = entity.CreatedAt,
            ExpiresAt = entity.ExpiresAt,
            OwnerUserId = entity.OwnerUserId,
            OwnerUsername = overrideOwnerUsername ?? entity.OwnerUser?.Username,
            DailyClicks = dailyClicks
        };
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
