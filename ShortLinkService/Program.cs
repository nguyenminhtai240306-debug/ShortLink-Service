using System.IO.Compression;
using System.Threading.RateLimiting;
using FluentValidation;
using FluentValidation.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Serilog;
using ShortLinkService.Data;
using ShortLinkService.Entities;
using ShortLinkService.Services;

var appStartedAtUtc = DateTime.UtcNow;
var builder = WebApplication.CreateBuilder(args);

// 0. Logging với Serilog (đọc cấu hình từ appsettings.json: Console + File theo ngày)
builder.Host.UseSerilog((context, services, configuration) =>
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services));

// 0.5. Nén phản hồi HTTP (Brotli + Gzip) giúp giảm ~75-80% dung lượng tải trang HTML/CSS/JS và JSON API
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat(new[]
    {
        "application/json",
        "application/javascript",
        "text/css",
        "text/html",
        "image/svg+xml"
    });
});
builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

// 1. Database (EF Core + MS SQL Server)
builder.Services.AddDbContext<AppDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// 2. Đăng ký MemoryCache (cache ngắn hạn cho KPI Summary & Admin Search), Redis Cache (fallback an toàn) & các Service nghiệp vụ
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IShortLinkCache, RedisShortLinkCache>();
builder.Services.AddScoped<IShortLinkService, LinkService>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddHostedService<AdminDatabaseWarmupService>();

// 3. Xác thực Session truyền thống (lưu phiên trên RAM Server + Cookie HttpOnly, phân quyền User / Admin)
if (builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
}
else
{
    var keysDir = new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "DataProtectionKeys"));
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(keysDir)
        .SetApplicationName("ShortLinkService");
}

var sessionTimeoutMinutes = builder.Configuration.GetValue("Session:IdleTimeoutMinutes", 720);
builder.Services.AddDistributedMemoryCache();
builder.Services.AddSession(options =>
{
    options.Cookie.Name = SessionAuthDefaults.CookieName;
    options.Cookie.HttpOnly = true;
    options.Cookie.IsEssential = true;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    options.IdleTimeout = TimeSpan.FromMinutes(sessionTimeoutMinutes > 0 ? sessionTimeoutMinutes : 720);
});

builder.Services.AddSingleton<IActiveSessionRegistry, InMemoryActiveSessionRegistry>();
builder.Services
    .AddAuthentication(SessionAuthDefaults.AuthenticationScheme)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(
        SessionAuthDefaults.AuthenticationScheme, _ => { });

builder.Services.AddAuthorization();

// 3.5. Rate Limiting chống spam rút gọn nhanh (khách vãng lai) và chống brute-force Đăng nhập / Đăng ký
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        var retryAfterSeconds = 60;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) && retryAfter.TotalSeconds > 0)
        {
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        context.HttpContext.Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
        context.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        var isAuthEndpoint = context.HttpContext.Request.Path.StartsWithSegments("/api/auth");
        var message = isAuthEndpoint
            ? $"Bạn thao tác đăng nhập/đăng ký quá nhiều lần. Vui lòng thử lại sau {retryAfterSeconds} giây."
            : $"Bạn đang rút gọn quá nhanh. Vui lòng thử lại sau {retryAfterSeconds} giây hoặc đăng nhập tài khoản.";

        await context.HttpContext.Response.WriteAsJsonAsync(new { message, retryAfterSeconds }, token);
    };

    options.AddPolicy("PublicShorten", httpContext =>
    {
        var config = httpContext.RequestServices.GetRequiredService<IConfiguration>();
        var limit = config.GetValue("RateLimiting:PublicShortenPermitLimit", 15);
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limit > 0 ? limit : 15,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });

    options.AddPolicy("AuthLimit", httpContext =>
    {
        var config = httpContext.RequestServices.GetRequiredService<IConfiguration>();
        var limit = config.GetValue("RateLimiting:AuthPermitLimit", 10);
        return RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limit > 0 ? limit : 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
    });
});

// 4. CORS (hỗ trợ gửi kèm Cookie Session khi cần)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
        policy.SetIsOriginAllowed(_ => true)
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials());
});

builder.Services.AddControllers();
builder.Services.AddFluentValidationAutoValidation();
builder.Services.AddValidatorsFromAssemblyContaining<Program>();
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "ShortLink Service API",
        Version = "v1",
        Description = "Dịch vụ rút gọn URL đa người dùng (User & Admin, Session Auth với Cookie HttpOnly, ASP.NET Core 8 + EF Core + SQL Server + Redis)."
    });
});

var app = builder.Build();

// Tự động khởi tạo tài khoản Admin mặc định nếu chưa có
await AdminSeeder.SeedDefaultAdminAsync(app.Services);

// Global Exception Handler: bắt mọi lỗi chưa xử lý, ghi log Serilog và luôn trả JSON gọn sạch (không lộ stack trace)
app.UseExceptionHandler(exceptionApp =>
{
    exceptionApp.Run(async context =>
    {
        var exceptionFeature = context.Features.Get<IExceptionHandlerPathFeature>();
        if (exceptionFeature?.Error is not null)
        {
            Log.Error(
                exceptionFeature.Error,
                "Lỗi hệ thống chưa xử lý tại {Path} (TraceId={TraceId})",
                exceptionFeature.Path,
                context.TraceIdentifier);
        }

        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "application/json; charset=utf-8";
        await context.Response.WriteAsJsonAsync(new
        {
            message = "Hệ thống đang gặp sự cố tạm thời. Vui lòng thử lại sau.",
            traceId = context.TraceIdentifier
        });
    });
});

// Header bảo mật cơ bản cho mọi phản hồi HTTP
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    await next();
});

app.UseResponseCompression();
app.UseCors("AllowAll");

// Phục vụ giao diện Frontend tách riêng tại wwwroot/ (index.html, css/styles.css, js/app.js)
app.UseDefaultFiles();
app.UseStaticFiles();

// Ghi log gọn mỗi HTTP request (Method, Path, StatusCode, Elapsed ms)
app.UseSerilogRequestLogging();

app.UseRateLimiter();

// Bật Session trước Authentication để SessionAuthenticationHandler đọc được phiên đăng nhập
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

// Health Check Endpoint (công khai - phục vụ Docker / giám sát trạng thái Server & Database)
app.MapGet("/health", async (AppDbContext db, IConfiguration config) =>
{
    var dbConnected = false;
    try
    {
        dbConnected = await db.Database.CanConnectAsync();
    }
    catch
    {
        dbConnected = false;
    }

    var payload = new
    {
        status = dbConnected ? "Healthy" : "Unhealthy",
        timestampUtc = DateTime.UtcNow,
        uptimeSeconds = (long)(DateTime.UtcNow - appStartedAtUtc).TotalSeconds,
        database = dbConnected ? "Connected" : "Disconnected",
        redisEnabled = config.GetValue("Redis:Enabled", true)
    };

    return dbConnected
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
}).AllowAnonymous();

// Configure Swagger (chỉ cho phép Admin đã đăng nhập Session truy cập)
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/swagger"))
        {
            var isAdmin = context.User.Identity?.IsAuthenticated == true
                          && context.User.IsInRole(UserRoles.Admin);

            if (!isAdmin)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                context.Response.ContentType = "application/json; charset=utf-8";
                await context.Response.WriteAsJsonAsync(new
                {
                    message = "Truy cập bị từ chối (403 Forbidden). Chỉ quản trị viên (Admin) đã đăng nhập mới được phép mở Swagger."
                });
                return;
            }
        }

        await next();
    });

    app.UseSwagger();
    app.UseSwaggerUI();
}

app.MapControllers();

app.Run();

public partial class Program { }
