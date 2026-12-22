namespace ShortLinkService.DTOs;

public class UpdateShortLinkRequest
{
    public string OriginalUrl { get; set; } = string.Empty;

    public string ShortCode { get; set; } = string.Empty;

    public string? Title { get; set; }

    public DateTime? ExpiresAt { get; set; }

    public bool? IsActive { get; set; }
}
