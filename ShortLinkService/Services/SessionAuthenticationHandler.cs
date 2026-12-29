using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using ShortLinkService.DTOs;

namespace ShortLinkService.Services;

public static class SessionAuthDefaults
{
    public const string AuthenticationScheme = "SessionAuth";
    public const string CookieName = ".ShortLink.Session";

    public const string KeyUserId = "Auth:UserId";
    public const string KeyUsername = "Auth:Username";
    public const string KeyEmail = "Auth:Email";
    public const string KeyRole = "Auth:Role";
}

public static class SessionAuthHelper
{
    public static void SignIn(ISession session, UserProfileDto user)
    {
        session.Clear();
        session.SetInt32(SessionAuthDefaults.KeyUserId, user.Id);
        session.SetString(SessionAuthDefaults.KeyUsername, user.Username);
        session.SetString(SessionAuthDefaults.KeyEmail, user.Email);
        session.SetString(SessionAuthDefaults.KeyRole, user.Role);
    }

    public static void SignOut(HttpContext httpContext)
    {
        httpContext.Session.Clear();
        httpContext.Response.Cookies.Delete(SessionAuthDefaults.CookieName, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = httpContext.Request.IsHttps,
            Path = "/"
        });
    }
}

public class SessionAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    public SessionAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : base(options, logger, encoder)
    {
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        await Context.Session.LoadAsync();

        var userId = Context.Session.GetInt32(SessionAuthDefaults.KeyUserId);
        var username = Context.Session.GetString(SessionAuthDefaults.KeyUsername);
        var email = Context.Session.GetString(SessionAuthDefaults.KeyEmail);
        var role = Context.Session.GetString(SessionAuthDefaults.KeyRole);

        if (!userId.HasValue || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(role))
        {
            return AuthenticateResult.NoResult();
        }

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, userId.Value.ToString()),
            new(ClaimTypes.Name, username),
            new(ClaimTypes.Email, email ?? string.Empty),
            new(ClaimTypes.Role, role)
        };

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        var principal = new ClaimsPrincipal(identity);
        var ticket = new AuthenticationTicket(principal, Scheme.Name);

        return AuthenticateResult.Success(ticket);
    }

    protected override async Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.ContentType = "application/json; charset=utf-8";
        await Response.WriteAsJsonAsync(new
        {
            message = "Bạn chưa đăng nhập hoặc phiên đăng nhập (Session) đã hết hạn."
        });
    }

    protected override async Task HandleForbiddenAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status403Forbidden;
        Response.ContentType = "application/json; charset=utf-8";
        await Response.WriteAsJsonAsync(new
        {
            message = "Truy cập bị từ chối (403 Forbidden). Bạn không có quyền thực hiện thao tác này."
        });
    }
}
