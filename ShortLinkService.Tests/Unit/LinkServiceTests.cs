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
    private static readonly UserContext UserA = new(1, false);
    private static readonly UserContext UserB = new(2, false);
    private static readonly UserContext Admin = new(99, true);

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
        }, "http://localhost:5022", UserA);

        Assert.True(result.Success);
        Assert.Equal(201, result.StatusCode);
        Assert.NotNull(result.Data);
        Assert.Equal(6, result.Data!.ShortCode.Length);
        Assert.Equal(UserA.UserId, result.Data.OwnerUserId);
        Assert.Equal($"http://localhost:5022/{result.Data.ShortCode}", result.Data.ShortUrl);
        Assert.Equal(1, await db.ShortLinks.CountAsync());
        cacheMock.Verify(c => c.SetAsync(It.Is<CachedShortLink>(x => x.ShortCode == result.Data.ShortCode), null), Times.Once);
    }

    [Fact]
    public async Task CreateAsync_DuplicateShortCode_Returns409WithUniqueSuggestedCode()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/same-url",
            ShortCode = "sale"
        }, "http://localhost:5022", UserA);

        var duplicate = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/same-url",
            ShortCode = "sale"
        }, "http://localhost:5022", UserB);

        Assert.False(duplicate.Success);
        Assert.Equal(409, duplicate.StatusCode);
        Assert.Equal("sale-2", duplicate.SuggestedShortCode);

        // Dùng mã gợi ý với cùng URL gốc -> tạo thành công 201 (cho phép trùng URL gốc)
        var createdWithSuggested = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/same-url",
            ShortCode = duplicate.SuggestedShortCode
        }, "http://localhost:5022", UserB);

        Assert.True(createdWithSuggested.Success);
        Assert.Equal(201, createdWithSuggested.StatusCode);
        Assert.Equal("sale-2", createdWithSuggested.Data!.ShortCode);
    }

    [Fact]
    public async Task OwnershipIsolation_UserBCannotModifyUserALink_ButAdminCan()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        var createdByA = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://example.com/private-a",
            ShortCode = "owner-a-1"
        }, "http://localhost:5022", UserA);

        var linkId = createdByA.Data!.Id;

        // User B không thấy link của User A trong danh sách phân trang
        var userBPaged = await service.GetPagedAsync("http://localhost:5022", UserB);
        Assert.Empty(userBPaged.Items);

        // User B cố sửa / tạm ngưng / xóa -> 403 Forbidden
        var toggleByB = await service.ToggleStatusAsync(linkId, "http://localhost:5022", UserB);
        var deleteByB = await service.DeleteAsync(linkId, UserB);
        Assert.Equal(403, toggleByB.StatusCode);
        Assert.Equal(403, deleteByB.StatusCode);

        // Admin thấy link của User A và có quyền tạm ngưng / xóa
        var adminPaged = await service.GetPagedAsync("http://localhost:5022", Admin);
        Assert.Single(adminPaged.Items);

        var toggleByAdmin = await service.ToggleStatusAsync(linkId, "http://localhost:5022", Admin);
        Assert.True(toggleByAdmin.Success);
        Assert.False(toggleByAdmin.Data!.IsActive);

        var deleteByAdmin = await service.DeleteAsync(linkId, Admin);
        Assert.True(deleteByAdmin.Success);
        Assert.Equal(204, deleteByAdmin.StatusCode);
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
        }, "http://localhost:5022", UserA);

        cacheMock.Invocations.Clear();
        cacheMock.Setup(c => c.GetByCodeAsync("track-me")).ReturnsAsync((CachedShortLink?)null);

        var redirect = await service.ResolveAndTrackClickAsync("track-me", "127.0.0.1", "xUnit", null);

        Assert.True(redirect.Success);
        Assert.Equal("https://dotnet.microsoft.com/", redirect.OriginalUrl);
        cacheMock.Verify(c => c.SetAsync(It.Is<CachedShortLink>(x => x.ShortCode == "track-me"), null), Times.Once);

        var updated = await service.GetByIdAsync(created.Data!.Id, "http://localhost:5022", UserA);
        Assert.True(updated.Success);
        Assert.Equal(1, updated.Data!.Clicks);
        Assert.Equal(1, updated.Data.DailyClicks[6]);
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
            OwnerUserId = UserA.UserId,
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
        }, "http://localhost:5022", UserA);

        await service.ToggleStatusAsync(created.Data!.Id, "http://localhost:5022", UserA);
        await service.DeleteAsync(created.Data.Id, UserA);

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
            OwnerUserId = UserA.UserId,
            IsActive = true,
            ExpiresAt = DateTime.UtcNow.AddHours(-1)
        });
        await db.SaveChangesAsync();

        var result = await service.ResolveAndTrackClickAsync("old-link", null, null, null);

        Assert.False(result.Success);
        Assert.Equal(RedirectFailureReason.Expired, result.Reason);
    }

    [Fact]
    public async Task GetPagedAsync_AndGetSummaryAsync_ReturnAccuratePagesAndTotals()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        for (int i = 1; i <= 5; i++)
        {
            db.ShortLinks.Add(new ShortLink
            {
                ShortCode = $"page-code-{i}",
                OriginalUrl = "https://example.com/shared",
                OwnerUserId = UserA.UserId,
                ClickCount = i * 10,
                IsActive = i != 5,
                CreatedAt = DateTime.UtcNow.AddMinutes(i)
            });
        }
        await db.SaveChangesAsync();

        var page1 = await service.GetPagedAsync("http://localhost:5022", UserA, page: 1, pageSize: 2);
        var page3 = await service.GetPagedAsync("http://localhost:5022", UserA, page: 3, pageSize: 2);
        var clampedPage = await service.GetPagedAsync("http://localhost:5022", UserA, page: 999, pageSize: 2);
        var summary = await service.GetSummaryAsync(UserA);

        Assert.Equal(5, page1.TotalItems);
        Assert.Equal(3, page1.TotalPages);
        Assert.Equal(2, page1.Items.Count);
        Assert.Single(page3.Items);
        Assert.Equal(3, clampedPage.Page);

        Assert.Equal(5, summary.TotalLinks);
        Assert.Equal(150, summary.TotalClicks);
        Assert.Equal(4, summary.ActiveLinks);
        Assert.Equal(1, summary.PausedLinks);
        Assert.Equal("page-code-5", summary.TopLinkCode);
    }

    [Fact]
    public async Task CheckShortCodeAvailabilityAsync_ValidatesLengthFormatAndExistence()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        var existing = new ShortLink { ShortCode = "live-demo", OriginalUrl = "https://example.com", OwnerUserId = UserA.UserId };
        db.ShortLinks.Add(existing);
        await db.SaveChangesAsync();

        var tooShort = await service.CheckShortCodeAvailabilityAsync("ab");
        var tooLong = await service.CheckShortCodeAvailabilityAsync(new string('a', 41));
        var badChars = await service.CheckShortCodeAvailabilityAsync("abc&*(");
        var taken = await service.CheckShortCodeAvailabilityAsync("live-demo");
        var excludedSelf = await service.CheckShortCodeAvailabilityAsync("live-demo", excludeId: existing.Id);
        var available = await service.CheckShortCodeAvailabilityAsync("live-new-2026");

        Assert.False(tooShort.IsValid);
        Assert.False(tooLong.IsValid);
        Assert.False(badChars.IsValid);

        Assert.True(taken.IsValid);
        Assert.False(taken.IsAvailable);
        Assert.Equal("live-demo-2", taken.SuggestedShortCode);

        Assert.True(excludedSelf.IsValid);
        Assert.True(excludedSelf.IsAvailable);

        Assert.True(available.IsValid);
        Assert.True(available.IsAvailable);
    }

    [Fact]
    public async Task GetPagedAsync_OptimizedSearchAndMostClicksSort_WorkAccurately()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        db.ShortLinks.AddRange(
            new ShortLink { ShortCode = "bench-100", OriginalUrl = "https://example.com/alpha-page", Title = "Alpha Title", OwnerUserId = UserA.UserId, ClickCount = 50, CreatedAt = DateTime.UtcNow.AddMinutes(-3) },
            new ShortLink { ShortCode = "bench-101", OriginalUrl = "https://example.com/special-item-50000", Title = "Beta Title", OwnerUserId = UserA.UserId, ClickCount = 200, CreatedAt = DateTime.UtcNow.AddMinutes(-2) },
            new ShortLink { ShortCode = "other-999", OriginalUrl = "https://example.com/gamma", Title = "Chiến dịch Tết", OwnerUserId = UserA.UserId, ClickCount = 120, CreatedAt = DateTime.UtcNow.AddMinutes(-1) }
        );
        await db.SaveChangesAsync();

        // Tìm theo tiền tố ShortCode (Tầng 1 Index Seek)
        var byCodePrefix = await service.GetPagedAsync("http://localhost:5022", UserA, search: "bench-10");
        Assert.Equal(2, byCodePrefix.TotalItems);

        // Tìm theo chuỗi con bên trong URL gốc (Tầng 2)
        var byUrlPart = await service.GetPagedAsync("http://localhost:5022", UserA, search: "special-item-50000");
        Assert.Equal(1, byUrlPart.TotalItems);
        Assert.Equal("bench-101", byUrlPart.Items[0].ShortCode);

        // Tìm theo Title tiếng Việt (Tầng 2)
        var byTitle = await service.GetPagedAsync("http://localhost:5022", UserA, search: "Chiến dịch");
        Assert.Equal(1, byTitle.TotalItems);
        Assert.Equal("other-999", byTitle.Items[0].ShortCode);

        // Sắp xếp most_clicks giữ đúng thứ tự giảm dần (Deferred Join)
        var byClicks = await service.GetPagedAsync("http://localhost:5022", UserA, sort: "most_clicks");
        Assert.Equal(new[] { "bench-101", "other-999", "bench-100" }, byClicks.Items.Select(x => x.ShortCode).ToArray());
    }

    [Fact]
    public async Task AdminGlobalSearch_MatchesByOriginalHostAndTitlePrefix_AndAutoExtractsHostOnCreate()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        var created = await service.CreateAsync(new CreateShortLinkRequest
        {
            OriginalUrl = "https://www.github.com/dotnet/aspnetcore",
            ShortCode = "gh-asp",
            Title = "ASP.NET Core Repo"
        }, "http://localhost:5022", UserA);

        Assert.True(created.Success);
        var saved = await db.ShortLinks.FindAsync(created.Data!.Id);
        Assert.Equal("github.com", saved!.OriginalHost);

        // Admin tìm theo tên miền (OriginalHost Index Seek)
        var byHost = await service.GetPagedAsync("http://localhost:5022", Admin, search: "github.com");
        Assert.Equal(1, byHost.TotalItems);
        Assert.Equal("gh-asp", byHost.Items[0].ShortCode);

        // Admin tìm theo URL root có www (chuẩn hóa bỏ www.)
        var byRootUrl = await service.GetPagedAsync("http://localhost:5022", Admin, search: "https://www.github.com");
        Assert.Equal(1, byRootUrl.TotalItems);
        Assert.Equal("gh-asp", byRootUrl.Items[0].ShortCode);

        // Admin tìm theo đầu Title (Title Index Seek)
        var byTitlePrefix = await service.GetPagedAsync("http://localhost:5022", Admin, search: "ASP.NET Core");
        Assert.Equal(1, byTitlePrefix.TotalItems);
        Assert.Equal("gh-asp", byTitlePrefix.Items[0].ShortCode);

        // User A (chủ sở hữu) cũng được hưởng tìm kiếm theo tên miền & đầu Title
        var userAByHost = await service.GetPagedAsync("http://localhost:5022", UserA, search: "github.com");
        var userAByTitle = await service.GetPagedAsync("http://localhost:5022", UserA, search: "ASP.NET Core");
        Assert.Equal(1, userAByHost.TotalItems);
        Assert.Equal(1, userAByTitle.TotalItems);

        // User B không thấy link của User A dù tìm đúng tên miền / Title (đảm bảo cô lập dữ liệu)
        var userBByHost = await service.GetPagedAsync("http://localhost:5022", UserB, search: "github.com");
        var userBByTitle = await service.GetPagedAsync("http://localhost:5022", UserB, search: "ASP.NET Core");
        Assert.Equal(0, userBByHost.TotalItems);
        Assert.Equal(0, userBByTitle.TotalItems);
    }

    [Fact]
    public async Task GetPagedAsync_ReverseOffsetOnSecondHalf_ReturnsExactSameDescendingOrder()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        var baseTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        for (int i = 1; i <= 25; i++)
        {
            db.ShortLinks.Add(new ShortLink
            {
                ShortCode = $"rev-{i:D2}",
                OriginalUrl = $"https://example.com/{i}",
                OwnerUserId = UserA.UserId,
                ClickCount = i * 5,
                CreatedAt = baseTime.AddMinutes(i)
            });
        }
        await db.SaveChangesAsync();

        // 25 dòng, 10 dòng/trang -> Trang 1 (25..16), Trang 2 (15..06), Trang 3 (05..01, dùng Reverse-Offset!)
        var page1 = await service.GetPagedAsync("http://localhost:5022", UserA, page: 1, pageSize: 10, sort: "newest");
        var page2 = await service.GetPagedAsync("http://localhost:5022", UserA, page: 2, pageSize: 10, sort: "newest");
        var page3 = await service.GetPagedAsync("http://localhost:5022", UserA, page: 3, pageSize: 10, sort: "newest");

        Assert.Equal(new[] { "rev-25", "rev-24", "rev-23", "rev-22", "rev-21", "rev-20", "rev-19", "rev-18", "rev-17", "rev-16" },
            page1.Items.Select(x => x.ShortCode).ToArray());
        Assert.Equal(new[] { "rev-15", "rev-14", "rev-13", "rev-12", "rev-11", "rev-10", "rev-09", "rev-08", "rev-07", "rev-06" },
            page2.Items.Select(x => x.ShortCode).ToArray());
        Assert.Equal(new[] { "rev-05", "rev-04", "rev-03", "rev-02", "rev-01" },
            page3.Items.Select(x => x.ShortCode).ToArray());

        // Kiểm tra thêm với sort=most_clicks ở trang cuối
        var clicksLastPage = await service.GetPagedAsync("http://localhost:5022", UserA, page: 3, pageSize: 10, sort: "most_clicks");
        Assert.Equal(new[] { "rev-05", "rev-04", "rev-03", "rev-02", "rev-01" },
            clicksLastPage.Items.Select(x => x.ShortCode).ToArray());
    }

    [Fact]
    public async Task AdminScopeSeparation_AllUsersShowsOnlyUsers_AndOnlyMineShowsOnlyAdmin()
    {
        var (service, db, _) = CreateSut();
        await using var _ = db;

        db.ShortLinks.AddRange(
            new ShortLink { ShortCode = "admin-only-1", OriginalUrl = "https://example.com/admin", OwnerUserId = Admin.UserId, ClickCount = 500 },
            new ShortLink { ShortCode = "user-a-1", OriginalUrl = "https://example.com/user-a", OwnerUserId = UserA.UserId, ClickCount = 20 },
            new ShortLink { ShortCode = "guest-link-1", OriginalUrl = "https://example.com/guest", OwnerUserId = null, ClickCount = 5 }
        );
        await db.SaveChangesAsync();

        // Admin xem "Tất cả User" (onlyMine = false) -> CHỈ thấy link của User & khách, KHÔNG thấy link của Admin
        var allUsersPaged = await service.GetPagedAsync("http://localhost:5022", Admin, onlyMine: false);
        var allUsersSummary = await service.GetSummaryAsync(Admin, onlyMine: false);

        Assert.Equal(2, allUsersPaged.TotalItems);
        Assert.DoesNotContain(allUsersPaged.Items, x => x.ShortCode == "admin-only-1");
        Assert.Contains(allUsersPaged.Items, x => x.ShortCode == "user-a-1");
        Assert.Contains(allUsersPaged.Items, x => x.ShortCode == "guest-link-1");
        Assert.Equal(2, allUsersSummary.TotalLinks);
        Assert.Equal(25, allUsersSummary.TotalClicks);
        Assert.Equal("user-a-1", allUsersSummary.TopLinkCode);

        // Admin xem "Chỉ của tôi" (onlyMine = true) -> CHỈ thấy link của chính Admin
        var onlyMinePaged = await service.GetPagedAsync("http://localhost:5022", Admin, onlyMine: true);
        var onlyMineSummary = await service.GetSummaryAsync(Admin, onlyMine: true);

        Assert.Equal(1, onlyMinePaged.TotalItems);
        Assert.Single(onlyMinePaged.Items);
        Assert.Equal("admin-only-1", onlyMinePaged.Items[0].ShortCode);
        Assert.Equal(1, onlyMineSummary.TotalLinks);
        Assert.Equal(500, onlyMineSummary.TotalClicks);
        Assert.Equal("admin-only-1", onlyMineSummary.TopLinkCode);
    }
}
