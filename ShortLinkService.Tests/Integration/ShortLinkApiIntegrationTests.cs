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

    [Fact]
    public async Task GetPaged_AndSummaryEndpoints_WorkEndToEnd()
    {
        for (int i = 1; i <= 3; i++)
        {
            var resp = await _client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
            {
                OriginalUrl = "https://example.com/same-url-allowed",
                ShortCode = $"paged-int-{i}"
            });
            Assert.Equal(HttpStatusCode.Created, resp.StatusCode);
        }

        var page1 = await _client.GetFromJsonAsync<PagedShortLinksResponse>("/api/links/paged?page=1&pageSize=2&search=paged-int-");
        Assert.NotNull(page1);
        Assert.Equal(3, page1!.TotalItems);
        Assert.Equal(2, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.True(page1.HasNextPage);

        var summary = await _client.GetFromJsonAsync<ShortLinkSummaryResponse>("/api/links/summary");
        Assert.NotNull(summary);
        Assert.True(summary!.TotalLinks >= 3);
    }

    [Fact]
    public async Task CheckCodeEndpoint_ReturnsLiveStatusForShortLongTakenAndAvailable()
    {
        await _client.PostAsJsonAsync("/api/links", new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com",
            ShortCode = "check-live-1"
        });

        var shortRes = await _client.GetFromJsonAsync<ShortCodeAvailabilityResponse>("/api/links/check-code?code=ab");
        var longRes = await _client.GetFromJsonAsync<ShortCodeAvailabilityResponse>($"/api/links/check-code?code={new string('x', 41)}");
        var takenRes = await _client.GetFromJsonAsync<ShortCodeAvailabilityResponse>("/api/links/check-code?code=check-live-1");
        var okRes = await _client.GetFromJsonAsync<ShortCodeAvailabilityResponse>("/api/links/check-code?code=brand-new-code");

        Assert.False(shortRes!.IsValid);
        Assert.False(longRes!.IsValid);
        Assert.True(takenRes!.IsValid);
        Assert.False(takenRes.IsAvailable);
        Assert.Equal("check-live-1-2", takenRes.SuggestedShortCode);
        Assert.True(okRes!.IsValid);
        Assert.True(okRes.IsAvailable);
    }
}
