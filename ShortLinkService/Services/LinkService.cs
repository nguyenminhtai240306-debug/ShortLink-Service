using System.Data;
using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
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
    private const string SummaryUsersOnlyCacheKey = "ShortLinkSummary:UsersOnly";
    private const string AdminIdsCacheKey = "ShortLink:AdminUserIds";
    private static readonly TimeSpan SummaryCacheTtl = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan AdminSearchCacheTtl = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan AdminIdsCacheTtl = TimeSpan.FromMinutes(5);
    private static long _adminSearchCacheVersion = 1;

    private readonly AppDbContext _dbContext;
    private readonly IShortLinkCache _cache;
    private readonly ILogger<LinkService> _logger;
    private readonly IMemoryCache? _memoryCache;

    public LinkService(
        AppDbContext dbContext,
        IShortLinkCache cache,
        ILogger<LinkService> logger,
        IMemoryCache? memoryCache = null)
    {
        _dbContext = dbContext;
        _cache = cache;
        _logger = logger;
        _memoryCache = memoryCache;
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
        var requestedPage = Math.Max(1, page);
        var term = string.IsNullOrWhiteSpace(search) ? null : search.Trim();

        if (term is null)
        {
            return await GetUnsearchedPagedAsync(baseUrl, currentUser, requestedPage, normalizedPageSize, status, sort, onlyMine);
        }

        // Cache kết quả tìm kiếm ngắn hạn (20s) tách riêng theo phạm vi:
        // - Admin chọn "Tất cả User": chỉ tìm trong link của các User & khách (không gồm link Admin)
        // - User thường hoặc Admin chọn "Chỉ của tôi": chỉ tìm trong link của chính mình
        var isAdminUsersOnlyScope = currentUser.IsAdmin && !onlyMine;
        string? searchCacheKey = null;
        if (_memoryCache is not null)
        {
            var version = Volatile.Read(ref _adminSearchCacheVersion);
            var scopeKey = isAdminUsersOnlyScope ? $"usersOnly:{currentUser.UserId}" : $"user:{currentUser.UserId}";
            searchCacheKey = $"LinkSearch:v{version}:{scopeKey}:{term.ToLowerInvariant()}:{(status ?? "all").ToLowerInvariant()}:{(sort ?? "newest").ToLowerInvariant()}:{requestedPage}:{normalizedPageSize}:{baseUrl}";
            if (_memoryCache.TryGetValue(searchCacheKey, out PagedShortLinksResponse? cachedSearch) && cachedSearch is not null)
            {
                return cachedSearch;
            }
        }

        // Tìm trước các OwnerUserId khớp tên người dùng trên bảng Users nhỏ (tránh LEFT JOIN Users lên hàng triệu dòng ShortLinks)
        var matchedOwnerIds = isAdminUsersOnlyScope
            ? await _dbContext.Users
                .AsNoTracking()
                .Where(u => u.Id != currentUser.UserId && u.Username.Contains(term))
                .Select(u => u.Id)
                .ToListAsync()
            : new List<int>();

        PagedShortLinksResponse response;

        // Tầng 1 (B-Tree Index Seek ~5-20 ms) áp dụng cho CẢ Admin và User thường (tự động giữ nguyên phạm vi OwnerUserId):
        // 3 nhánh: ShortCode prefix -> OriginalHost prefix (tên miền) -> Title prefix (tên gợi nhớ)
        if (matchedOwnerIds.Count == 0)
        {
            var scopedBase = ApplyStatusFilter(
                ApplyScopeFilter(_dbContext.ShortLinks.AsNoTracking(), currentUser, onlyMine),
                status);

            // Nhánh 1a: ShortCode prefix (IX_ShortLinks_ShortCode)
            if (IsShortCodeSearchCandidate(term))
            {
                var prefixQuery = scopedBase.Where(x => x.ShortCode.StartsWith(term));

                var prefixTotal = await prefixQuery.CountAsync();
                if (prefixTotal > 0)
                {
                    response = await MaterializePagedByDeferredJoinAsync(prefixQuery, sort, prefixTotal, requestedPage, normalizedPageSize, baseUrl);
                    CacheAdminSearchResult(searchCacheKey, response);
                    return response;
                }
            }

            // Nhánh 1b: Tìm theo tên miền gốc chuẩn hóa (IX_ShortLinks_OriginalHost_Covering)
            var hostCandidate = TryExtractHostSearchPrefix(term);
            if (hostCandidate is not null)
            {
                var hostQuery = scopedBase.Where(x => x.OriginalHost != null && x.OriginalHost.StartsWith(hostCandidate));

                var hostTotal = await hostQuery.CountAsync();
                if (hostTotal > 0)
                {
                    response = await MaterializePagedByDeferredJoinAsync(hostQuery, sort, hostTotal, requestedPage, normalizedPageSize, baseUrl);
                    CacheAdminSearchResult(searchCacheKey, response);
                    return response;
                }
            }

            // Nhánh 1c: Tìm theo đầu Tên gợi nhớ / Ghi chú (IX_ShortLinks_Title_Covering)
            var titleQuery = scopedBase.Where(x => x.Title != null && x.Title.StartsWith(term));

            var titleTotal = await titleQuery.CountAsync();
            if (titleTotal > 0)
            {
                response = await MaterializePagedByDeferredJoinAsync(titleQuery, sort, titleTotal, requestedPage, normalizedPageSize, baseUrl);
                CacheAdminSearchResult(searchCacheKey, response);
                return response;
            }
        }

        // Tầng 2 (Tìm chuỗi con nằm giữa URL gốc / Title / ShortCode / Owner):
        // Trên SQL Server dùng truy vấn 1 lượt duy nhất (COUNT(*) OVER() + CHARINDEX + Deferred Join) thay vì quét bảng 2 lần
        if (_dbContext.Database.IsSqlServer())
        {
            response = await SearchPagedSinglePassSqlServerAsync(
                baseUrl, currentUser, requestedPage, normalizedPageSize, term, matchedOwnerIds, status, sort, onlyMine);
            CacheAdminSearchResult(searchCacheKey, response);
            return response;
        }

        // Fallback cho InMemory / SQLite (Unit & Integration Tests)
        var fullQuery = ApplyStatusFilter(
            ApplyScopeFilter(_dbContext.ShortLinks.AsNoTracking(), currentUser, onlyMine)
                .Where(x =>
                    x.ShortCode.Contains(term) ||
                    x.OriginalUrl.Contains(term) ||
                    (x.OriginalHost != null && x.OriginalHost.Contains(term)) ||
                    (x.Title != null && x.Title.Contains(term)) ||
                    (matchedOwnerIds.Count > 0 && x.OwnerUserId.HasValue && matchedOwnerIds.Contains(x.OwnerUserId.Value))),
            status);

        var totalItems = await fullQuery.CountAsync();
        response = await MaterializePagedByDeferredJoinAsync(fullQuery, sort, totalItems, requestedPage, normalizedPageSize, baseUrl);
        CacheAdminSearchResult(searchCacheKey, response);
        return response;
    }

    public async Task<ShortLinkSummaryResponse> GetSummaryAsync(UserContext currentUser, bool onlyMine = false)
    {
        var cacheKey = (!currentUser.IsAdmin || onlyMine)
            ? $"ShortLinkSummary:User:{currentUser.UserId}"
            : SummaryUsersOnlyCacheKey;

        if (_memoryCache is not null && _memoryCache.TryGetValue(cacheKey, out ShortLinkSummaryResponse? cachedSummary) && cachedSummary is not null)
        {
            return cachedSummary;
        }

        var query = ApplyScopeFilter(_dbContext.ShortLinks.AsNoTracking(), currentUser, onlyMine);

        // Gom 3 truy vấn COUNT / COUNT(IsActive) / SUM(ClickCount) thành 1 lượt quét duy nhất trên Covering Index
        var aggregate = await query
            .GroupBy(_ => 1)
            .Select(g => new
            {
                TotalLinks = g.Count(),
                ActiveLinks = g.Sum(x => x.IsActive ? 1 : 0),
                TotalClicks = g.Sum(x => (long)x.ClickCount)
            })
            .FirstOrDefaultAsync();

        ShortLinkSummaryResponse summary;
        if (aggregate is null || aggregate.TotalLinks == 0)
        {
            summary = new ShortLinkSummaryResponse();
        }
        else
        {
            // Lấy TOP 1 trực tiếp từ đỉnh Covering Index IX_ShortLinks_ClickCount_CreatedAt_Id_Covering (< 1 ms)
            var topLink = await query
                .OrderByDescending(x => x.ClickCount)
                .ThenByDescending(x => x.CreatedAt)
                .ThenByDescending(x => x.Id)
                .Select(x => new { x.ShortCode, x.ClickCount })
                .FirstOrDefaultAsync();

            summary = new ShortLinkSummaryResponse
            {
                TotalLinks = aggregate.TotalLinks,
                TotalClicks = aggregate.TotalClicks,
                ActiveLinks = aggregate.ActiveLinks,
                PausedLinks = aggregate.TotalLinks - aggregate.ActiveLinks,
                TopLinkCode = topLink?.ShortCode,
                TopLinkClicks = topLink?.ClickCount ?? 0
            };
        }

        _memoryCache?.Set(cacheKey, summary, SummaryCacheTtl);
        return summary;
    }

    private void CacheAdminSearchResult(string? cacheKey, PagedShortLinksResponse response)
    {
        if (cacheKey is not null && _memoryCache is not null)
        {
            _memoryCache.Set(cacheKey, response, AdminSearchCacheTtl);
        }
    }

    private async Task<bool> IsAdminOwnerAsync(int? ownerUserId)
    {
        if (!ownerUserId.HasValue || ownerUserId.Value <= 0) return false;

        if (_memoryCache is not null && _memoryCache.TryGetValue(AdminIdsCacheKey, out HashSet<int>? cachedAdminIds) && cachedAdminIds is not null)
        {
            return cachedAdminIds.Contains(ownerUserId.Value);
        }

        var adminIds = (await _dbContext.Users
            .AsNoTracking()
            .Where(u => u.Role == UserRoles.Admin)
            .Select(u => u.Id)
            .ToListAsync()).ToHashSet();

        _memoryCache?.Set(AdminIdsCacheKey, adminIds, AdminIdsCacheTtl);
        return adminIds.Contains(ownerUserId.Value);
    }

    private async Task AdjustCachedSummaryOnClickAsync(int? ownerUserId, string shortCode, int newClickCount)
    {
        Interlocked.Increment(ref _adminSearchCacheVersion);
        if (_memoryCache is null) return;

        void AdjustKey(string key)
        {
            if (_memoryCache.TryGetValue(key, out ShortLinkSummaryResponse? cached) && cached is not null)
            {
                var isCurrentTop = !string.IsNullOrEmpty(cached.TopLinkCode) &&
                                   string.Equals(cached.TopLinkCode, shortCode, StringComparison.OrdinalIgnoreCase);

                var topCode = cached.TopLinkCode;
                var topClicks = cached.TopLinkClicks;

                if (isCurrentTop)
                {
                    topClicks = Math.Max(newClickCount, cached.TopLinkClicks + 1);
                }
                else if (newClickCount >= cached.TopLinkClicks)
                {
                    topCode = shortCode;
                    topClicks = newClickCount;
                }

                var updated = new ShortLinkSummaryResponse
                {
                    TotalLinks = cached.TotalLinks,
                    TotalClicks = cached.TotalClicks + 1,
                    ActiveLinks = cached.ActiveLinks,
                    PausedLinks = cached.PausedLinks,
                    TopLinkCode = topCode,
                    TopLinkClicks = topClicks
                };
                _memoryCache.Set(key, updated, SummaryCacheTtl);
            }
        }

        var isAdminLink = await IsAdminOwnerAsync(ownerUserId);
        if (!isAdminLink)
        {
            AdjustKey(SummaryUsersOnlyCacheKey);
        }
        if (ownerUserId.HasValue && ownerUserId.Value > 0)
        {
            AdjustKey($"ShortLinkSummary:User:{ownerUserId.Value}");
        }
    }

    private async Task AdjustCachedSummaryOnToggleAsync(int? ownerUserId, bool isNowActive)
    {
        Interlocked.Increment(ref _adminSearchCacheVersion);
        if (_memoryCache is null) return;

        void AdjustKey(string key)
        {
            if (_memoryCache.TryGetValue(key, out ShortLinkSummaryResponse? cached) && cached is not null)
            {
                var delta = isNowActive ? 1 : -1;
                var updated = new ShortLinkSummaryResponse
                {
                    TotalLinks = cached.TotalLinks,
                    TotalClicks = cached.TotalClicks,
                    ActiveLinks = Math.Clamp(cached.ActiveLinks + delta, 0, cached.TotalLinks),
                    PausedLinks = Math.Clamp(cached.PausedLinks - delta, 0, cached.TotalLinks),
                    TopLinkCode = cached.TopLinkCode,
                    TopLinkClicks = cached.TopLinkClicks
                };
                _memoryCache.Set(key, updated, SummaryCacheTtl);
            }
        }

        var isAdminLink = await IsAdminOwnerAsync(ownerUserId);
        if (!isAdminLink)
        {
            AdjustKey(SummaryUsersOnlyCacheKey);
        }
        if (ownerUserId.HasValue && ownerUserId.Value > 0)
        {
            AdjustKey($"ShortLinkSummary:User:{ownerUserId.Value}");
        }
    }

    private void InvalidateSummaryCache(int? ownerUserId)
    {
        Interlocked.Increment(ref _adminSearchCacheVersion);
        if (_memoryCache is null) return;
        _memoryCache.Remove(SummaryUsersOnlyCacheKey);
        if (ownerUserId.HasValue && ownerUserId.Value > 0)
        {
            _memoryCache.Remove($"ShortLinkSummary:User:{ownerUserId.Value}");
        }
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
                OriginalHost = ExtractNormalizedHost(originalUrl),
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
                InvalidateSummaryCache(entity.OwnerUserId);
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

        var expiresAt = DateTime.UtcNow.AddDays(3);
        var shortCode = await GenerateUniqueCodeAsync();

        for (int attempt = 0; attempt < MaxCreateRetries; attempt++)
        {
            var entity = new ShortLink
            {
                ShortCode = shortCode,
                OriginalUrl = originalUrl,
                OriginalHost = ExtractNormalizedHost(originalUrl),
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
                InvalidateSummaryCache(null);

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
        entity.OriginalHost = ExtractNormalizedHost(originalUrl);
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
        InvalidateSummaryCache(entity.OwnerUserId);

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
        // Cập nhật trực tiếp ActiveLinks / PausedLinks trong MemoryCache (O(1), 0 ms)
        // thay vì xóa sạch cache khiến request KPI tiếp theo phải quét lại 1 triệu dòng
        await AdjustCachedSummaryOnToggleAsync(entity.OwnerUserId, entity.IsActive);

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
        var deletedOwnerId = entity.OwnerUserId;
        _dbContext.ShortLinks.Remove(entity);
        await _dbContext.SaveChangesAsync();

        await _cache.RemoveAsync(deletedCode);
        InvalidateSummaryCache(deletedOwnerId);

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

            var (newClickCount, ownerUserId) = await TrackClickForCachedLinkAsync(cached.Id, cached.OwnerUserId, ipAddress, userAgent, referer);
            await AdjustCachedSummaryOnClickAsync(ownerUserId, cached.ShortCode, newClickCount);
            _logger.LogInformation("Redirect (Cache HIT) {ShortCode} -> {OriginalUrl} (TotalClicks={ClickCount}, IP={IpAddress})", cached.ShortCode, cached.OriginalUrl, newClickCount, ipAddress ?? "unknown");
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
        await AdjustCachedSummaryOnClickAsync(entity.OwnerUserId, entity.ShortCode, entity.ClickCount);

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
            // User thường HOẶC Admin đang chọn "Chỉ của tôi" -> chỉ hiển thị link của chính mình
            return query.Where(x => x.OwnerUserId == currentUser.UserId);
        }

        // Admin đang chọn "Tất cả User" -> chỉ hiển thị link của các User & khách vãng lai (loại trừ link của Admin)
        return query.Where(x => x.OwnerUserId == null || x.OwnerUserId != currentUser.UserId);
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

        return ApplyStatusAndSort(query, status, sort);
    }

    private static IQueryable<ShortLink> ApplyStatusFilter(IQueryable<ShortLink> query, string? status)
    {
        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return query.Where(x => x.IsActive);
        }
        if (string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            return query.Where(x => !x.IsActive);
        }
        return query;
    }

    private static IQueryable<ShortLink> ApplySort(IQueryable<ShortLink> query, string? sort, bool descending = true)
    {
        if (string.Equals(sort, "most_clicks", StringComparison.OrdinalIgnoreCase))
        {
            return descending
                ? query.OrderByDescending(x => x.ClickCount).ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                : query.OrderBy(x => x.ClickCount).ThenBy(x => x.CreatedAt).ThenBy(x => x.Id);
        }

        return descending
            ? query.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            : query.OrderBy(x => x.CreatedAt).ThenBy(x => x.Id);
    }

    private static IQueryable<ShortLink> ApplyStatusAndSort(IQueryable<ShortLink> query, string? status, string? sort)
    {
        return ApplySort(ApplyStatusFilter(query, status), sort, descending: true);
    }

    private async Task<PagedShortLinksResponse> GetUnsearchedPagedAsync(
        string baseUrl,
        UserContext currentUser,
        int requestedPage,
        int pageSize,
        string? status,
        string? sort,
        bool onlyMine)
    {
        var filteredQuery = ApplyStatusFilter(
            ApplyScopeFilter(_dbContext.ShortLinks.AsNoTracking(), currentUser, onlyMine),
            status);

        // Tận dụng tổng số link (TotalLinks / ActiveLinks / PausedLinks) đã nằm sẵn trong RAM Cache KPI
        // để tránh chạy lại COUNT(*) trên 1 triệu dòng mỗi lần người dùng bấm lật trang
        var totalItems = TryGetCachedScopeCount(currentUser, onlyMine, status)
                         ?? await filteredQuery.CountAsync();
        return await MaterializePagedByDeferredJoinAsync(filteredQuery, sort, totalItems, requestedPage, pageSize, baseUrl);
    }

    private int? TryGetCachedScopeCount(UserContext currentUser, bool onlyMine, string? status)
    {
        if (_memoryCache is null) return null;

        var summaryKey = (!currentUser.IsAdmin || onlyMine)
            ? $"ShortLinkSummary:User:{currentUser.UserId}"
            : SummaryUsersOnlyCacheKey;

        if (!_memoryCache.TryGetValue(summaryKey, out ShortLinkSummaryResponse? cached) || cached is null)
        {
            return null;
        }

        if (string.IsNullOrWhiteSpace(status) || string.Equals(status, "all", StringComparison.OrdinalIgnoreCase))
        {
            return cached.TotalLinks;
        }

        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            return cached.ActiveLinks;
        }

        if (string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            return cached.PausedLinks;
        }

        return null;
    }

    /// <summary>
    /// Kỹ thuật Deferred Join (Late Row Lookup) kết hợp Reverse-Offset cho nửa sau bảng:
    /// - Bước 1: chỉ lấy đúng 10 Id từ Covering Index (nếu nhảy quá nửa tổng số trang sẽ tự đảo chiều ORDER BY
    ///   để đếm ngược từ cuối bảng lên -> trang cuối cùng nhanh ngang trang 1, chỉ ~5-10 ms!).
    /// - Bước 2: tải đầy đủ cột + OwnerUser cho đúng 10 Id bằng Primary Key Seek.
    /// </summary>
    private async Task<PagedShortLinksResponse> MaterializePagedByDeferredJoinAsync(
        IQueryable<ShortLink> filteredQuery,
        string? sort,
        int totalItems,
        int requestedPage,
        int pageSize,
        string baseUrl)
    {
        var totalPages = totalItems == 0 ? 1 : (int)Math.Ceiling(totalItems / (double)pageSize);
        var normalizedPage = Math.Clamp(requestedPage, 1, totalPages);

        if (totalItems == 0)
        {
            return new PagedShortLinksResponse
            {
                Items = new List<ShortLinkResponse>(),
                Page = 1,
                PageSize = pageSize,
                TotalItems = 0,
                TotalPages = 1
            };
        }

        var skip = (normalizedPage - 1) * pageSize;
        var take = Math.Min(pageSize, totalItems - skip);

        List<int> pageIds;
        if (skip > totalItems / 2)
        {
            // Reverse-Offset: nhảy sang nửa sau -> đảo chiều Index để chỉ phải bỏ qua phần nhỏ tính từ cuối lên
            var reverseSkip = totalItems - (skip + take);
            pageIds = await ApplySort(filteredQuery, sort, descending: false)
                .Select(x => x.Id)
                .Skip(reverseSkip)
                .Take(take)
                .ToListAsync();
            pageIds.Reverse();
        }
        else
        {
            pageIds = await ApplySort(filteredQuery, sort, descending: true)
                .Select(x => x.Id)
                .Skip(skip)
                .Take(take)
                .ToListAsync();
        }

        var orderedItems = await FetchOrderedItemsByIdsAsync(pageIds);
        var dailyClicksMap = orderedItems.Count > 0
            ? await GetDailyClicksMapAsync(pageIds)
            : new Dictionary<int, int[]>();

        return new PagedShortLinksResponse
        {
            Items = orderedItems
                .Select(item => MapToResponse(item, baseUrl, dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7]))
                .ToList(),
            Page = normalizedPage,
            PageSize = pageSize,
            TotalItems = totalItems,
            TotalPages = totalPages
        };
    }

    private async Task<List<ShortLink>> FetchOrderedItemsByIdsAsync(List<int> pageIds)
    {
        if (pageIds.Count == 0) return new List<ShortLink>();

        var rows = await _dbContext.ShortLinks
            .AsNoTracking()
            .Include(x => x.OwnerUser)
            .Where(x => pageIds.Contains(x.Id))
            .ToListAsync();

        var map = rows.ToDictionary(x => x.Id);
        var ordered = new List<ShortLink>(pageIds.Count);
        foreach (var id in pageIds)
        {
            if (map.TryGetValue(id, out var item))
            {
                ordered.Add(item);
            }
        }

        return ordered;
    }

    /// <summary>
    /// Đọc tổng số dòng chính xác của bảng ShortLinks trong O(1) (< 1 ms) từ SQL Server partition metadata.
    /// </summary>
    private async Task<int?> GetFastTableRowCountAsync()
    {
        try
        {
            var conn = _dbContext.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT CAST(ISNULL(SUM(row_count), 0) AS BIGINT) FROM sys.dm_db_partition_stats WHERE object_id = OBJECT_ID(N'dbo.ShortLinks') AND index_id IN (0, 1)";
                var scalar = await cmd.ExecuteScalarAsync();
                if (scalar is not null && scalar != DBNull.Value)
                {
                    return Convert.ToInt32(scalar);
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Không thể đọc sys.dm_db_partition_stats, fallback về COUNT(*).");
        }

        return null;
    }

    /// <summary>
    /// Tìm kiếm chuỗi con 1 lượt duy nhất trên SQL Server (COUNT(*) OVER() + CHARINDEX + Deferred Join),
    /// bỏ qua LEFT JOIN Users và không quét lại bảng 2 lần.
    /// </summary>
    private async Task<PagedShortLinksResponse> SearchPagedSinglePassSqlServerAsync(
        string baseUrl,
        UserContext currentUser,
        int requestedPage,
        int pageSize,
        string term,
        List<int> matchedOwnerIds,
        string? status,
        string? sort,
        bool onlyMine)
    {
        var conditions = new List<string>();
        var scopeLimited = !currentUser.IsAdmin || onlyMine;
        if (scopeLimited)
        {
            conditions.Add("s.OwnerUserId = @scopeOwnerId");
        }
        else
        {
            // Admin chọn "Tất cả User" -> chỉ tìm trong link của các User & khách (loại trừ link của Admin)
            conditions.Add("(s.OwnerUserId IS NULL OR s.OwnerUserId <> @excludeAdminId)");
        }

        if (string.Equals(status, "active", StringComparison.OrdinalIgnoreCase))
        {
            conditions.Add("s.IsActive = 1");
        }
        else if (string.Equals(status, "paused", StringComparison.OrdinalIgnoreCase))
        {
            conditions.Add("s.IsActive = 0");
        }

        var searchClauses = new List<string>
        {
            "CHARINDEX(@term, s.ShortCode) > 0",
            "CHARINDEX(@term, s.OriginalUrl) > 0",
            "(s.Title IS NOT NULL AND CHARINDEX(@term, s.Title) > 0)"
        };

        if (matchedOwnerIds.Count > 0)
        {
            var ownerParamNames = matchedOwnerIds.Select((_, idx) => $"@owner{idx}").ToList();
            searchClauses.Add($"s.OwnerUserId IN ({string.Join(", ", ownerParamNames)})");
        }

        conditions.Add($"({string.Join(" OR ", searchClauses)})");

        var whereSql = string.Join(" AND ", conditions);
        var orderBySql = string.Equals(sort, "most_clicks", StringComparison.OrdinalIgnoreCase)
            ? "s.ClickCount DESC, s.CreatedAt DESC, s.Id DESC"
            : "s.CreatedAt DESC, s.Id DESC";

        async Task<(List<int> ids, int total)> RunSinglePassAsync(int pageToFetch)
        {
            var ids = new List<int>(pageSize);
            var total = 0;
            var offset = (pageToFetch - 1) * pageSize;

            var conn = _dbContext.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = $@"
SELECT s.Id, COUNT(*) OVER() AS TotalCount
FROM dbo.ShortLinks AS s
WHERE {whereSql}
ORDER BY {orderBySql}
OFFSET @offset ROWS FETCH NEXT @pageSize ROWS ONLY
OPTION (RECOMPILE);";

                void AddParam(string name, object value, DbType dbType)
                {
                    var p = cmd.CreateParameter();
                    p.ParameterName = name;
                    p.Value = value;
                    p.DbType = dbType;
                    cmd.Parameters.Add(p);
                }

                AddParam("@term", term, DbType.String);
                AddParam("@offset", offset, DbType.Int32);
                AddParam("@pageSize", pageSize, DbType.Int32);
                if (scopeLimited)
                {
                    AddParam("@scopeOwnerId", currentUser.UserId, DbType.Int32);
                }
                else
                {
                    AddParam("@excludeAdminId", currentUser.UserId, DbType.Int32);
                }
                for (int i = 0; i < matchedOwnerIds.Count; i++)
                {
                    AddParam($"@owner{i}", matchedOwnerIds[i], DbType.Int32);
                }

                await using var reader = await cmd.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    ids.Add(reader.GetInt32(0));
                    total = reader.GetInt32(1);
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }

            return (ids, total);
        }

        var (pageIds, totalItems) = await RunSinglePassAsync(requestedPage);
        var normalizedPage = requestedPage;

        // Nếu người dùng nhập số trang vượt quá tổng số trang kết quả tìm kiếm -> tự động lùi về trang cuối
        if (pageIds.Count == 0 && requestedPage > 1)
        {
            var (_, firstTotal) = await RunSinglePassAsync(1);
            totalItems = firstTotal;
            if (totalItems > 0)
            {
                normalizedPage = (int)Math.Ceiling(totalItems / (double)pageSize);
                (pageIds, totalItems) = await RunSinglePassAsync(normalizedPage);
            }
            else
            {
                normalizedPage = 1;
            }
        }

        var totalPages = totalItems == 0 ? 1 : (int)Math.Ceiling(totalItems / (double)pageSize);
        if (totalItems == 0)
        {
            return new PagedShortLinksResponse
            {
                Items = new List<ShortLinkResponse>(),
                Page = 1,
                PageSize = pageSize,
                TotalItems = 0,
                TotalPages = 1
            };
        }

        var orderedItems = await FetchOrderedItemsByIdsAsync(pageIds);
        var dailyClicksMap = orderedItems.Count > 0
            ? await GetDailyClicksMapAsync(pageIds)
            : new Dictionary<int, int[]>();

        return new PagedShortLinksResponse
        {
            Items = orderedItems
                .Select(item => MapToResponse(item, baseUrl, dailyClicksMap.GetValueOrDefault(item.Id) ?? new int[7]))
                .ToList(),
            Page = Math.Clamp(normalizedPage, 1, totalPages),
            PageSize = pageSize,
            TotalItems = totalItems,
            TotalPages = totalPages
        };
    }

    private static bool IsShortCodeSearchCandidate(string term)
    {
        if (term.Length is < 1 or > 40) return false;
        foreach (var ch in term)
        {
            if (!((ch >= 'a' && ch <= 'z') ||
                  (ch >= 'A' && ch <= 'Z') ||
                  (ch >= '0' && ch <= '9') ||
                  ch == '-' || ch == '_'))
            {
                return false;
            }
        }
        return true;
    }

    public static string? ExtractNormalizedHost(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) || string.IsNullOrWhiteSpace(uri.Host))
        {
            return null;
        }

        var host = uri.Host.Trim().ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
        {
            host = host[4..];
        }

        return host.Length <= 255 ? host : host[..255];
    }

    private static string? TryExtractHostSearchPrefix(string term)
    {
        var candidate = term.Trim();
        if (candidate.Length is < 2 or > 255 || candidate.Contains(' '))
        {
            return null;
        }

        // Nếu Admin dán URL đầy đủ nhưng có path/query cụ thể (vd: https://example.com/item-50000)
        // thì để Tầng 2 tìm chính xác trong OriginalUrl thay vì chỉ khớp theo tên miền.
        if (candidate.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            candidate.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            if (!Uri.TryCreate(candidate, UriKind.Absolute, out var uri)) return null;
            var hasSpecificPath = !string.IsNullOrEmpty(uri.AbsolutePath) && uri.AbsolutePath != "/";
            var hasQueryOrFrag = !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment);
            if (hasSpecificPath || hasQueryOrFrag) return null;
            return ExtractNormalizedHost(candidate);
        }

        candidate = candidate.ToLowerInvariant();
        if (candidate.StartsWith("www.", StringComparison.Ordinal))
        {
            candidate = candidate[4..];
        }

        // Nếu có path/query dạng "example.com/item-50000" -> nhường cho Tầng 2 tìm chính xác
        if (candidate.Contains('/') || candidate.Contains('?') || candidate.Contains('#'))
        {
            return null;
        }

        if (candidate.Length < 2) return null;

        foreach (var ch in candidate)
        {
            if (!((ch >= 'a' && ch <= 'z') ||
                  (ch >= '0' && ch <= '9') ||
                  ch == '.' || ch == '-'))
            {
                return null;
            }
        }

        return candidate;
    }

    private async Task<(int NewClickCount, int? OwnerUserId)> TrackClickForCachedLinkAsync(
        int shortLinkId,
        int? cachedOwnerUserId,
        string? ipAddress,
        string? userAgent,
        string? referer)
    {
        int newClickCount = 0;
        int? ownerUserId = cachedOwnerUserId;

        if (_dbContext.Database.IsSqlServer())
        {
            // 1 roundtrip duy nhất trên SQL Server: cộng +1 ClickCount và trả về ngay giá trị mới + OwnerUserId
            var conn = _dbContext.Database.GetDbConnection();
            var shouldClose = conn.State != ConnectionState.Open;
            if (shouldClose) await conn.OpenAsync();
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = @"
UPDATE dbo.ShortLinks
SET ClickCount = ClickCount + 1
OUTPUT INSERTED.ClickCount, INSERTED.OwnerUserId
WHERE Id = @id;";
                var p = cmd.CreateParameter();
                p.ParameterName = "@id";
                p.Value = shortLinkId;
                p.DbType = DbType.Int32;
                cmd.Parameters.Add(p);

                await using var reader = await cmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    newClickCount = reader.GetInt32(0);
                    ownerUserId = reader.IsDBNull(1) ? cachedOwnerUserId : reader.GetInt32(1);
                }
            }
            finally
            {
                if (shouldClose) await conn.CloseAsync();
            }
        }
        else if (_dbContext.Database.IsRelational())
        {
            await _dbContext.ShortLinks
                .Where(x => x.Id == shortLinkId)
                .ExecuteUpdateAsync(setters => setters.SetProperty(s => s.ClickCount, s => s.ClickCount + 1));

            var info = await _dbContext.ShortLinks
                .AsNoTracking()
                .Where(x => x.Id == shortLinkId)
                .Select(x => new { x.ClickCount, x.OwnerUserId })
                .FirstOrDefaultAsync();
            if (info is not null)
            {
                newClickCount = info.ClickCount;
                ownerUserId = info.OwnerUserId;
            }
        }
        else
        {
            var entity = await _dbContext.ShortLinks.FirstOrDefaultAsync(x => x.Id == shortLinkId);
            if (entity is not null)
            {
                entity.ClickCount += 1;
                newClickCount = entity.ClickCount;
                ownerUserId = entity.OwnerUserId;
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
        return (newClickCount, ownerUserId);
    }

    private static CachedShortLink ToCachedItem(ShortLink entity) =>
        new(entity.Id, entity.ShortCode, entity.OriginalUrl, entity.IsActive, entity.ExpiresAt, entity.OwnerUserId);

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
