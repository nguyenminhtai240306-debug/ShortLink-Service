using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using ShortLinkService.DTOs;

namespace ShortLinkService.Tests.Integration;

public class ShortLinkApiIntegrationTests : IClassFixture<CustomWebApplicationFactory>
{
    private readonly HttpClient _client;

    public ShortLinkApiIntegrationTests(CustomWebApplicationFactory factory)
    {
        _client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false
        });
    }

    [Fact]
    public async Task FullCrudAndRedirectLifecycle_WorksEndToEnd()
    {
        // 1. Tạo link mới -> 201 Created
        var createResp = await _client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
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
        var list = await _client.GetFromJsonAsync<List<ShortLinkResponse>>("/api/links");
        Assert.NotNull(list);
        Assert.Contains(list!, x => x.Id == created.Id);

        // 3. Chuyển hướng thật -> 302 Found + Location đúng URL gốc
        var redirectResp = await _client.GetAsync("/int-test-01");
        Assert.Equal(HttpStatusCode.Found, redirectResp.StatusCode);
        Assert.Equal("https://learn.microsoft.com/en-us/aspnet/core/", redirectResp.Headers.Location?.ToString());

        // 4. Kiểm tra thống kê click -> TotalClicks = 1
        var stats = await _client.GetFromJsonAsync<ShortLinkStatsResponse>($"/api/links/{created.Id}/stats");
        Assert.NotNull(stats);
        Assert.Equal(1, stats!.TotalClicks);

        // 5. Cập nhật thông tin -> 200 OK
        var updateResp = await _client.PutAsJsonAsync($"/api/links/{created.Id}", new UpdateShortLinkRequest
        {
            OriginalUrl = "https://dotnet.microsoft.com/",
            ShortCode = "int-test-01",
            Title = "Updated Integration Title"
        });
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updated = await updateResp.Content.ReadFromJsonAsync<ShortLinkResponse>();
        Assert.Equal("Updated Integration Title", updated!.Title);

        // 6. Tạm ngưng link -> Redirect trả 410 Gone
        var toggleResp = await _client.PatchAsync($"/api/links/{created.Id}/toggle", null);
        Assert.Equal(HttpStatusCode.OK, toggleResp.StatusCode);

        var pausedRedirect = await _client.GetAsync("/int-test-01");
        Assert.Equal(HttpStatusCode.Gone, pausedRedirect.StatusCode);

        // 7. Xóa link -> 204 No Content & GET lại trả 404
        var deleteResp = await _client.DeleteAsync($"/api/links/{created.Id}");
        Assert.Equal(HttpStatusCode.NoContent, deleteResp.StatusCode);

        var afterDelete = await _client.GetAsync($"/api/links/{created.Id}");
        Assert.Equal(HttpStatusCode.NotFound, afterDelete.StatusCode);
    }

    [Fact]
    public async Task Create_WithInvalidUrl_Returns400FromFluentValidation()
    {
        var resp = await _client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "not-a-valid-url",
            ShortCode = "valid-code"
        });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Create_WithDuplicateShortCode_Returns409Conflict()
    {
        var first = await _client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/a",
            ShortCode = "dup-int-01"
        });
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);

        var second = await _client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/b",
            ShortCode = "dup-int-01"
        });
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
    }

    [Fact]
    public async Task Redirect_UnknownShortCode_Returns404NotFound()
    {
        var resp = await _client.GetAsync("/does-not-exist-999");

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }
}
