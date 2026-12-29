namespace ShortLinkService.Entities;

public class ShortLink
{
    public int Id { get; set; }

    /// <summary>
    /// Mã rút gọn duy nhất (ví dụ: khuyen-mai-2026 hoặc abc123)
    /// </summary>
    public string ShortCode { get; set; } = string.Empty;

    /// <summary>
    /// Đường dẫn gốc đầy đủ (http:// hoặc https://)
    /// </summary>
    public string OriginalUrl { get; set; } = string.Empty;

    /// <summary>
    /// Tên miền chuẩn hóa trích từ URL gốc (ví dụ: youtube.com, github.com) phục vụ tìm kiếm Index Seek nhanh cho Admin
    /// </summary>
    public string? OriginalHost { get; set; }

    /// <summary>
    /// Tên gợi nhớ / ghi chú tùy chọn
    /// </summary>
    public string? Title { get; set; }

    /// <summary>
    /// Tổng số lượt click (lưu kèm để đọc danh sách & KPI nhanh)
    /// </summary>
    public int ClickCount { get; set; } = 0;

    /// <summary>
    /// Trạng thái hoạt động (true = Đang hoạt động, false = Tạm ngưng)
    /// </summary>
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Thời điểm tạo (UTC)
    /// </summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>
    /// Thời điểm hết hạn tùy chọn (UTC)
    /// </summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>
    /// Khóa ngoại tới chủ sở hữu link (null nếu link cũ trước khi bật phân quyền)
    /// </summary>
    public int? OwnerUserId { get; set; }

    public User? OwnerUser { get; set; }

    /// <summary>
    /// Danh sách lịch sử từng lượt click (phục vụ biểu đồ thống kê theo ngày)
    /// </summary>
    public ICollection<ClickLog> ClickLogs { get; set; } = new List<ClickLog>();
}
