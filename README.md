# ShortLink Service — Dịch vụ rút gọn URL

Dịch vụ rút gọn URL xây dựng bằng **ASP.NET Core 8 Web API**, **Entity Framework Core**, **MS SQL Server**, tích hợp sẵn giao diện Web HTML quản lý trực quan và đầy đủ các thành phần mở rộng chuẩn production (**FluentValidation**, **Serilog**, **Redis Cache**, **xUnit + Moq + WebApplicationFactory**).

---

## 1. Tính năng chính

- **Tạo link rút gọn:** Nhập URL dài, hỗ trợ đặt mã tùy chỉnh (custom alias) hoặc tự sinh mã ngẫu nhiên 6 ký tự chống trùng, thêm tên gợi nhớ và ngày hết hạn.
- **Quản lý liên kết (CRUD):** Xem danh sách, tìm kiếm, lọc theo trạng thái (*Đang hoạt động* / *Tạm ngưng*), sắp xếp (*Mới nhất* / *Nhiều click nhất*), chỉnh sửa, bật/tắt trạng thái và xóa.
- **Chuyển hướng thật (HTTP 302) & Theo dõi lượt click:** Tự động tăng tổng lượt click, lưu chi tiết từng lượt truy cập (`ClickLogs`), hiển thị thống kê 4 chỉ số KPI, biểu đồ cột 7 ngày gần nhất và tạo/tải mã QR Code (PNG).
- **Tối ưu & giám sát:**
  - Validate dữ liệu đầu vào tự động bằng **FluentValidation**.
  - Ghi log có cấu trúc ra Console và file xoay vòng theo ngày bằng **Serilog**.
  - Cache chuyển hướng tốc độ cao bằng **Redis (`StackExchange.Redis`)** kèm cơ chế **tự fallback về SQL Server** nếu chưa bật Redis.

---

## 2. Tech Stack

| Nhóm | Thành phần | Công nghệ |
|---|---|---|
| **Thành phần chính** | Framework | ASP.NET Core 8 (Web API) |
| | ORM | Entity Framework Core 8 |
| | Database | MS SQL Server (`localhost\SQLEXPRESS`) |
| | API Docs | Swagger / Swashbuckle |
| | Frontend | HTML5 + Tailwind CSS + Chart.js + QRCode.js (`wwwroot/index.html`) |
| **Thành phần phụ** | Validation | FluentValidation (`FluentValidation.AspNetCore`) |
| | Logging | Serilog (`Serilog.AspNetCore` — Console & Rolling File) |
| | Cache | Redis (`StackExchange.Redis` + Docker Compose) |
| | Testing | xUnit + Moq + `WebApplicationFactory` (EF Core InMemory) |

---

## 3. Cấu trúc thư mục

```text
ShortLink-Service/
├── docker-compose.yml               # Khởi chạy nhanh Redis Server (cổng 6379)
├── ShortLink-Service.sln            # Solution gom API và project kiểm thử
├── ShortLinkService/                # Project ASP.NET Core 8 Web API + Frontend
│   ├── Controllers/                 # LinksController (/api/links), RedirectController (/{shortCode})
│   ├── Data/                        # AppDbContext (cấu hình bảng & index EF Core)
│   ├── DTOs/                        # Request / Response DTOs
│   ├── Entities/                    # ShortLink, ClickLog
│   ├── Migrations/                  # EF Core Migrations (InitialCreate)
│   ├── Services/                    # LinkService, RedisShortLinkCache
│   ├── Validators/                  # FluentValidation Validators
│   ├── wwwroot/index.html           # Giao diện web quản lý ShortLink
│   ├── appsettings.json             # Cấu hình SQL Server, Redis, Serilog
│   └── Program.cs                   # Cấu hình DI & HTTP Pipeline
└── ShortLinkService.Tests/          # Project kiểm thử tự động (26 tests)
    ├── Validators/                  # Unit Test cho FluentValidation
    ├── Unit/                        # Unit Test cho Controller (Moq) & Service (InMemory + Moq)
    └── Integration/                 # Integration Test với WebApplicationFactory<Program>
```

---

## 4. Yêu cầu môi trường

- [.NET 8 SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0) (`dotnet --version`)
- **MS SQL Server** (Express / Developer Edition)
- **EF Core CLI** (cài 1 lần nếu chưa có):
  ```powershell
  dotnet tool install --global dotnet-ef --version 8.0.11
  ```
- **Docker Desktop** *(tùy chọn — chỉ cần khi muốn bật Redis Cache)*

---

## 5. Hướng dẫn cài đặt & các lệnh chạy dự án

> Tất cả các lệnh bên dưới chạy tại thư mục gốc `ShortLink-Service/`.

### Bước 1: Khôi phục gói NuGet
```powershell
dotnet restore
```

### Bước 2: Bật MS SQL Server & tạo Database bằng EF Core Migration
Kiểm tra dịch vụ SQL Server đang chạy (PowerShell quyền Admin nếu cần bật):
```powershell
Get-Service 'MSSQL$SQLEXPRESS'
# Nếu đang Stopped:
Start-Service 'MSSQL$SQLEXPRESS'
```

Kiểm tra chuỗi kết nối trong `ShortLinkService/appsettings.json` (mặc định dùng `localhost\SQLEXPRESS` với Windows Authentication), sau đó chạy Migration để tạo database `ShortLinkServiceDb` cùng 2 bảng `ShortLinks` và `ClickLogs`:
```powershell
dotnet ef database update --project ShortLinkService
```

> **Một số lệnh EF Core Migration thường dùng khác:**
> ```powershell
> # Tạo migration mới sau khi sửa Entity
> dotnet ef migrations add <TenMigration> --project ShortLinkService
>
> # Xóa migration vừa tạo (khi chưa cập nhật lên SQL Server)
> dotnet ef migrations remove --project ShortLinkService
>
> # Xem danh sách migration đã/chưa áp dụng
> dotnet ef migrations list --project ShortLinkService
> ```

### Bước 3: Bật Redis Cache bằng Docker *(tùy chọn)*
Mở **Docker Desktop**, sau đó chạy:
```powershell
docker compose up -d
```

Kiểm tra container Redis đang chạy ở cổng `6379`:
```powershell
docker ps
```

Tắt Redis khi không dùng nữa:
```powershell
docker compose down
```

> *Lưu ý: Nếu bạn không bật Docker/Redis, hệ thống vẫn chạy bình thường nhờ cơ chế tự động fallback về SQL Server.*

### Bước 4: Khởi chạy ứng dụng ASP.NET Core 8
Chạy chế độ tự reload khi sửa code (khuyên dùng khi phát triển):
```powershell
dotnet watch --project ShortLinkService run
```

Hoặc chạy thông thường:
```powershell
dotnet run --project ShortLinkService
```

Chạy mở cho mạng LAN (để dùng điện thoại cùng Wi-Fi quét QR Code mở link thật):
```powershell
dotnet watch --project ShortLinkService run --urls "http://0.0.0.0:5022"
```

### Địa chỉ truy cập sau khi chạy
- **Giao diện Web quản lý:** `http://localhost:5022/`
- **Swagger UI (Tài liệu & Test API):** `http://localhost:5022/swagger`
- **Chuyển hướng rút gọn:** `http://localhost:5022/{shortCode}`

---

## 6. Các lệnh kiểm thử (Testing)

Bộ kiểm thử gồm **26 test cases** chạy trên **EF Core InMemory DB** cô lập (không làm thay đổi dữ liệu trong SQL Server thật và tự tắt Redis trong Integration Test).

### Chạy toàn bộ 26 test
```powershell
dotnet test
```

### Chạy test khi `dotnet watch` đang mở *(tránh lỗi khóa file Debug)*
```powershell
dotnet test -c Release
```

### Xem chi tiết tên và thời gian từng test case
```powershell
dotnet test -c Release --verbosity normal
```

### Chạy riêng từng nhóm test
```powershell
# Chỉ chạy Validator Tests (FluentValidation)
dotnet test -c Release --filter "FullyQualifiedName~ShortLinkValidatorTests"

# Chỉ chạy Unit Tests (Controller & Service với Moq)
dotnet test -c Release --filter "FullyQualifiedName~ShortLinkService.Tests.Unit"

# Chỉ chạy Integration Tests (WebApplicationFactory<Program>)
dotnet test -c Release --filter "FullyQualifiedName~ShortLinkApiIntegrationTests"
```

### Tóm tắt phạm vi kiểm thử
| Nhóm test | File | Số lượng | Nội dung kiểm tra |
|---|---|---:|---|
| Validator Tests | `Validators/ShortLinkValidatorTests.cs` | 10 | URL hợp lệ/lỗi, định dạng alias, từ khóa hệ thống (`api`, `swagger`), ngày hết hạn quá khứ |
| Controller Unit Tests | `Unit/LinksControllerTests.cs` | 6 | Mock `IShortLinkService` bằng Moq, kiểm tra status `200`, `204`, `302`, `404`, `409`, `410` |
| Service Unit Tests | `Unit/LinkServiceTests.cs` | 6 | Tự sinh mã 6 ký tự, chống trùng `409`, ghi `ClickLog`, link hết hạn, Redis Cache HIT/MISS/Invalidation |
| Integration Tests | `Integration/ShortLinkApiIntegrationTests.cs` | 4 | Chạy full HTTP pipeline (`POST` → `GET` → `Redirect 302` → `Stats` → `PUT` → `PATCH` → `410` → `DELETE` → `404`, `400`, `409`) |

---

## 7. Danh sách API Endpoints

| Method | Endpoint | Mô tả | Mã phản hồi |
|---|---|---|---|
| `GET` | `/api/links` | Lấy danh sách link (hỗ trợ `?search=`, `&status=active\|paused`, `&sort=newest\|most_clicks`) | `200` |
| `GET` | `/api/links/{id}` | Xem chi tiết 1 link kèm mảng `dailyClicks` 7 ngày | `200`, `404` |
| `GET` | `/api/links/{id}/stats` | Xem thống kê lượt click 7 ngày gần nhất | `200`, `404` |
| `POST` | `/api/links` | Tạo mới link rút gọn | `201`, `400`, `409` |
| `PUT` | `/api/links/{id}` | Cập nhật URL gốc, mã rút gọn, ghi chú, ngày hết hạn | `200`, `400`, `404`, `409` |
| `PATCH` | `/api/links/{id}/toggle` | Bật/tắt nhanh trạng thái hoạt động của link | `200`, `404` |
| `DELETE` | `/api/links/{id}` | Xóa link (tự động xóa kèm `ClickLogs`) | `204`, `404` |
| `GET` | `/{shortCode}` | Chuyển hướng thật (HTTP 302) sang URL gốc & ghi nhận lượt click | `302`, `404`, `410` |

---

## 8. Logging & Xử lý lỗi thường gặp

- **Xem file log Serilog:** tự động lưu theo ngày tại `ShortLinkService/logs/shortlink-YYYYMMDD.log` (giữ tối đa 14 ngày gần nhất).
- **Lỗi trùng cổng `5022` (`address already in use`):** tắt tab Terminal đang chạy `dotnet watch` cũ bằng `Ctrl + C`, hoặc chạy lệnh giải phóng cổng:
  ```powershell
  Get-NetTCPConnection -LocalPort 5022 -ErrorAction SilentlyContinue | ForEach-Object { Stop-Process -Id $_.OwningProcess -Force }
  ```
