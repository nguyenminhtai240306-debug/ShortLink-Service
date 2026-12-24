using ShortLinkService.DTOs;

namespace ShortLinkService.Services;

public enum RedirectFailureReason
{
    None,
    NotFound,
    Inactive,
    Expired
}

public record RedirectResult(bool Success, string? OriginalUrl, RedirectFailureReason Reason = RedirectFailureReason.None);

public record ServiceResult<T>(
    bool Success,
    T? Data = default,
    string? ErrorMessage = null,
    int StatusCode = 200,
    string? SuggestedShortCode = null);

public interface IShortLinkService
{
    Task<List<ShortLinkResponse>> GetAllAsync(string baseUrl, string? search = null, string? status = null, string? sort = null);
    Task<PagedShortLinksResponse> GetPagedAsync(string baseUrl, int page = 1, int pageSize = 10, string? search = null, string? status = null, string? sort = null);
    Task<ShortLinkSummaryResponse> GetSummaryAsync();
    Task<ShortCodeAvailabilityResponse> CheckShortCodeAvailabilityAsync(string shortCode, int? excludeId = null);
    Task<ShortLinkResponse?> GetByIdAsync(int id, string baseUrl);
    Task<ShortLinkStatsResponse?> GetStatsAsync(int id);
    Task<ServiceResult<ShortLinkResponse>> CreateAsync(CreateShortLinkRequest request, string baseUrl);
    Task<ServiceResult<ShortLinkResponse>> UpdateAsync(int id, UpdateShortLinkRequest request, string baseUrl);
    Task<ShortLinkResponse?> ToggleStatusAsync(int id, string baseUrl);
    Task<bool> DeleteAsync(int id);
    Task<RedirectResult> ResolveAndTrackClickAsync(string shortCode, string? ipAddress, string? userAgent, string? referer);
}
