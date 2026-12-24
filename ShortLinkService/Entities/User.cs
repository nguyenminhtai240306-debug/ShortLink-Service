namespace ShortLinkService.Entities;

public static class UserRoles
{
    public const string User = "User";
    public const string Admin = "Admin";
}

public class User
{
    public int Id { get; set; }

    public string Username { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string PasswordHash { get; set; } = string.Empty;

    /// <summary>
    /// Vai trò: "User" hoặc "Admin"
    /// </summary>
    public string Role { get; set; } = UserRoles.User;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<ShortLink> ShortLinks { get; set; } = new List<ShortLink>();
}
