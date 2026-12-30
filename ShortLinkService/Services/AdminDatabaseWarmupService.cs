using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using ShortLinkService.Data;
using ShortLinkService.DTOs;

namespace ShortLinkService.Services;

/// <summary>
/// Chạy ngầm 1 lần duy nhất lúc khởi động server để làm nóng Buffer Pool của các Index quan trọng
/// và nạp sẵn KPI Summary cho Admin, giúp lượt tìm kiếm / mở dashboard đầu tiên nhanh ngay lập tức.
/// </summary>
public class AdminDatabaseWarmupService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<AdminDatabaseWarmupService> _logger;

    public AdminDatabaseWarmupService(
        IServiceScopeFactory scopeFactory,
        IHostEnvironment environment,
        ILogger<AdminDatabaseWarmupService> logger)
    {
        _scopeFactory = scopeFactory;
        _environment = environment;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_environment.IsEnvironment("Testing"))
        {
            return;
        }

        // Nhường 1 giây để Kestrel mở cổng HTTP ngay lập tức, sau đó mới warm-up trong nền
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        var sw = Stopwatch.StartNew();
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var linkService = scope.ServiceProvider.GetRequiredService<IShortLinkService>();

            if (!db.Database.IsSqlServer())
            {
                return;
            }

            // 1. Làm nóng Connection Pool + nạp sẵn KPI Summary cho cả 2 chế độ xem của Admin ("Tất cả User" và "Chỉ của tôi")
            var adminId = await db.Users.AsNoTracking()
                .Where(u => u.Role == ShortLinkService.Entities.UserRoles.Admin)
                .Select(u => u.Id)
                .FirstOrDefaultAsync(stoppingToken);
            var adminContext = new UserContext(adminId, IsAdmin: true);
            await linkService.GetSummaryAsync(adminContext, onlyMine: false);
            if (adminId > 0)
            {
                await linkService.GetSummaryAsync(adminContext, onlyMine: true);
            }

            // 2. Làm nóng các B-Tree Index tìm kiếm cho Admin (ShortCode, Title, OriginalHost, CreatedAt)
            _ = await db.ShortLinks.AsNoTracking()
                .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
                .Select(x => x.Id)
                .Take(10)
                .ToListAsync(stoppingToken);

            _ = await db.ShortLinks.AsNoTracking()
                .Where(x => x.ShortCode.StartsWith("__warmup__"))
                .Select(x => x.Id)
                .Take(1)
                .ToListAsync(stoppingToken);

            _ = await db.ShortLinks.AsNoTracking()
                .Where(x => x.Title != null && x.Title.StartsWith("__warmup__"))
                .Select(x => x.Id)
                .Take(1)
                .ToListAsync(stoppingToken);

            _ = await db.ShortLinks.AsNoTracking()
                .Where(x => x.OriginalHost != null && x.OriginalHost.StartsWith("__warmup__"))
                .Select(x => x.Id)
                .Take(1)
                .ToListAsync(stoppingToken);

            sw.Stop();
            _logger.LogInformation("Admin Buffer Pool & Cache Warm-up hoàn tất trong {ElapsedMs:N0} ms.", sw.Elapsed.TotalMilliseconds);
        }
        catch (OperationCanceledException)
        {
            // Server đang dừng
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Bỏ qua lỗi nhẹ trong quá trình Admin Warm-up lúc khởi động.");
        }
    }
}
