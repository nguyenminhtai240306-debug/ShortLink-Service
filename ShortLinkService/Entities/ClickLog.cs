namespace ShortLinkService.Entities;

public class ClickLog
{
    public long Id { get; set; }

    public int ShortLinkId { get; set; }

    /// <summary>
    /// Thời điểm người dùng click (UTC)
    /// </summary>
    public DateTime ClickedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Địa chỉ IP của người truy cập (tùy chọn)
    /// </summary>
    public string? IpAddress { get; set; }

    /// <summary>
    /// Thông tin trình duyệt/thiết bị (tùy chọn)
    /// </summary>
    public string? UserAgent { get; set; }

    /// <summary>
    /// Trang nguồn dẫn tới link (tùy chọn)
    /// </summary>
    public string? Referer { get; set; }

    public ShortLink ShortLink { get; set; } = null!;
}
