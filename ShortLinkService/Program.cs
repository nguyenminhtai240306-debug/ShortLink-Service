using FluentValidation;
using FluentValidation.AspNetCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi.Models;
using Serilog;
using ShortLinkService.Data;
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

// 2. Đăng ký Redis Cache (fallback an toàn nếu chưa bật Redis) & Service nghiệp vụ
builder.Services.AddSingleton<IShortLinkCache, RedisShortLinkCache>();
builder.Services.AddScoped<IShortLinkService, LinkService>();

// 3. CORS (cho phép Frontend gọi API thuận tiện khi phát triển)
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
        Description = "Dịch vụ rút gọn URL, quản lý liên kết và theo dõi lượt click (ASP.NET Core 8 + EF Core + SQL Server)."
    });
});

var app = builder.Build();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors("AllowAll");

// Phục vụ giao diện Frontend tại wwwroot/index.html
app.UseDefaultFiles();
app.UseStaticFiles();

// Ghi log gọn mỗi HTTP request (Method, Path, StatusCode, Elapsed ms)
app.UseSerilogRequestLogging();

app.UseAuthorization();

app.MapControllers();

app.Run();

public partial class Program { }
