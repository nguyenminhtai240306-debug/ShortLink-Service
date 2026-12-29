using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using ShortLinkService.DTOs;
using ShortLinkService.Services;

namespace ShortLinkService.Tests.Integration;

public class ShortLinkApiIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly CustomWebApplicationFactory _factory;

    public ShortLinkApiIntegrationTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
    }

    private HttpClient CreateAnonymousClient() =>
        _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

    private async Task<(HttpClient client, AuthResponse auth)> CreateRegisteredUserClientAsync(string username)
    {
        var client = CreateAnonymousClient();
        var resp = await client.PostAsJsonAsync("/api/auth/register", new RegisterRequest
        {
            Username = username,
            Email = $"{username}@test.local",
            Password = "Password123!"
        });
        Assert.Equal(HttpStatusCode.Created, resp.StatusCode);

        var auth = (await resp.Content.ReadFromJsonAsync<AuthResponse>())!;
        return (client, auth);
    }

    private async Task<HttpClient> CreateAdminClientAsync()
    {
        var client = CreateAnonymousClient();
        var resp = await client.PostAsJsonAsync("/api/auth/login", new LoginRequest
        {
            Identifier = "admin",
            Password = "Admin@123"
        });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return client;
    }

    [Fact]
    public async Task UnauthenticatedAccessToManagementApi_Returns401Unauthorized()
    {
        using var anon = CreateAnonymousClient();

        var linksResp = await anon.GetAsync("/api/links");
        var pagedResp = await anon.GetAsync("/api/links/paged");
        var postResp = await anon.PostAsJsonAsync("/api/links", new CreateShortLinkRequest { OriginalUrl = "https://example.com" });

        Assert.Equal(HttpStatusCode.Unauthorized, linksResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, pagedResp.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, postResp.StatusCode);
    }

    [Fact]
    public async Task FullCrudAndPublicRedirectLifecycle_WorksEndToEnd()
    {
        var (userClient, _) = await CreateRegisteredUserClientAsync($"owner_{Guid.NewGuid():N}"[..16]);
        using var _ = userClient;
        using var anonClient = CreateAnonymousClient();

        // 1. Tạo link mới -> 201 Created
        var createResp = await userClient.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://learn.microsoft.com/en-us/aspnet/core/",
            ShortCode = "int-test-01",
            Title = "Integration Test Link"
        });

        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var created = await createResp.Content.ReadFromJsonAsync<ShortLinkResponse>();
        Assert.NotNull(created);
        Assert.Equal("int-test-01", created!.ShortCode);

        // 2. Lấy danh sách -> chứa link vừa tạo
        var list = await userClient.GetFromJsonAsync<List<ShortLinkResponse>>("/api/links");
        Assert.NotNull(list);
        Assert.Contains(list!, x => x.Id == created.Id);

        // 3. Khách chưa đăng nhập bấm chuyển hướng -> 302 Found (Công khai!)
        var redirectResp = await anonClient.GetAsync("/int-test-01");
        Assert.Equal(HttpStatusCode.Found, redirectResp.StatusCode);
        Assert.Equal("https://learn.microsoft.com/en-us/aspnet/core/", redirectResp.Headers.Location?.ToString());

        // 4. Kiểm tra thống kê click -> TotalClicks = 1
        var stats = await userClient.GetFromJsonAsync<ShortLinkStatsResponse>($"/api/links/{created.Id}/stats");
        Assert.NotNull(stats);
        Assert.Equal(1, stats!.TotalClicks);

        // 5. Cập nhật thông tin -> 200 OK
        var updateResp = await userClient.PutAsJsonAsync($"/api/links/{created.Id}", new UpdateShortLinkRequest
        {
            OriginalUrl = "https://dotnet.microsoft.com/",
            ShortCode = "int-test-01",
            Title = "Updated Integration Title"
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = await updateResp.Content.ReadFromJsonAsync<ShortLinkResponse>();
        Assert.Equal("Updated Integration Title", updated!.Title);

        // 6. Tạm ngưng link -> Redirect trả 410 Gone
        var toggleResp = await userClient.PatchAsync($"/api/links/{created.Id}/toggle", null);
        Assert.Equal(HttpStatusCode.OK, toggleResp.StatusCode);

        var pausedRedirect = await anonClient.GetAsync("/int-test-01");
        Assert.Equal(HttpStatusCode.Gone, pausedRedirect.StatusCode);

        // 7. Xóa link -> 204 No Content & GET lại trả 404
        var deleteResp = await userClient.DeleteAsync($"/api/links/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        var afterDelete = await userClient.GetAsync($"/api/links/{created.Id}");
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
    }

    [Fact]
    public async Task PublicServiceMultiUserIsolation_AndAdminOverride_WorksEndToEnd()
    {
        var (userAClient, authA) = await CreateRegisteredUserClientAsync($"userA_{Guid.NewGuid():N}"[..16]);
        var (userBClient, _) = await CreateRegisteredUserClientAsync($"userB_{Guid.NewGuid():N}"[..16]);
        using var _a = userAClient;
        using var _b = userBClient;
        using var adminClient = await CreateAdminClientAsync();

        // User A tạo link của mình
        var createResp = await userAClient.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/user-a-shop",
            ShortCode = "usera-shop-01",
            Title = "Shop của Anh A"
        });
        Assert.Equal(HttpStatusCode.Created, createResp.StatusCode);
        var linkA = (await createResp.Content.ReadFromJsonAsync<ShortLinkResponse>())!;

        // User B không thấy link của User A trong danh sách
        var userBPaged = await userBClient.GetFromJsonAsync<PagedShortLinksResponse>("/api/links/paged");
        Assert.DoesNotContain(userBPaged!.Items, x => x.Id == linkA.Id);

        // User B cố xem chi tiết / sửa / tạm ngưng / xóa link của User A -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await userBClient.GetAsync($"/api/links/{linkA.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await userBClient.PatchAsync($"/api/links/{linkA.Id}/toggle", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await userBClient.DeleteAsync($"/api/links/{linkA.Id}")).StatusCode);

        // User thường không được gọi GET /api/auth/users -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await userAClient.GetAsync("/api/auth/users")).StatusCode);

        // Admin thấy danh sách User, thấy link của User A kèm ownerUsername, và có quyền khóa/xóa link của User A
        var adminUsers = await adminClient.GetFromJsonAsync<List<AdminUserListItemDto>>("/api/auth/users");
        Assert.Contains(adminUsers!, u => u.Username == authA.User.Username);

        var adminPaged = await adminClient.GetFromJsonAsync<PagedShortLinksResponse>("/api/links/paged?search=usera-shop-01");
        Assert.Contains(adminPaged!.Items, x => x.Id == linkA.Id && x.OwnerUsername == authA.User.Username);

        Assert.Equal(HttpStatusCode.OK, (await adminClient.PatchAsync($"/api/links/{linkA.Id}/toggle", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await adminClient.DeleteAsync($"/api/links/{linkA.Id}")).StatusCode);
    }

    [Fact]
    public async Task Create_WithInvalidUrl_Returns400FromFluentValidation()
    {
        var (client, _) = await CreateRegisteredUserClientAsync($"val_{Guid.NewGuid():N}"[..16]);
        using var _ = client;

        var resp = await client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "not-a-valid-url",
            ShortCode = "valid-code"
        });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Create_WithDuplicateShortCode_Returns409Conflict()
    {
        var (client, _) = await CreateRegisteredUserClientAsync($"dup_{Guid.NewGuid():N}"[..16]);
        using var _ = client;

        var first = await client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/a",
            ShortCode = "dup-int-01"
        });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/b",
            ShortCode = "dup-int-01"
        });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Redirect_UnknownShortCode_Returns404NotFound()
    {
        using var anon = CreateAnonymousClient();
        var resp = await anon.GetAsync("/does-not-exist-999");

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    [Fact]
    public async Task GetPaged_AndSummaryEndpoints_WorkEndToEnd()
    {
        var (client, _) = await CreateRegisteredUserClientAsync($"pg_{Guid.NewGuid():N}"[..16]);
        using var _ = client;

        for (int i = 1; i <= 3; i++)
        {
            var resp = await client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
            {
                OriginalUrl = "https://example.com/same-url-allowed",
                ShortCode = $"paged-int-{i}"
            });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        }

        var page1 = await client.GetFromJsonAsync<PagedShortLinksResponse>("/api/links/paged?page=1&pageSize=2&search=paged-int-");
        Assert.NotNull(page1);
        Assert.Equal(3, page1!.TotalItems);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.True(page1.HasNextPage);

        var summary = await client.GetFromJsonAsync<ShortLinkSummaryResponse>("/api/links/summary");
        Assert.NotNull(summary);
        Assert.Equal(3, summary!.TotalLinks);
    }

    [Fact]
    public async Task CheckCodeEndpoint_ReturnsLiveStatusForShortLongTakenAndAvailable()
    {
        var (client, _) = await CreateRegisteredUserClientAsync($"chk_{Guid.NewGuid():N}"[..16]);
        using var _ = client;

        await client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com",
            ShortCode = "check-live-1"
        });

        var shortRes = await client.GetFromJsonAsync<ShortCodeAvailabilityResponse>("/api/links/check-code?code=ab");
        var longRes = await client.GetFromJsonAsync<ShortCodeAvailabilityResponse>($"/api/links/check-code?code={new string('x', 41)}");
        var takenRes = await client.GetFromJsonAsync<ShortCodeAvailabilityResponse>("/api/links/check-code?code=check-live-1");
        var okRes = await client.GetFromJsonAsync<ShortCodeAvailabilityResponse>("/api/links/check-code?code=brand-new-code");

        Assert.False(shortRes!.IsValid);
        Assert.False(longRes!.IsValid);
        Assert.True(takenRes!.IsValid);
        Assert.False(takenRes.IsAvailable);
        Assert.Equal("check-live-1-2", takenRes.SuggestedShortCode);
        Assert.True(okRes!.IsValid);
        Assert.True(okRes.IsAvailable);
    }

    [Fact]
    public async Task PublicGuestShortenEndpoint_AllowsAnonymousShortenAndRedirect_AndValidatesUrl()
    {
        using var anon = CreateAnonymousClient();

        // URL không hợp lệ -> 400 Bad Request
        var badResp = await anon.PostAsJsonAsync("/api/links/public", new PublicShortenRequest
        {
            OriginalUrl = "not-a-valid-url"
        });
        Assert.Equal(HttpStatusCode.BadRequest, badResp.StatusCode);

        // URL hợp lệ -> 201 Created, mã ngẫu nhiên 6 ký tự, tự hết hạn sau ~3 ngày
        var okResp = await anon.PostAsJsonAsync("/api/links/public", new PublicShortenRequest
        {
            OriginalUrl = "https://learn.microsoft.com/en-us/aspnet/core/"
        });
        Assert.Equal(HttpStatusCode.Created, okResp.StatusCode);

        var created = await okResp.Content.ReadFromJsonAsync<PublicShortenResponse>();
        Assert.NotNull(created);
        Assert.Equal(6, created!.ShortCode.Length);
        Assert.True(created.ExpiresAt > DateTime.UtcNow.AddDays(2));

        // Bấm mở link vừa tạo mà không cần đăng nhập -> 302 Found
        var redirectResp = await anon.GetAsync($"/{created.ShortCode}");
        Assert.Equal(HttpStatusCode.Found, redirectResp.StatusCode);
        Assert.Equal("https://learn.microsoft.com/en-us/aspnet/core/", redirectResp.Headers.Location?.ToString());
    }

    [Fact]
    public async Task SwaggerEndpoints_BlockedForGuestsAndRegularUsers_AllowedOnlyForAdmin()
    {
        using var anon = CreateAnonymousClient();
        var (regularUser, _) = await CreateRegisteredUserClientAsync($"swg_{Guid.NewGuid():N}"[..16]);
        using var _u = regularUser;
        using var admin = CreateAnonymousClient();

        var loginResp = await admin.PostAsJsonAsync("/api/auth/login", new LoginRequest
        {
            Identifier = "admin",
            Password = "Admin@123"
        });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        // Lấy lại giá trị cookie Session trước khi đăng xuất để kiểm tra chống dùng lại sau logout
        var setCookie = loginResp.Headers.TryGetValues("Set-Cookie", out var cookieValues)
            ? cookieValues.FirstOrDefault(v => v.StartsWith($"{SessionAuthDefaults.CookieName}=", StringComparison.Ordinal))
            : null;
        Assert.False(string.IsNullOrWhiteSpace(setCookie));
        var rawSessionCookiePair = setCookie!.Split(';')[0];

        // 1. Khách vãng lai gõ trực tiếp /swagger hoặc /swagger/v1/swagger.json -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await anon.GetAsync("/swagger/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await anon.GetAsync("/swagger/v1/swagger.json")).StatusCode);

        // 2. User thường (kể cả đã đăng nhập có Session hợp lệ) -> 403 Forbidden
        Assert.Equal(HttpStatusCode.Forbidden, (await regularUser.GetAsync("/swagger/index.html")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await regularUser.GetAsync("/swagger/v1/swagger.json")).StatusCode);

        // 3. Admin đã đăng nhập Session -> 200 OK
        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync("/swagger/v1/swagger.json")).StatusCode);

        // 4. Sau khi Admin gọi logout -> Session bị xóa ở Server: bị chặn ngay 403 (/swagger) và 401 (/api/auth/me)
        var logoutResp = await admin.PostAsync("/api/auth/logout", null);
        Assert.Equal(HttpStatusCode.NoContent, logoutResp.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await admin.GetAsync("/swagger/v1/swagger.json")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await admin.GetAsync("/api/auth/me")).StatusCode);

        // 5. Ngay cả khi kẻ tấn công gửi lại Cookie Session cũ trước khi logout -> Server đã xóa phiên nên vẫn bị từ chối!
        using var replayClient = _factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = false
        });
        replayClient.DefaultRequestHeaders.Add("Cookie", rawSessionCookiePair);
        Assert.Equal(HttpStatusCode.Unauthorized, (await replayClient.GetAsync("/api/auth/me")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await replayClient.GetAsync("/swagger/v1/swagger.json")).StatusCode);
    }

    [Fact]
    public async Task AdminPagedUsersEndpoint_AutoPaginates10PerPageAndSupportsSearch()
    {
        var prefix = $"puser_{Guid.NewGuid():N}"[..12];
        var createdClients = new List<HttpClient>();
        try
        {
            for (int i = 1; i <= 12; i++)
            {
                var (uClient, _) = await CreateRegisteredUserClientAsync($"{prefix}_{i:D2}");
                createdClients.Add(uClient);
            }

            // User thường không được gọi /api/auth/users/paged -> 403 Forbidden
            Assert.Equal(HttpStatusCode.Forbidden, (await createdClients[0].GetAsync("/api/auth/users/paged")).StatusCode);

            // Admin gọi phân trang với search = prefix -> tổng 12 user -> tự động chia thành 2 trang (Trang 1: 10 user, Trang 2: 2 user)
            using var admin = await CreateAdminClientAsync();
            var page1 = await admin.GetFromJsonAsync<PagedAdminUsersResponse>($"/api/auth/users/paged?page=1&pageSize=10&search={prefix}");
            var page2 = await admin.GetFromJsonAsync<PagedAdminUsersResponse>($"/api/auth/users/paged?page=2&pageSize=10&search={prefix}");

            Assert.NotNull(page1);
            Assert.NotNull(page2);
            Assert.Equal(12, page1!.TotalItems);
            Assert.Equal(2, page1.TotalPages);
            Assert.Equal(10, page1.Items.Count);
            Assert.True(page1.HasNextPage);

            Assert.Equal(2, page2!.Items.Count);
            Assert.True(page2.HasPreviousPage);
            Assert.False(page2.HasNextPage);
        }
        finally
        {
            foreach (var c in createdClients) c.Dispose();
        }
    }
}
