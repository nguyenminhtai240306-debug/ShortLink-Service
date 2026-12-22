using System.Text.RegularExpressions;

namespace ShortLinkService.Validators;

public static partial class ShortLinkValidationRules
{
    public static readonly HashSet<string> ReservedCodes = new(StringComparer.OrdinalIgnoreCase)
    {
        "api", "swagger", "health", "metrics", "admin", "index", "index.html", "favicon.ico"
    };

    public static bool IsValidHttpUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;

        return Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) &&
               (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public static bool IsValidShortCodeFormat(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return false;
        return ShortCodeRegex().IsMatch(code.Trim());
    }

    public static bool IsNotReservedCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return true;
        return !ReservedCodes.Contains(code.Trim());
    }

    public static bool IsTodayOrFuture(DateTime? expiresAt)
    {
        if (!expiresAt.HasValue) return true;
        return expiresAt.Value.Date >= DateTime.UtcNow.Date;
    }

    [GeneratedRegex("^[a-zA-Z0-9_-]{3,40}$")]
    private static partial Regex ShortCodeRegex();
}
