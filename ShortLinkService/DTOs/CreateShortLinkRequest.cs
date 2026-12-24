namespace ShortLinkService.DTOs;

public class CreateShortLinkRequest
{
    public string OriginalUrl { get; set; } = string.Empty;

    /// <summary>
    /// Mã rút gọn tùy chỉnh (bỏ trống sẽ tự sinh ngẫu nhiên 6 ký tự)
    /// </summary>
    public string? ShortCode { get; set; }

    public string? Title { get; set; }

    public DateTime? ExpiresAt { get; set; }
}

public class PublicShortenRequest
{
    public string OriginalUrl { get; set; } = string.Empty;
}

public class PublicShortenResponse
{
    public string ShortCode { get; set; } = string.Empty;
    public string ShortUrl { get; set; } = string.Empty;
    public string OriginalUrl { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
}
