using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using ShortLinkService.DTOs;
using ShortLinkService.Entities;
using ShortLinkService.Services;

namespace ShortLinkService.Controllers;

[ApiController]
[Authorize]
[Route("api/links")]
public class LinksController : ControllerBase
{
    private readonly IShortLinkService _linkService;

    public LinksController(IShortLinkService linkService)
    {
        _linkService = linkService;
    }

    /// <summary>
    /// Lấy danh sách link (User chỉ thấy link của mình; Admin thấy tất cả hoặc lọc onlyMine=true)
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(List<ShortLinkResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<List<ShortLinkResponse>>> GetAll(
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? sort = null,
        [FromQuery] bool onlyMine = false)
    {
        var items = await _linkService.GetAllAsync(GetBaseUrl(), GetCurrentUser(), search, status, sort, onlyMine);
        return Ok(items);
    }

    /// <summary>
    /// Lấy danh sách link có phân trang trực tiếp trên SQL Server (tự động lọc theo quyền User/Admin)
    /// </summary>
    [HttpGet("paged")]
    [ProducesResponseType(typeof(PagedShortLinksResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<PagedShortLinksResponse>> GetPaged(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] string? sort = null,
        [FromQuery] bool onlyMine = false)
    {
        var result = await _linkService.GetPagedAsync(GetBaseUrl(), GetCurrentUser(), page, pageSize, search, status, sort, onlyMine);
        return Ok(result);
    }

    /// <summary>
    /// Lấy thống kê KPI tổng quan trực tiếp từ SQL Server (theo quyền User/Admin)
    /// </summary>
    [HttpGet("summary")]
    [ProducesResponseType(typeof(ShortLinkSummaryResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ShortLinkSummaryResponse>> GetSummary([FromQuery] bool onlyMine = false)
    {
        var summary = await _linkService.GetSummaryAsync(GetCurrentUser(), onlyMine);
        return Ok(summary);
    }

    /// <summary>
    /// Kiểm tra nhanh mã rút gọn có hợp lệ (3–40 ký tự) và đã tồn tại toàn hệ thống hay chưa
    /// </summary>
    [HttpGet("check-code")]
    [ProducesResponseType(typeof(ShortCodeAvailabilityResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<ShortCodeAvailabilityResponse>> CheckCode(
        [FromQuery] string code = "",
        [FromQuery] int? excludeId = null)
    {
        var result = await _linkService.CheckShortCodeAvailabilityAsync(code, excludeId);
        return Ok(result);
    }

    /// <summary>
    /// Lấy thông tin chi tiết 1 link theo Id (chỉ chủ sở hữu hoặc Admin)
    /// </summary>
    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShortLinkResponse>> GetById(int id)
    {
        var result = await _linkService.GetByIdAsync(id, GetBaseUrl(), GetCurrentUser());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Lấy thống kê lượt click 7 ngày gần nhất của 1 link (chỉ chủ sở hữu hoặc Admin)
    /// </summary>
    [HttpGet("{id:int}/stats")]
    [ProducesResponseType(typeof(ShortLinkStatsResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShortLinkStatsResponse>> GetStats(int id)
    {
        var result = await _linkService.GetStatsAsync(id, GetCurrentUser());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Tạo mới một link rút gọn (tự động gắn chủ sở hữu là tài khoản đang đăng nhập)
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ShortLinkResponse>> Create([FromBody] CreateShortLinkRequest request)
    {
        var result = await _linkService.CreateAsync(request, GetBaseUrl(), GetCurrentUser());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new
            {
                message = result.ErrorMessage,
                suggestedShortCode = result.SuggestedShortCode
            });
        }

        return CreatedAtAction(nameof(GetById), new { id = result.Data!.Id }, result.Data);
    }

    /// <summary>
    /// [Công khai - Khách vãng lai] Rút gọn URL nhanh không cần đăng nhập (chỉ sinh mã ngẫu nhiên, tự hết hạn sau 7 ngày, có giới hạn Rate Limiting)
    /// </summary>
    [HttpPost("public")]
    [AllowAnonymous]
    [EnableRateLimiting("PublicShorten")]
    [ProducesResponseType(typeof(PublicShortenResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<ActionResult<PublicShortenResponse>> CreatePublic([FromBody] PublicShortenRequest request)
    {
        var result = await _linkService.CreatePublicAsync(request, GetBaseUrl());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        return StatusCode(StatusCodes.Status201Created, result.Data);
    }

    /// <summary>
    /// Cập nhật thông tin link rút gọn (chỉ chủ sở hữu hoặc Admin)
    /// </summary>
    [HttpPut("{id:int}")]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ShortLinkResponse>> Update(int id, [FromBody] UpdateShortLinkRequest request)
    {
        var result = await _linkService.UpdateAsync(id, request, GetBaseUrl(), GetCurrentUser());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new
            {
                message = result.ErrorMessage,
                suggestedShortCode = result.SuggestedShortCode
            });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Bật/tắt nhanh trạng thái hoạt động của link (chỉ chủ sở hữu hoặc Admin)
    /// </summary>
    [HttpPatch("{id:int}/toggle")]
    [ProducesResponseType(typeof(ShortLinkResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ShortLinkResponse>> ToggleStatus(int id)
    {
        var result = await _linkService.ToggleStatusAsync(id, GetBaseUrl(), GetCurrentUser());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Xóa một link rút gọn (chỉ chủ sở hữu hoặc Admin)
    /// </summary>
    [HttpDelete("{id:int}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(int id)
    {
        var result = await _linkService.DeleteAsync(id, GetCurrentUser());
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        return NoContent();
    }

    private string GetBaseUrl() => $"{Request.Scheme}://{Request.Host}";

    private UserContext GetCurrentUser()
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        int.TryParse(userIdClaim, out var userId);
        var isAdmin = User.IsInRole(UserRoles.Admin);
        return new UserContext(userId, isAdmin);
    }
}
