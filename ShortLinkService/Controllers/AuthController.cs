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
    public const string SwaggerAuthCookieName = "shortlink_swagger_token";

    private readonly IAuthService _authService;

    public AuthController(IAuthService authService)
    {
        _authService = authService;
    }

    /// <summary>
    /// Đăng ký tài khoản người dùng mới (vai trò mặc định: User)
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

        // User thường không được mở Swagger -> xóa cookie Swagger nếu còn từ phiên Admin cũ
        Response.Cookies.Delete(SwaggerAuthCookieName, new CookieOptions { Path = "/swagger" });

        return StatusCode(StatusCodes.Status201Created, result.Data);
    }

    /// <summary>
    /// Đăng nhập bằng Username hoặc Email để nhận JWT Bearer Token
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

        // Chỉ cấp cookie HttpOnly truy cập Swagger khi tài khoản là Admin
        if (result.Data!.User.Role == UserRoles.Admin)
        {
            Response.Cookies.Append(SwaggerAuthCookieName, result.Data.Token, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = Request.IsHttps,
                Expires = result.Data.ExpiresAt,
                Path = "/swagger"
            });
        }
        else
        {
            Response.Cookies.Delete(SwaggerAuthCookieName, new CookieOptions { Path = "/swagger" });
        }

        return Ok(result.Data);
    }

    /// <summary>
    /// Đăng xuất (xóa cookie truy cập Swagger của Admin nếu có)
    /// </summary>
    [HttpPost("logout")]
    [AllowAnonymous]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public IActionResult Logout()
    {
        Response.Cookies.Delete(SwaggerAuthCookieName, new CookieOptions { Path = "/swagger" });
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
}
