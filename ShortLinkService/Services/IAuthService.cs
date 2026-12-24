using ShortLinkService.DTOs;

namespace ShortLinkService.Services;

public interface IAuthService
{
    Task<ServiceResult<AuthResponse>> RegisterAsync(RegisterRequest request);
    Task<ServiceResult<AuthResponse>> LoginAsync(LoginRequest request);
    Task<UserProfileDto?> GetProfileAsync(int userId);
    Task<List<AdminUserListItemDto>> GetAllUsersForAdminAsync();
}
