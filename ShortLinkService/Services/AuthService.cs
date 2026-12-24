using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using ShortLinkService.Data;
using ShortLinkService.DTOs;
using ShortLinkService.Entities;

namespace ShortLinkService.Services;

public class AuthService : IAuthService
{
    private readonly AppDbContext _dbContext;
    private readonly IConfiguration _configuration;
    private readonly ILogger<AuthService> _logger;
    private readonly PasswordHasher<User> _passwordHasher = new();

    public AuthService(AppDbContext dbContext, IConfiguration configuration, ILogger<AuthService> logger)
    {
        _dbContext = dbContext;
        _configuration = configuration;
        _logger = logger;
    }

    public async Task<ServiceResult<AuthResponse>> RegisterAsync(RegisterRequest request)
    {
        var username = request.Username.Trim();
        var email = request.Email.Trim().ToLowerInvariant();

        var usernameExists = await _dbContext.Users.AnyAsync(u => u.Username.ToLower() == username.ToLower());
        if (usernameExists)
        {
            return new ServiceResult<AuthResponse>(false, ErrorMessage: $"Tên đăng nhập '{username}' đã được sử dụng.", StatusCode: 409);
        }

        var emailExists = await _dbContext.Users.AnyAsync(u => u.Email.ToLower() == email);
        if (emailExists)
        {
            return new ServiceResult<AuthResponse>(false, ErrorMessage: $"Email '{email}' đã được đăng ký.", StatusCode: 409);
        }

        var user = new User
        {
            Username = username,
            Email = email,
            Role = UserRoles.User,
            CreatedAt = DateTime.UtcNow
        };
        user.PasswordHash = _passwordHasher.HashPassword(user, request.Password);

        _dbContext.Users.Add(user);
        await _dbContext.SaveChangesAsync();

        _logger.LogInformation("Người dùng mới đã đăng ký: Id={UserId}, Username={Username}, Role={Role}", user.Id, user.Username, user.Role);

        var auth = GenerateAuthResponse(user);
        return new ServiceResult<AuthResponse>(true, Data: auth, StatusCode: 201);
    }

    public async Task<ServiceResult<AuthResponse>> LoginAsync(LoginRequest request)
    {
        var identifier = request.Identifier.Trim().ToLowerInvariant();

        var user = await _dbContext.Users.FirstOrDefaultAsync(u =>
            u.Username.ToLower() == identifier || u.Email.ToLower() == identifier);

        if (user is null)
        {
            _logger.LogWarning("Đăng nhập thất bại: không tìm thấy tài khoản {Identifier}", request.Identifier);
            return new ServiceResult<AuthResponse>(false, ErrorMessage: "Tên đăng nhập/email hoặc mật khẩu không chính xác.", StatusCode: 401);
        }

        var verify = _passwordHasher.VerifyHashedPassword(user, user.PasswordHash, request.Password);
        if (verify == PasswordVerificationResult.Failed)
        {
            _logger.LogWarning("Đăng nhập thất bại (sai mật khẩu) cho Username={Username}", user.Username);
            return new ServiceResult<AuthResponse>(false, ErrorMessage: "Tên đăng nhập/email hoặc mật khẩu không chính xác.", StatusCode: 401);
        }

        _logger.LogInformation("Đăng nhập thành công: Username={Username}, Role={Role}", user.Username, user.Role);

        var auth = GenerateAuthResponse(user);
        return new ServiceResult<AuthResponse>(true, Data: auth, StatusCode: 200);
    }

    public async Task<UserProfileDto?> GetProfileAsync(int userId)
    {
        var user = await _dbContext.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId);
        return user is null ? null : MapProfile(user);
    }

    public async Task<List<AdminUserListItemDto>> GetAllUsersForAdminAsync()
    {
        return await _dbContext.Users
            .AsNoTracking()
            .OrderByDescending(u => u.Role == UserRoles.Admin)
            .ThenByDescending(u => u.CreatedAt)
            .Select(u => new AdminUserListItemDto
            {
                Id = u.Id,
                Username = u.Username,
                Email = u.Email,
                Role = u.Role,
                CreatedAt = u.CreatedAt,
                LinkCount = u.ShortLinks.Count,
                TotalClicks = u.ShortLinks.Sum(l => (long?)l.ClickCount) ?? 0
            })
            .ToListAsync();
    }

    private AuthResponse GenerateAuthResponse(User user)
    {
        var secretKey = _configuration["Jwt:SecretKey"]
            ?? throw new InvalidOperationException("Thiếu cấu hình Jwt:SecretKey.");
        var issuer = _configuration["Jwt:Issuer"] ?? "ShortLinkService";
        var audience = _configuration["Jwt:Audience"] ?? "ShortLinkServiceUsers";
        var expirationMinutes = _configuration.GetValue("Jwt:ExpirationMinutes", 720);

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(secretKey));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var expiresAt = DateTime.UtcNow.AddMinutes(expirationMinutes > 0 ? expirationMinutes : 720);

        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Email, user.Email),
            new(ClaimTypes.Role, user.Role),
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var token = new JwtSecurityToken(
            issuer: issuer,
            audience: audience,
            claims: claims,
            expires: expiresAt,
            signingCredentials: creds);

        return new AuthResponse
        {
            Token = new JwtSecurityTokenHandler().WriteToken(token),
            ExpiresAt = expiresAt,
            User = MapProfile(user)
        };
    }

    private static UserProfileDto MapProfile(User user) => new()
    {
        Id = user.Id,
        Username = user.Username,
        Email = user.Email,
        Role = user.Role,
        CreatedAt = user.CreatedAt
    };
}
