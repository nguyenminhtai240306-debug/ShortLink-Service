using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Threading.RateLimiting;
using FluentValidation;
using FluentValidation.AspNetCore;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using Serilog;
using ShortLinkService.Controllers;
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

// 2. Đăng ký Redis Cache (fallback an toàn nếu chưa bật Redis) & các Service nghiệp vụ
builder.Services.AddSingleton<IShortLinkCache, RedisShortLinkCache>();
builder.Services.AddScoped<IShortLinkService, LinkService>();
builder.Services.AddScoped<IAuthService, AuthService>();

// 3. Xác thực JWT Bearer & Phân quyền (User / Admin)
var jwtSecretKey = builder.Configuration["Jwt:SecretKey"]
    ?? throw new InvalidOperationException("Thiếu cấu hình Jwt:SecretKey trong appsettings.json.");
var jwtIssuer = builder.Configuration["Jwt:Issuer"] ?? "ShortLinkService";
var jwtAudience = builder.Configuration["Jwt:Audience"] ?? "ShortLinkServiceUsers";

var jwtValidationParameters = new TokenValidationParameters
{
    ValidateIssuer = true,
    ValidateAudience = true,
    ValidateLifetime = true,
    ValidateIssuerSigningKey = true,
    ValidIssuer = jwtIssuer,
    ValidAudience = jwtAudience,
    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecretKey)),
    ClockSkew = TimeSpan.FromMinutes(1)
};

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = jwtValidationParameters;
    });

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

// 4. CORS (cho phép Frontend gọi API thuận tiện khi phát triển)
builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
        policy.AllowAnyOrigin()
              .AllowAnyMethod()
              .AllowAnyHeader());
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
        Description = "Dịch vụ rút gọn URL đa người dùng (User & Admin, JWT Auth, ASP.NET Core 8 + EF Core + SQL Server + Redis)."
    });

    // Hỗ trợ nút Authorize (Bearer JWT) ngay trên Swagger UI
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Dán JWT Token lấy từ POST /api/auth/login (không cần gõ chữ 'Bearer ')."
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// Tự động khởi tạo tài khoản Admin mặc định nếu chưa có
await AdminSeeder.SeedDefaultAdminAsync(app.Services);

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing"))
{
    // Chặn khách vãng lai và User thường truy cập /swagger (kể cả gõ trực tiếp URL hoặc swagger.json)
    app.Use(async (context, next) =>
    {
        if (context.Request.Path.StartsWithSegments("/swagger"))
        {
            string? token = null;

            // 1. Ưu tiên đọc Bearer Token từ Header (nếu gọi bằng tool/test)
            var authHeader = context.Request.Headers.Authorization.ToString();
            if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                token = authHeader["Bearer ".Length..].Trim();
            }

            // 2. Nếu mở trực tiếp trên trình duyệt -> đọc cookie HttpOnly đã cấp riêng cho Admin
            if (string.IsNullOrEmpty(token))
            {
                context.Request.Cookies.TryGetValue(AuthController.SwaggerAuthCookieName, out token);
            }

            var isAdmin = false;
            if (!string.IsNullOrEmpty(token))
            {
                try
                {
                    var principal = new JwtSecurityTokenHandler().ValidateToken(token, jwtValidationParameters, out _);
                    isAdmin = principal.IsInRole(UserRoles.Admin);
                }
                catch
                {
                    isAdmin = false;
                }
            }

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

app.UseCors("AllowAll");

// Phục vụ giao diện Frontend tại wwwroot/index.html
app.UseDefaultFiles();
app.UseStaticFiles();

// Ghi log gọn mỗi HTTP request (Method, Path, StatusCode, Elapsed ms)
app.UseSerilogRequestLogging();

app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();

app.Run();

public partial class Program { }
