using System.Text.Json;
using StackExchange.Redis;

namespace ShortLinkService.Services;

/// <summary>
/// Dịch vụ cache sử dụng StackExchange.Redis với cơ chế fallback an toàn:
/// nếu Redis chưa chạy hoặc mất kết nối, hệ thống tự động bỏ qua cache và đọc từ SQL Server mà không crash.
/// </summary>
public sealed class RedisShortLinkCache : IShortLinkCache, IDisposable
{
    private readonly bool _enabled;
    private readonly TimeSpan _defaultExpiry;
    private readonly ILogger<RedisShortLinkCache> _logger;
    private readonly Lazy<IConnectionMultiplexer?> _lazyConnection;

    public RedisShortLinkCache(IConfiguration configuration, ILogger<RedisShortLinkCache> logger)
    {
        _logger = logger;
        _enabled = configuration.GetValue("Redis:Enabled", true);
        var connectionString = configuration["Redis:ConnectionString"] ?? "localhost:6379";
        var minutes = configuration.GetValue("Redis:CacheExpirationMinutes", 30);
        _defaultExpiry = TimeSpan.FromMinutes(minutes > 0 ? minutes : 30);

        _lazyConnection = new Lazy<IConnectionMultiplexer?>(() =>
        {
            if (!_enabled || string.IsNullOrWhiteSpace(connectionString))
            {
                return null;
            }

            try
            {
                var options = ConfigurationOptions.Parse(connectionString);
                options.AbortOnConnectFail = false;
                options.ConnectTimeout = 1000;
                options.SyncTimeout = 1000;
                options.ConnectRetry = 1;

                var mux = ConnectionMultiplexer.Connect(options);
                if (mux.IsConnected)
                {
                    _logger.LogInformation("Đã kết nối Redis Cache tại {RedisEndpoint}", connectionString);
                }
                else
                {
                    _logger.LogWarning("Không thể kết nối Redis tại {RedisEndpoint}. Hệ thống sẽ tạm chạy trực tiếp qua SQL Server.", connectionString);
                }

                return mux;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Khởi tạo kết nối Redis thất bại. Hệ thống sẽ fallback về SQL Server.");
                return null;
            }
        });
    }

    private IDatabase? GetDatabase()
    {
        if (!_enabled) return null;

        var mux = _lazyConnection.Value;
        if (mux is null || !mux.IsConnected)
        {
            return null;
        }

        return mux.GetDatabase();
    }

    private static string BuildKey(string shortCode) => $"shortlink:code:{shortCode.Trim().ToLowerInvariant()}";

    public async Task<CachedShortLink?> GetByCodeAsync(string shortCode)
    {
        var db = GetDatabase();
        if (db is null) return null;

        try
        {
            var value = await db.StringGetAsync(BuildKey(shortCode));
            if (value.IsNullOrEmpty)
            {
                return null;
            }

            var cached = JsonSerializer.Deserialize<CachedShortLink>(value!);
            if (cached is not null)
            {
                _logger.LogInformation("Redis Cache HIT cho mã {ShortCode}", shortCode);
            }

            return cached;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi đọc Redis Cache cho mã {ShortCode}, fallback về SQL Server.", shortCode);
            return null;
        }
    }

    public async Task SetAsync(CachedShortLink link, TimeSpan? expiry = null)
    {
        var db = GetDatabase();
        if (db is null) return;

        try
        {
            var ttl = expiry ?? _defaultExpiry;
            var json = JsonSerializer.Serialize(link);
            await db.StringSetAsync(BuildKey(link.ShortCode), json, ttl);
            _logger.LogInformation("Redis Cache SET cho mã {ShortCode} (TTL={Minutes}m)", link.ShortCode, Math.Round(ttl.TotalMinutes, 1));
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi ghi Redis Cache cho mã {ShortCode}.", link.ShortCode);
        }
    }

    public async Task RemoveAsync(string shortCode)
    {
        var db = GetDatabase();
        if (db is null) return;

        try
        {
            await db.KeyDeleteAsync(BuildKey(shortCode));
            _logger.LogInformation("Redis Cache INVALIDATE cho mã {ShortCode}", shortCode);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi xóa Redis Cache cho mã {ShortCode}.", shortCode);
        }
    }

    public void Dispose()
    {
        if (_lazyConnection.IsValueCreated)
        {
            _lazyConnection.Value?.Dispose();
        }
    }
}
