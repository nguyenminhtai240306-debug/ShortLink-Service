using ShortLinkService.DTOs;

namespace ShortLinkService.Services;

public enum RedirectFailureReason
{
    None,
    NotFound,
    Inactive,
    Expired
}

public record UserContext(int UserId, bool IsAdmin);

public record RedirectResult(bool Success, string? OriginalUrl, RedirectFailureReason Reason = RedirectFailureReason.None);

public record ServiceResult<T>(
    bool Success,
    T? Data = default,
    string? ErrorMessage = null,
    int StatusCode = 200,
    string? SuggestedShortCode = null);

public interface IShortLinkService
{
    Task<List<ShortLinkResponse>> GetAllAsync(string baseUrl, UserContext currentUser, string? search = null, string? status = null, string? sort = null, bool onlyMine = false);
    Task<PagedShortLinksResponse> GetPagedAsync(string baseUrl, UserContext currentUser, int page = 1, int pageSize = 10, string? search = null, string? status = null, string? sort = null, bool onlyMine = false);
    Task<ShortLinkSummaryResponse> GetSummaryAsync(UserContext currentUser, bool onlyMine = false);
    Task<ShortCodeAvailabilityResponse> CheckShortCodeAvailabilityAsync(string shortCode, int? excludeId = null);
    Task<ServiceResult<ShortLinkResponse>> GetByIdAsync(int id, string baseUrl, UserContext currentUser);
    Task<ServiceResult<ShortLinkStatsResponse>> GetStatsAsync(int id, UserContext currentUser);
    Task<ServiceResult<ShortLinkResponse>> CreateAsync(CreateShortLinkRequest request, string baseUrl, UserContext currentUser);
    Task<ServiceResult<PublicShortenResponse>> CreatePublicAsync(PublicShortenRequest request, string baseUrl);
    Task<ServiceResult<ShortLinkResponse>> UpdateAsync(int id, UpdateShortLinkRequest request, string baseUrl, UserContext currentUser);
    Task<ServiceResult<ShortLinkResponse>> ToggleStatusAsync(int id, string baseUrl, UserContext currentUser);
    Task<ServiceResult<bool>> DeleteAsync(int id, UserContext currentUser);
    Task<RedirectResult> ResolveAndTrackClickAsync(string shortCode, string? ipAddress, string? userAgent, string? referer);
}
