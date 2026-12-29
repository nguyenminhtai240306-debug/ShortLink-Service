using System.Threading.RateLimiting;
using FluentValidation;
using FluentValidation.AspNetCore;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Serilog;
using ShortLinkService.Data;
using ShortLinkService.Entities;
using ShortLinkService.Services;

var builder = WebApplication.CreateBuilder(args);

// 0. Logging với Serilog (đọc cấu hình từ appsettings.json: Console + File theo ngày)
builder.Host.UseSerilog((context, services, configuration) =>
    configuration
        .ReadFrom.Configuration(context.Configuration)
        .ReadFrom.Services(services));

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

builder.Services
    .AddAuthentication(SessionAuthDefaults.AuthenticationScheme)
    .AddScheme<AuthenticationSchemeOptions, SessionAuthenticationHandler>(
        SessionAuthDefaults.AuthenticationScheme, _ => { });

builder.Services.AddAuthorization();

// 3.5. Rate Limiting chống spam cho API rút gọn nhanh của khách vãng lai (15 lượt/phút mỗi IP)
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            message = "Bạn đang rút gọn quá nhanh. Vui lòng thử lại sau 1 phút hoặc đăng nhập tài khoản."
        }, token);
    };

    options.AddPolicy("PublicShorten", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 15,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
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

app.UseCors("AllowAll");

// Phục vụ giao diện Frontend tại wwwroot/index.html
app.UseDefaultFiles();
app.UseStaticFiles();

// Ghi log gọn mỗi HTTP request (Method, Path, StatusCode, Elapsed ms)
app.UseSerilogRequestLogging();

app.UseRateLimiter();

// Bật Session trước Authentication để SessionAuthenticationHandler đọc được phiên đăng nhập
app.UseSession();
app.UseAuthentication();
app.UseAuthorization();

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
