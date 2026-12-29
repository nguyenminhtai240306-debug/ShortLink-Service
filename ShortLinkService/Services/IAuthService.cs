using ShortLinkService.DTOs;

namespace ShortLinkService.Services;

public interface IAuthService
{
    Task<ServiceResult<AuthResponse>> RegisterAsync(RegisterRequest request);
    Task<ServiceResult<AuthResponse>> LoginAsync(LoginRequest request);
    Task<UserProfileDto?> GetProfileAsync(int userId);
    Task<List<AdminUserListItemDto>> GetAllUsersForAdminAsync();
    Task<PagedAdminUsersResponse> GetPagedUsersForAdminAsync(int page = 1, int pageSize = 10, string? search = null);
}
