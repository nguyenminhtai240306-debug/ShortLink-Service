using System.Net;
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
        // Chặn đếm click ảo khi trình duyệt (Chrome/Edge) tự tải trước ngầm (Prefetch / Prerender)
        // lúc người dùng mới dán URL lên thanh địa chỉ mà chưa bấm Enter
        if (IsBrowserPrefetchOrPrerenderRequest(Request))
        {
            Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
            return NoContent();
        }

        var ipAddress = HttpContext.Connection.RemoteIpAddress?.ToString();
        var userAgent = Request.Headers.UserAgent.ToString();
        var referer = Request.Headers.Referer.ToString();

        var result = await _linkService.ResolveAndTrackClickAsync(shortCode, ipAddress, userAgent, referer);

        if (!result.Success)
        {
            var (statusCode, badge, title, description, accentColor, accentBg) = result.Reason switch
            {
                RedirectFailureReason.Inactive => (
                    StatusCodes.Status410Gone,
                    "410 · TẠM NGƯNG",
                    "Liên kết đang tạm ngưng hoạt động",
                    "Chủ sở hữu hoặc quản trị viên đã tạm thời vô hiệu hóa liên kết rút gọn này.",
                    "#d97706",
                    "#fef3c7"
                ),
                RedirectFailureReason.Expired => (
                    StatusCodes.Status410Gone,
                    "410 · ĐÃ HẾT HẠN",
                    "Liên kết đã hết hạn sử dụng",
                    "Liên kết rút gọn này đã quá thời hạn hoạt động và không còn khả dụng.",
                    "#e11d48",
                    "#ffe4e6"
                ),
                _ => (
                    StatusCodes.Status404NotFound,
                    "404 · KHÔNG TÌM THẤY",
                    "Không tìm thấy liên kết rút gọn",
                    $"Mã rút gọn '/{shortCode}' không tồn tại hoặc đã bị xóa khỏi hệ thống.",
                    "#4f46e5",
                    "#e0e7ff"
                )
            };

            // Nếu mở trực tiếp trên trình duyệt (Accept chứa text/html) -> trả trang HTML thông báo gọn đẹp có nút về trang chủ
            var accept = Request.Headers.Accept.ToString();
            if (accept.Contains("text/html", StringComparison.OrdinalIgnoreCase))
            {
                var html = BuildStatusHtmlPage(shortCode, badge, title, description, accentColor, accentBg);
                return new ContentResult
                {
                    StatusCode = statusCode,
                    ContentType = "text/html; charset=utf-8",
                    Content = html
                };
            }

            // Nếu gọi bằng API client / test / Swagger -> giữ nguyên JSON
            return StatusCode(statusCode, new { message = description });
        }

        // Dùng HTTP 302 (Temporary Redirect) kèm no-store để trình duyệt không cache cứng,
        // đảm bảo mỗi lượt truy cập thật đều đi qua server để đếm chính xác 1 lượt click.
        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        Response.Headers["Pragma"] = "no-cache";
        return Redirect(result.OriginalUrl!);
    }

    private static bool IsBrowserPrefetchOrPrerenderRequest(HttpRequest request)
    {
        var secPurpose = request.Headers["Sec-Purpose"].ToString();
        if (secPurpose.Contains("prefetch", StringComparison.OrdinalIgnoreCase) ||
            secPurpose.Contains("prerender", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var purpose = request.Headers["Purpose"].ToString();
        var xPurpose = request.Headers["X-Purpose"].ToString();
        var xMoz = request.Headers["X-Moz"].ToString();

        return purpose.Contains("prefetch", StringComparison.OrdinalIgnoreCase) ||
               purpose.Contains("preview", StringComparison.OrdinalIgnoreCase) ||
               xPurpose.Contains("prefetch", StringComparison.OrdinalIgnoreCase) ||
               xPurpose.Contains("preview", StringComparison.OrdinalIgnoreCase) ||
               xMoz.Contains("prefetch", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildStatusHtmlPage(
        string shortCode,
        string badge,
        string title,
        string description,
        string accentColor,
        string accentBg)
    {
        var safeCode = WebUtility.HtmlEncode(shortCode);
        var safeBadge = WebUtility.HtmlEncode(badge);
        var safeTitle = WebUtility.HtmlEncode(title);
        var safeDesc = WebUtility.HtmlEncode(description);

        return $@"<!DOCTYPE html>
<html lang=""vi"">
<head>
  <meta charset=""UTF-8"" />
  <meta name=""viewport"" content=""width=device-width, initial-scale=1.0"" />
  <title>{safeTitle} — ShortLink Service</title>
  <style>
    * {{ box-sizing: border-box; margin: 0; padding: 0; }}
    body {{
      font-family: 'Inter', system-ui, -apple-system, BlinkMacSystemFont, 'Segoe UI', sans-serif;
      background: linear-gradient(135deg, #f8fafc 0%, #eef2ff 100%);
      color: #1e293b;
      min-height: 100vh;
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 20px;
    }}
    .card {{
      background: #ffffff;
      border: 1px solid #e2e8f0;
      border-radius: 20px;
      box-shadow: 0 20px 45px -15px rgba(15, 23, 42, 0.12);
      max-width: 460px;
      width: 100%;
      padding: 36px 28px;
      text-align: center;
    }}
    .icon-wrap {{
      width: 64px;
      height: 64px;
      margin: 0 auto 18px;
      border-radius: 18px;
      background: {accentBg};
      color: {accentColor};
      display: flex;
      align-items: center;
      justify-content: center;
    }}
    .badge {{
      display: inline-block;
      padding: 5px 12px;
      border-radius: 999px;
      font-size: 11px;
      font-weight: 700;
      letter-spacing: 0.06em;
      background: {accentBg};
      color: {accentColor};
      margin-bottom: 14px;
    }}
    h1 {{
      font-size: 21px;
      font-weight: 800;
      color: #0f172a;
      margin-bottom: 10px;
      line-height: 1.3;
    }}
    p {{
      font-size: 14px;
      color: #475569;
      line-height: 1.6;
      margin-bottom: 18px;
    }}
    .code-pill {{
      display: inline-block;
      font-family: ui-monospace, SFMono-Regular, Menlo, Monaco, Consolas, monospace;
      font-size: 13px;
      font-weight: 600;
      color: #334155;
      background: #f1f5f9;
      border: 1px solid #e2e8f0;
      padding: 6px 14px;
      border-radius: 10px;
      margin-bottom: 24px;
      word-break: break-all;
    }}
    .btn-home {{
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 8px;
      width: 100%;
      padding: 12px 20px;
      border-radius: 12px;
      background: #4f46e5;
      color: #ffffff;
      font-size: 14px;
      font-weight: 600;
      text-decoration: none;
      transition: background 0.15s ease, transform 0.15s ease;
    }}
    .btn-home:hover {{ background: #4338ca; transform: translateY(-1px); }}
    .footer {{
      margin-top: 18px;
      font-size: 12px;
      color: #94a3b8;
    }}
  </style>
</head>
<body>
  <main class=""card"">
    <div class=""icon-wrap"" aria-hidden=""true"">
      <svg width=""30"" height=""30"" viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round"">
        <path d=""M10 13a5 5 0 0 0 7.54.54l3-3a5 5 0 0 0-7.07-7.07l-1.72 1.71""/>
        <path d=""M14 11a5 5 0 0 0-7.54-.54l-3 3a5 5 0 0 0 7.07 7.07l1.71-1.71""/>
        <line x1=""2"" y1=""2"" x2=""22"" y2=""22""/>
      </svg>
    </div>
    <span class=""badge"">{safeBadge}</span>
    <h1>{safeTitle}</h1>
    <p>{safeDesc}</p>
    <div class=""code-pill"">/{safeCode}</div>
    <a href=""/"" class=""btn-home"">
      <svg width=""16"" height=""16"" viewBox=""0 0 24 24"" fill=""none"" stroke=""currentColor"" stroke-width=""2.2"" stroke-linecap=""round"" stroke-linejoin=""round"">
        <path d=""m3 9 9-7 9 7v11a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z""/>
        <polyline points=""9 22 9 12 15 12 15 22""/>
      </svg>
      Quay về trang chủ
    </a>
    <div class=""footer"">ShortLink Service · Dịch vụ rút gọn URL</div>
  </main>
</body>
</html>";
    }
}
