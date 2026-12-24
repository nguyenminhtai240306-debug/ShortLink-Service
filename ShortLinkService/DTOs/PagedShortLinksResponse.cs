namespace ShortLinkService.DTOs;

public class PagedShortLinksResponse
{
    public List<ShortLinkResponse> Items { get; set; } = new();
    public int Page { get; set; }
    public int PageSize { get; set; }
    public int TotalItems { get; set; }
    public int TotalPages { get; set; }
    public bool HasPreviousPage => Page > 1;
    public bool HasNextPage => Page < TotalPages;
}

public class ShortLinkSummaryResponse
{
    public int TotalLinks { get; set; }
    public long TotalClicks { get; set; }
    public int ActiveLinks { get; set; }
    public int PausedLinks { get; set; }
    public string? TopLinkCode { get; set; }
    public int TopLinkClicks { get; set; }
}

public class ShortCodeAvailabilityResponse
{
    public string ShortCode { get; set; } = string.Empty;
    public bool IsValid { get; set; }
    public bool IsAvailable { get; set; }
    public string Message { get; set; } = string.Empty;
    public string? SuggestedShortCode { get; set; }
}
