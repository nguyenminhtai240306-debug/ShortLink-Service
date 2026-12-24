using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using ShortLinkService.Entities;

namespace ShortLinkService.Data;

/// <summary>
/// Tự động tạo 1 tài khoản Admin mặc định nếu bảng Users chưa có Admin nào.
/// </summary>
public static class AdminSeeder
{
    public static async Task SeedDefaultAdminAsync(IServiceProvider serviceProvider)
    {
        using var scope = serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("AdminSeeder");

        if (dbContext.Database.IsRelational())
        {
            await dbContext.Database.MigrateAsync();
        }

        var hasAdmin = await dbContext.Users.AnyAsync(u => u.Role == UserRoles.Admin);
        if (hasAdmin) return;

        var username = configuration["DefaultAdmin:Username"] ?? "admin";
        var email = configuration["DefaultAdmin:Email"] ?? "admin@SL.com";
        var password = configuration["DefaultAdmin:Password"] ?? "Admin@123";

        var passwordHasher = new PasswordHasher<User>();
        var admin = new User
        {
            Username = username,
            Email = email,
            Role = UserRoles.Admin,
            CreatedAt = DateTime.UtcNow
        };
        admin.PasswordHash = passwordHasher.HashPassword(admin, password);

        dbContext.Users.Add(admin);
        await dbContext.SaveChangesAsync();

        logger.LogInformation("Đã khởi tạo tài khoản Admin mặc định: Username={Username}, Email={Email}", username, email);
    }
}
