# Hệ thống xử lý video bất đồng bộ

Đồ án Đề tài 14 thuộc môn Phát triển ứng dụng phân tán: xây dựng API nhận video, tạo yêu cầu xử lý bất đồng bộ và lưu dữ liệu vào PostgreSQL.

## Công nghệ và cấu trúc

- .NET 10, ASP.NET Core Minimal API, .NET Worker Service.
- Entity Framework Core và PostgreSQL.
- Docker Compose hiện chạy PostgreSQL cho phát triển cục bộ. RabbitMQ, FFmpeg/FFprobe và Web Client chưa được tích hợp.

```text
src/
  AsyncVideoProcessing.Shared/  Entity, DbContext, cấu hình EF Core
  MediaApi/                     ASP.NET Core API và migration
  MediaWorker/                  Worker Service (khung ban đầu)
web/Media.Web/                  Dành cho Web Client
tests/
  MediaDatabase.IntegrationTests/ Kiểm thử PostgreSQL/EF Core
  Media.Worker.Tests/           Dành cho kiểm thử Worker
docs/                           Tài liệu yêu cầu và kiến trúc
storage/                        Dữ liệu cục bộ (không đưa nội dung vào Git)
```

## Trạng thái sau tuần 3

- Đã khảo sát cấu trúc, solution, project, cấu hình, entity, DbContext, migration và Git.
- Đã chuẩn hóa README, `.gitignore`, cấu hình connection string và loại bỏ endpoint thời tiết mẫu.
- Đã tạo checklist yêu cầu và tài liệu kiến trúc ban đầu trong `docs/`.
- Đã khắc phục cảnh báo bảo mật của `Microsoft.OpenApi` bằng cách nâng phiên bản lên 2.7.5.
- Đã áp dụng hai migration và kiểm thử lưu/truy vấn Video–Job trên PostgreSQL 16 cục bộ.
- Media API hỗ trợ upload, truy vấn Video/Job, lọc/phân trang và tạo Job với Outbox trong cùng transaction.
- Upload mặc định giới hạn 500.000.000 byte; định dạng được nhận diện bằng chữ ký cơ bản, chưa dùng FFprobe.
- Integration test API/Database: 15 test pass trên PostgreSQL.
- Tài khoản database chỉ nằm trong `.env` cục bộ (được Git ignore), không commit vào source.
- `/health` chỉ xác nhận API đang phản hồi, không kiểm tra kết nối database.
- Worker hiện chỉ là khung dịch vụ nền, chưa nhận hay xử lý công việc video.

## Database tuần 2

Chi tiết schema, constraints và kết quả kiểm thử ở [docs/DATABASE_DESIGN.md](docs/DATABASE_DESIGN.md). Các lệnh chạy PostgreSQL:

```powershell
if (-not (Test-Path .\.env)) { Copy-Item .\.env.example .\.env }
# Thay POSTGRES_PASSWORD trong .env bằng mật khẩu cục bộ trước khi chạy.
docker compose up -d postgres
docker compose ps

$settings = ConvertFrom-StringData ((Get-Content .\.env) -join "`n")
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=$($settings.POSTGRES_PORT);Database=$($settings.POSTGRES_DB);Username=$($settings.POSTGRES_USER);Password=$($settings.POSTGRES_PASSWORD)"
dotnet ef database update --project .\src\MediaApi\MediaApi.csproj --startup-project .\src\MediaApi\MediaApi.csproj
dotnet test .\tests\MediaDatabase.IntegrationTests\MediaDatabase.IntegrationTests.csproj
```

## Kiểm tra môi trường và build

Chạy tại thư mục gốc bằng PowerShell:

```powershell
dotnet --info
docker --version
docker compose version
git --version
dotnet sln .\AsyncVideoProcessing.slnx list
dotnet build .\AsyncVideoProcessing.slnx
dotnet list .\AsyncVideoProcessing.slnx package --vulnerable --include-transitive
git status
```

Không lưu thông tin đăng nhập database trong file cấu hình được commit. Đặt biến môi trường `ConnectionStrings__PostgreSql` cho tiến trình cần kết nối. Ví dụ dạng connection string:

```powershell
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=5432;Database=async_video;Username=postgres;Password=<mat-khau-cuc-bo>"
```

Migration nằm trong `src/MediaApi/Migrations/` và đã được áp dụng lên PostgreSQL cục bộ.

## Tài liệu

- [Checklist yêu cầu](docs/REQUIREMENTS_CHECKLIST.md)
- [Kiến trúc ban đầu](docs/ARCHITECTURE.md)
- [Thiết kế database](docs/DATABASE_DESIGN.md)
- [Tài liệu Media API](docs/API_DOCUMENTATION.md)
