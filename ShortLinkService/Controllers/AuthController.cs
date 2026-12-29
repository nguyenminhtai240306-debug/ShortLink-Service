using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using ShortLinkService.DTOs;
using ShortLinkService.Entities;
using ShortLinkService.Services;

namespace ShortLinkService.Controllers;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    /// <summary>
    /// Đăng ký tài khoản người dùng mới (vai trò mặc định: User) và khởi tạo Session đăng nhập
    /// </summary>
    [HttpPost("register")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<AuthResponse>> Register([FromBody] RegisterRequest request)
    {
        var result = await _authService.RegisterAsync(request);
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        SessionAuthHelper.SignIn(HttpContext.Session, result.Data!.User);
        return StatusCode(StatusCodes.Status201Created, result.Data);
    }

    /// <summary>
    /// Đăng nhập bằng Username hoặc Email để khởi tạo phiên Session (Cookie HttpOnly)
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(AuthResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<AuthResponse>> Login([FromBody] LoginRequest request)
    {
        var result = await _authService.LoginAsync(request);
        if (!result.Success)
        {
            return StatusCode(result.StatusCode, new { message = result.ErrorMessage });
        }

        SessionAuthHelper.SignIn(HttpContext.Session, result.Data!.User);
        return Ok(result.Data);
    }

    /// <summary>
    /// Đăng xuất (xóa sạch dữ liệu Session phía server và xóa cookie phiên ngay lập tức)
    /// </summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IActionResult Logout()
    {
        SessionAuthHelper.SignOut(HttpContext);
        return NoContent();
    }

    /// <summary>
    /// Lấy thông tin tài khoản hiện đang đăng nhập
    /// </summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(UserProfileDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<UserProfileDto>> Me()
    {
        var userIdClaim = User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (!int.TryParse(userIdClaim, out var userId))
        {
            return Unauthorized();
        }

        var profile = await _authService.GetProfileAsync(userId);
        if (profile is null)
        {
            return Unauthorized();
        }

        return Ok(profile);
    }

    /// <summary>
    /// [Chỉ Admin] Xem danh sách toàn bộ người dùng và tổng số link/click của từng người
    /// </summary>
    [HttpGet("users")]
    [Authorize(Roles = UserRoles.Admin)]
    [ProducesResponseType(typeof(List<AdminUserListItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<List<AdminUserListItemDto>>> GetAllUsers()
    {
        var users = await _authService.GetAllUsersForAdminAsync();
        return Ok(users);
    }

    /// <summary>
    /// [Chỉ Admin] Xem danh sách người dùng có phân trang (mặc định 10 tài khoản/trang) và tìm kiếm theo username/email
    /// </summary>
    [HttpGet("users/paged")]
    [Authorize(Roles = UserRoles.Admin)]
    [ProducesResponseType(typeof(PagedAdminUsersResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedAdminUsersResponse>> GetPagedUsers(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? search = null)
    {
        var result = await _authService.GetPagedUsersForAdminAsync(page, pageSize, search);
        return Ok(result);
    }
}
