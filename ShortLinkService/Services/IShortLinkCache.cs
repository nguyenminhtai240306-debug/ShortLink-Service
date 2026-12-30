namespace ShortLinkService.Services;

public record CachedShortLink(
    int Id,
    string ShortCode,
    string OriginalUrl,
    bool IsActive,
    DateTime? ExpiresAt,
    int? OwnerUserId = null);

public interface IShortLinkCache
{
    Task<CachedShortLink?> GetByCodeAsync(string shortCode);
    Task SetAsync(CachedShortLink link, TimeSpan? expiry = null);
    Task RemoveAsync(string shortCode);
}
