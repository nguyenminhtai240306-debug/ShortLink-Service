using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShortLinkService.Services;

namespace ShortLinkService.Controllers;

[ApiController]
[AllowAnonymous]
public class RedirectController : ControllerBase
{
    private readonly IShortLinkService _linkService;

    public RedirectController(IShortLinkService linkService)
    {
        _linkService = linkService;
    }

    /// <summary>
    /// Chuyển hướng (HTTP 302) từ mã rút gọn sang URL gốc và ghi nhận lượt click
    /// </summary>
    [HttpGet("/{shortCode:regex(^[[a-zA-Z0-9_-]]{{3,40}}$)}")]
    [ProducesResponseType(StatusCodes.Status302Found)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status410Gone)]
    public async Task<IActionResult> RedirectToOriginalUrl(string shortCode)
    {
        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        var userAgent = Request.Headers.UserAgent.ToString();
        var referer = Request.Headers.Referer.ToString();

        var result = await _linkService.ResolveAndTrackClickAsync(shortCode, ipAddress, userAgent, referer);

        if (!result.Success)
        {
            return result.Reason switch
            {
                RedirectFailureReason.Inactive => StatusCode(StatusCodes.Status410Gone, new { message = "Liên kết này đang tạm ngưng hoạt động." }),
                RedirectFailureReason.Expired => StatusCode(StatusCodes.Status410Gone, new { message = "Liên kết này đã hết hạn sử dụng." }),
                _ => NotFound(new { message = $"Không tìm thấy mã rút gọn '{shortCode}'." })
            };
        }

        // Dùng HTTP 302 (Temporary Redirect) để trình duyệt không cache cứng,
        // đảm bảo mỗi lượt truy cập đều đi qua server để đếm lượt click chính xác.
        return Redirect(result.OriginalUrl!);
    }
}
