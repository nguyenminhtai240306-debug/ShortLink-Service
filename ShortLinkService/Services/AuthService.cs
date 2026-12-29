using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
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
        var users = await _dbContext.Users
            .AsNoTracking()
            .OrderByDescending(u => u.Role == UserRoles.Admin)
            .ThenByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.Id)
            .Select(u => new { u.Id, u.Username, u.Email, u.Role, u.CreatedAt })
            .ToListAsync();

        if (users.Count == 0)
        {
            return new List<AdminUserListItemDto>();
        }

        var statsMap = await GetLinkStatsByOwnerIdsAsync(users.Select(u => u.Id).ToList());
        return users.Select(u =>
        {
            statsMap.TryGetValue(u.Id, out var stat);
            return new AdminUserListItemDto
            {
                Id = u.Id,
                Username = u.Username,
                Email = u.Email,
                Role = u.Role,
                CreatedAt = u.CreatedAt,
                LinkCount = stat.LinkCount,
                TotalClicks = stat.TotalClicks
            };
        }).ToList();
    }

    public async Task<PagedAdminUsersResponse> GetPagedUsersForAdminAsync(int page = 1, int pageSize = 10, string? search = null)
    {
        var normalizedPageSize = Math.Clamp(pageSize, 1, 100);
        var query = _dbContext.Users.AsNoTracking();

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            query = query.Where(u =>
                u.Username.Contains(term) ||
                u.Email.Contains(term));
        }

        var totalItems = await query.CountAsync();
        var totalPages = totalItems == 0 ? 1 : (int)Math.Ceiling(totalItems / (double)normalizedPageSize);
        var normalizedPage = Math.Clamp(page, 1, totalPages);

        if (totalItems == 0)
        {
            return new PagedAdminUsersResponse
            {
                Items = new List<AdminUserListItemDto>(),
                Page = 1,
                PageSize = normalizedPageSize,
                TotalItems = 0,
                TotalPages = 1
            };
        }

        // Bước 1: Chỉ lấy đúng 10 User của trang hiện tại
        var users = await query
            .OrderByDescending(u => u.Role == UserRoles.Admin)
            .ThenByDescending(u => u.CreatedAt)
            .ThenByDescending(u => u.Id)
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .Select(u => new { u.Id, u.Username, u.Email, u.Role, u.CreatedAt })
            .ToListAsync();

        // Bước 2 (Deferred Aggregation): Chỉ gom nhóm đếm Link & Click cho đúng 10 UserId này trên Covering Index
        var statsMap = await GetLinkStatsByOwnerIdsAsync(users.Select(u => u.Id).ToList());

        var items = users.Select(u =>
        {
            statsMap.TryGetValue(u.Id, out var stat);
            return new AdminUserListItemDto
            {
                Id = u.Id,
                Username = u.Username,
                Email = u.Email,
                Role = u.Role,
                CreatedAt = u.CreatedAt,
                LinkCount = stat.LinkCount,
                TotalClicks = stat.TotalClicks
            };
        }).ToList();

        return new PagedAdminUsersResponse
        {
            Items = items,
            Page = normalizedPage,
            PageSize = normalizedPageSize,
            TotalItems = totalItems,
            TotalPages = totalPages
        };
    }

    private async Task<Dictionary<int, (int LinkCount, long TotalClicks)>> GetLinkStatsByOwnerIdsAsync(List<int> userIds)
    {
        if (userIds.Count == 0)
        {
            return new Dictionary<int, (int, long)>();
        }

        var grouped = await _dbContext.ShortLinks
            .AsNoTracking()
            .Where(l => l.OwnerUserId.HasValue && userIds.Contains(l.OwnerUserId.Value))
            .GroupBy(l => l.OwnerUserId!.Value)
            .Select(g => new
            {
                OwnerUserId = g.Key,
                LinkCount = g.Count(),
                TotalClicks = g.Sum(l => (long)l.ClickCount)
            })
            .ToListAsync();

        return grouped.ToDictionary(x => x.OwnerUserId, x => (x.LinkCount, x.TotalClicks));
    }

    private AuthResponse GenerateAuthResponse(User user)
    {
        var timeoutMinutes = _configuration.GetValue("Session:IdleTimeoutMinutes", 720);
        var expiresAt = DateTime.UtcNow.AddMinutes(timeoutMinutes > 0 ? timeoutMinutes : 720);

        return new AuthResponse
        {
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
