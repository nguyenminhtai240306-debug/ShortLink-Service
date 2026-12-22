using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using ShortLinkService.Data;
using ShortLinkService.DTOs;
using ShortLinkService.Entities;
using ShortLinkService.Services;

namespace ShortLinkService.Tests.Unit;

public class LinkServiceTests
{
    private static (LinkService service, AppDbContext db) CreateSut()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"LinkServiceTests_{Guid.NewGuid()}")
            .Options;

        var db = new AppDbContext(options);
        var logger = new Mock<ILogger<LinkService>>();
        return (new LinkService(db, logger.Object), db);
    }

    [Fact]
    public async Task CreateAsync_WithoutAlias_Generates6CharCodeAndSaves()
    {
        var (service, db) = CreateSut();
        await using var _ = db;

        var result = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://learn.microsoft.com/en-us/ef/core/",
            Title = "EF Core"
        }, "http://localhost:5022");

        Assert.True(result.Success);
        Assert.Equal(201, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.Equal(6, result.Data!.ShortCode.Length);
        Assert.Equal($"http://localhost:5022/{result.Data.ShortCode}", result.Data.ShortUrl);
        Assert.Equal(1, await db.ShortLinks.CountAsync());
    }

    [Fact]
    public async Task CreateAsync_DuplicateShortCode_Returns409()
    {
        var (service, db) = CreateSut();
        await using var _ = db;

        await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/1",
            ShortCode = "same-code"
        }, "http://localhost:5022");

        var duplicate = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/2",
            ShortCode = "same-code"
        }, "http://localhost:5022");

        Assert.False(duplicate.Success);
        Assert.Equal(409, duplicate.StatusCode);
    }

    [Fact]
    public async Task ResolveAndTrackClickAsync_IncrementsCountAndLogsClick()
    {
        var (service, db) = CreateSut();
        await using var _ = db;

        var created = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://dotnet.microsoft.com/",
            ShortCode = "track-me"
        }, "http://localhost:5022");

        var redirect = await service.ResolveAndTrackClickAsync("track-me", "127.0.0.1", "xUnit", null);

        Assert.True(redirect.Success);
        Assert.Equal("https://dotnet.microsoft.com/", redirect.OriginalUrl);

        var updated = await service.GetByIdAsync(created.Data!.Id, "http://localhost:5022");
        Assert.NotNull(updated);
        Assert.Equal(1, updated!.Clicks);
        Assert.Equal(1, updated.DailyClicks[6]);
        Assert.Equal(1, await db.ClickLogs.CountAsync());
    }

    [Fact]
    public async Task ResolveAndTrackClickAsync_ExpiredLink_ReturnsExpiredReason()
    {
        var (service, db) = CreateSut();
        await using var _ = db;

        db.ShortLinks.Add(new ShortLink
        {
            ShortCode = "old-link",
            OriginalUrl = "https://example.com",
            IsActive = true,
            ExpiresAt = DateTime.UtcNow.AddHours(-1)
        });
        await db.SaveChangesAsync();

        var result = await service.ResolveAndTrackClickAsync("old-link", null, null, null);

        Assert.False(result.Success);
        Assert.Equal(RedirectFailureReason.Expired, result.Reason);
    }
}
