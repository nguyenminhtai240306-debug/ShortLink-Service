namespace ShortLinkService.DTOs;

public class ShortLinkResponse
{
    public int Id { get; set; }
    public string ShortCode { get; set; } = string.Empty;
    public string ShortUrl { get; set; } = string.Empty;
    public string OriginalUrl { get; set; } = string.Empty;
    public string? Title { get; set; }
    public int Clicks { get; set; }
    public bool IsActive { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public int? OwnerUserId { get; set; }
    public string? OwnerUsername { get; set; }

    /// <summary>
    /// Mảng 7 số lượt click tương ứng 7 ngày gần nhất (từ 6 ngày trước đến hôm nay)
    /// </summary>
    public int[] DailyClicks { get; set; } = new int[7];
}

public class ShortLinkStatsResponse
{
    public int Id { get; set; }
    public string ShortCode { get; set; } = string.Empty;
    public string OriginalUrl { get; set; } = string.Empty;
    public int TotalClicks { get; set; }
    public List<DailyClickStat> Last7Days { get; set; } = new();
}

public class DailyClickStat
{
    public string Date { get; set; } = string.Empty;
    public int Clicks { get; set; }
}
