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

    private readonly AppDbContext _dbContext;
    private readonly IShortLinkCache _cache;
    private readonly ILogger<LinkService> _logger;

    public LinkService(AppDbContext dbContext, IShortLinkCache cache, ILogger<LinkService> logger)
    {
        _dbContext = dbContext;
        _cache = cache;
        _logger = logger;
    }

    public async Task<List<ShortLinkResponse>> GetAllAsync(string baseUrl, string? search = null, string? status = null, string? sort = null)
    {
        var query = _dbContext.ShortLinks.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(x =>
                x.ShortCode.Contains(term) ||
                x.OriginalUrl.Contains(term) ||
                (x.Title != null && x.Title.Contains(term)));
        }

        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(x => x.IsActive);
        }
        else if (string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(x => !x.IsActive);
        }

        query = string.Equals(sort, "most_clicks", StringComparison.OrdinalIgnoreCase)
            ? query.OrderByDescending(x => x.ClickCount).ThenByDescending(x => x.CreatedAt)
            : query.OrderByDescending(x => x.CreatedAt);

        var items = await query.ToListAsync();
        if (items.Count == 0)
        {
            return new List<ShortLinkResponse>();
        }

        var dailyClicksMap = await GetDailyClicksMapAsync(items.Select(x => x.Id).ToList());

        return items
            .Select(item => MapToResponse(item, baseUrl, dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7]))
            .ToList();
    }

    public async Task<ShortLinkResponse?> GetByIdAsync(int id, string baseUrl)
    {
        var item = await _dbContext.ShortLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (item is null) return null;

        var dailyClicksMap = await GetDailyClicksMapAsync(new List<int> { item.Id });
        return MapToResponse(item, baseUrl, dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7]);
    }

    public async Task<ShortLinkStatsResponse?> GetStatsAsync(int id)
    {
        var item = await _dbContext.ShortLinks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id);
        if (item is null) return null;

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

        return new ShortLinkStatsResponse
        {
            Id = item.Id,
            ShortCode = item.ShortCode,
            OriginalUrl = item.OriginalUrl,
            TotalClicks = item.ClickCount,
            Last7Days = last7Days
        };
    }

    public async Task<ServiceResult<ShortLinkResponse>> CreateAsync(CreateShortLinkRequest request, string baseUrl)
    {
        var originalUrl = request.OriginalUrl.Trim();
        if (!ShortLinkValidationRules.IsValidHttpUrl(originalUrl))
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: "URL gốc không hợp lệ. URL phải bắt đầu bằng http:// hoặc https://.", StatusCode: 400);
        }

        string shortCode;
        if (!string.IsNullOrWhiteSpace(request.ShortCode))
        {
            shortCode = request.ShortCode.Trim();
            var aliasError = ValidateShortCode(shortCode);
            if (aliasError is not null)
            {
                return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: aliasError, StatusCode: 400);
            }

            var exists = await _dbContext.ShortLinks.AnyAsync(x => x.ShortCode == shortCode);
            if (exists)
            {
                _logger.LogWarning("Tạo link thất bại: mã rút gọn {ShortCode} đã tồn tại.", shortCode);
                return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: $"Mã rút gọn '{shortCode}' đã tồn tại. Vui lòng chọn mã khác.", StatusCode: 409);
            }
        }
        else
        {
            shortCode = await GenerateUniqueCodeAsync();
        }

        var entity = new ShortLink
        {
            ShortCode = shortCode,
            OriginalUrl = originalUrl,
            Title = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim(),
            ExpiresAt = NormalizeExpiresAt(request.ExpiresAt),
            IsActive = true,
            ClickCount = 0,
            CreatedAt = DateTime.UtcNow
        };

        _dbContext.ShortLinks.Add(entity);
        await _dbContext.SaveChangesAsync();

        await _cache.SetAsync(ToCachedItem(entity));

        _logger.LogInformation("Đã tạo ShortLink Id={Id}, ShortCode={ShortCode} -> {OriginalUrl}", entity.Id, entity.ShortCode, entity.OriginalUrl);

        var response = MapToResponse(entity, baseUrl, new int[7]);
        return new ServiceResult<ShortLinkResponse>(true, Data: response, StatusCode: 201);
    }

    public async Task<ServiceResult<ShortLinkResponse>> UpdateAsync(int id, UpdateShortLinkRequest request, string baseUrl)
    {
        var entity = await _dbContext.ShortLinks.FirstOrDefaultAsync(x => x.Id == id);
        if (entity is null)
        {
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: $"Không tìm thấy liên kết với Id = {id}.", StatusCode: 404);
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
            return new ServiceResult<ShortLinkResponse>(false, ErrorMessage: $"Mã rút gọn '{shortCode}' đã được sử dụng bởi liên kết khác.", StatusCode: 409);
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

        await _dbContext.SaveChangesAsync();

        // Xóa cache mã cũ (nếu đổi alias) và cập nhật cache cho mã mới
        if (!string.Equals(previousShortCode, entity.ShortCode, StringComparison.OrdinalIgnoreCase))
        {
            await _cache.RemoveAsync(previousShortCode);
        }
        await _cache.SetAsync(ToCachedItem(entity));

        _logger.LogInformation("Đã cập nhật ShortLink Id={Id}, ShortCode={ShortCode}", entity.Id, entity.ShortCode);

        var dailyClicksMap = await GetDailyClicksMapAsync(new List<int> { entity.Id });
        var response = MapToResponse(entity, baseUrl, dailyClicksMap.GetValueOrDefault(entity.Id) ?? new int[7]);
        return new ServiceResult<ShortLinkResponse>(true, Data: response, StatusCode: 200);
    }

    public async Task<ShortLinkResponse?> ToggleStatusAsync(int id, string baseUrl)
    {
        var entity = await _dbContext.ShortLinks.FirstOrDefaultAsync(x => x.Id == id);
        if (entity is null) return null;

        entity.IsActive = !entity.IsActive;
        await _dbContext.SaveChangesAsync();

        // Xóa cache ngay để trạng thái tạm ngưng/kích hoạt có hiệu lực tức thì
        await _cache.RemoveAsync(entity.ShortCode);

        _logger.LogInformation("Đã đổi trạng thái ShortLink Id={Id} ({ShortCode}) -> IsActive={IsActive}", entity.Id, entity.ShortCode, entity.IsActive);

        var dailyClicksMap = await GetDailyClicksMapAsync(new List<int> { entity.Id });
        return MapToResponse(entity, baseUrl, dailyClicksMap.GetValueOrDefault(entity.Id) ?? new int[7]);
    }

    public async Task<bool> DeleteAsync(int id)
    {
        var entity = await _dbContext.ShortLinks.FirstOrDefaultAsync(x => x.Id == id);
        if (entity is null) return false;

        var deletedCode = entity.ShortCode;
        _dbContext.ShortLinks.Remove(entity);
        await _dbContext.SaveChangesAsync();

        await _cache.RemoveAsync(deletedCode);

        _logger.LogInformation("Đã xóa ShortLink Id={Id} ({ShortCode})", entity.Id, deletedCode);
        return true;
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
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var code = GenerateRandomCode(DefaultCodeLength);
            if (ShortLinkValidationRules.IsNotReservedCode(code) && !await _dbContext.ShortLinks.AnyAsync(x => x.ShortCode == code))
            {
                return code;
            }
        }

        return GenerateRandomCode(DefaultCodeLength + 2);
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

        // Nếu người dùng chỉ chọn ngày (00:00:00), tính hết hạn vào cuối ngày đó (23:59:59 UTC)
        var dt = expiresAt.Value;
        if (dt.TimeOfDay == TimeSpan.Zero)
        {
            return DateTime.SpecifyKind(dt.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
        }

        return dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
    }

    private static ShortLinkResponse MapToResponse(ShortLink entity, string baseUrl, int[] dailyClicks)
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
            DailyClicks = dailyClicks
        };
    }

    private static string? Truncate(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value)) return value;
        return value.Length <= maxLength ? value : value[..maxLength];
    }
}
