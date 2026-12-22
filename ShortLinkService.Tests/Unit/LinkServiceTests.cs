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
    private static (LinkService service, AppDbContext db, Mock<IShortLinkCache> cacheMock) CreateSut()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase($"LinkServiceTests_{Guid.NewGuid()}")
            .Options;

        var db = new AppDbContext(options);
        var cacheMock = new Mock<IShortLinkCache>();
        var logger = new Mock<ILogger<LinkService>>();
        return (new LinkService(db, cacheMock.Object, logger.Object), db, cacheMock);
    }

    [Fact]
    public async Task CreateAsync_WithoutAlias_Generates6CharCodeAndPopulatesCache()
    {
        var (service, db, cacheMock) = CreateSut();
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
        cacheMock.Verify(c => c.SetAsync(It.Is<CachedShortLink>(x => x.ShortCode == result.Data.ShortCode), null), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_DuplicateShortCode_Returns409()
    {
        var (service, db, _) = CreateSut();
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
    public async Task ResolveAndTrackClickAsync_OnCacheMiss_PopulatesCacheAndLogsClick()
    {
        var (service, db, cacheMock) = CreateSut();
        await using var _ = db;

        var created = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://dotnet.microsoft.com/",
            ShortCode = "track-me"
        }, "http://localhost:5022");

        cacheMock.Invocations.Clear();
        cacheMock.Setup(c => c.GetByCodeAsync("track-me")).ReturnsAsync((CachedShortLink?)null);

        var redirect = await service.ResolveAndTrackClickAsync("track-me", "127.0.0.1", "xUnit", null);

        Assert.True(redirect.Success);
        Assert.Equal("https://dotnet.microsoft.com/", redirect.OriginalUrl);
        cacheMock.Verify(c => c.SetAsync(It.Is<CachedShortLink>(x => x.ShortCode == "track-me"), null), Times.Once);

        var updated = await service.GetByIdAsync(created.Data!.Id, "http://localhost:5022");
        Assert.NotNull(updated);
        Assert.Equal(1, updated!.Clicks);
        Assert.Equal(1, updated.DailyClicks[6]);
        Assert.Equal(1, await db.ClickLogs.CountAsync());
    }

    [Fact]
    public async Task ResolveAndTrackClickAsync_OnCacheHit_UsesCachedUrlAndTracksClick()
    {
        var (service, db, cacheMock) = CreateSut();
        await using var _ = db;

        var entity = new ShortLink
        {
            ShortCode = "cached-1",
            OriginalUrl = "https://redis.io/",
            IsActive = true
        };
        db.ShortLinks.Add(entity);
        await db.SaveChangesAsync();

        cacheMock
            .Setup(c => c.GetByCodeAsync("cached-1"))
            .ReturnsAsync(new CachedShortLink(entity.Id, "cached-1", "https://redis.io/", true, null));

        var redirect = await service.ResolveAndTrackClickAsync("cached-1", "127.0.0.1", "xUnit", null);

        Assert.True(redirect.Success);
        Assert.Equal("https://redis.io/", redirect.OriginalUrl);
        cacheMock.Verify(c => c.SetAsync(It.IsAny<CachedShortLink>(), It.IsAny<TimeSpan?>()), Times.Never);
        Assert.Equal(1, (await db.ShortLinks.FindAsync(entity.Id))!.ClickCount);
        Assert.Equal(1, await db.ClickLogs.CountAsync());
    }

    [Fact]
    public async Task ToggleAndDelete_ShouldInvalidateRedisCache()
    {
        var (service, db, cacheMock) = CreateSut();
        await using var _ = db;

        var created = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com",
            ShortCode = "inv-code"
        }, "http://localhost:5022");

        await service.ToggleStatusAsync(created.Data!.Id, "http://localhost:5022");
        await service.DeleteAsync(created.Data.Id);

        cacheMock.Verify(c => c.RemoveAsync("inv-code"), Times.Exactly(2));
    }

    [Fact]
    public async Task ResolveAndTrackClickAsync_ExpiredLink_ReturnsExpiredReason()
    {
        var (service, db, _) = CreateSut();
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
