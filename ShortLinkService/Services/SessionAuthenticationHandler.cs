using System.Collections.Concurrent;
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
    public const string KeySessionToken = "Auth:SessionToken";
    public const string KickedOutContextKey = "Auth:SessionReplaced";
}

/// <summary>
/// Quản lý phiên đăng nhập duy nhất cho mỗi tài khoản (Single Active Session):
/// Khi cùng 1 tài khoản đăng nhập ở thiết bị/trình duyệt mới, token phiên mới sẽ ghi đè token cũ
/// khiến phiên cũ lập tức mất hiệu lực và bị đăng xuất.
/// </summary>
public interface IActiveSessionRegistry
{
    string RegisterNewSession(int userId);
    bool IsActive(int userId, string? sessionToken);
    void ClearIfMatching(int userId, string? sessionToken);
}

public class InMemoryActiveSessionRegistry : IActiveSessionRegistry
{
    private readonly ConcurrentDictionary<int, string> _activeTokens = new();

    public string RegisterNewSession(int userId)
    {
        var token = Guid.NewGuid().ToString("N");
        _activeTokens[userId] = token;
        return token;
    }

    public bool IsActive(int userId, string? sessionToken)
    {
        if (string.IsNullOrEmpty(sessionToken)) return false;
        return _activeTokens.TryGetValue(userId, out var currentToken)
               && string.Equals(currentToken, sessionToken, StringComparison.Ordinal);
    }

    public void ClearIfMatching(int userId, string? sessionToken)
    {
        if (string.IsNullOrEmpty(sessionToken)) return;
        _activeTokens.TryRemove(new KeyValuePair<int, string>(userId, sessionToken));
    }
}

public static class SessionAuthHelper
{
    public static void SignIn(ISession session, UserProfileDto user, IActiveSessionRegistry registry)
    {
        var sessionToken = registry.RegisterNewSession(user.Id);
        session.Clear();
        session.SetInt32(SessionAuthDefaults.KeyUserId, user.Id);
        session.SetString(SessionAuthDefaults.KeyUsername, user.Username);
        session.SetString(SessionAuthDefaults.KeyEmail, user.Email);
        session.SetString(SessionAuthDefaults.KeyRole, user.Role);
        session.SetString(SessionAuthDefaults.KeySessionToken, sessionToken);
    }

    public static void SignOut(HttpContext httpContext, IActiveSessionRegistry registry)
    {
        var userId = httpContext.Session.GetInt32(SessionAuthDefaults.KeyUserId);
        var sessionToken = httpContext.Session.GetString(SessionAuthDefaults.KeySessionToken);
        if (userId.HasValue)
        {
            registry.ClearIfMatching(userId.Value, sessionToken);
        }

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
    private readonly IActiveSessionRegistry _sessionRegistry;

    public SessionAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IActiveSessionRegistry sessionRegistry)
        : base(options, logger, encoder)
    {
        _sessionRegistry = sessionRegistry;
    }

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        await Context.Session.LoadAsync();

        var userId = Context.Session.GetInt32(SessionAuthDefaults.KeyUserId);
        var username = Context.Session.GetString(SessionAuthDefaults.KeyUsername);
        var email = Context.Session.GetString(SessionAuthDefaults.KeyEmail);
        var role = Context.Session.GetString(SessionAuthDefaults.KeyRole);
        var sessionToken = Context.Session.GetString(SessionAuthDefaults.KeySessionToken);

        if (!userId.HasValue || string.IsNullOrWhiteSpace(username) || string.IsNullOrWhiteSpace(role))
        {
            return AuthenticateResult.NoResult();
        }

        // Kiểm tra xem phiên này có còn là phiên mới nhất của tài khoản không
        if (!_sessionRegistry.IsActive(userId.Value, sessionToken))
        {
            Context.Session.Clear();
            Context.Response.Cookies.Delete(SessionAuthDefaults.CookieName, new CookieOptions
            {
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = Context.Request.IsHttps,
                Path = "/"
            });
            Context.Items[SessionAuthDefaults.KickedOutContextKey] = true;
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

        var wasReplaced = Context.Items.ContainsKey(SessionAuthDefaults.KickedOutContextKey);
        if (wasReplaced)
        {
            await Response.WriteAsJsonAsync(new
            {
                code = "SESSION_REPLACED",
                message = "Tài khoản của bạn vừa được đăng nhập ở thiết bị hoặc trình duyệt khác. Phiên hiện tại đã bị đăng xuất."
            });
            return;
        }

        await Response.WriteAsJsonAsync(new
        {
            code = "SESSION_EXPIRED",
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
