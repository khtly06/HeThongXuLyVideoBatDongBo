# Hệ thống xử lý video bất đồng bộ

Đồ án Đề tài 14 thuộc môn Phát triển ứng dụng phân tán: xây dựng API nhận video, tạo yêu cầu xử lý bất đồng bộ và lưu dữ liệu vào PostgreSQL.

## Công nghệ và cấu trúc

- .NET 10, ASP.NET Core Minimal API, .NET Worker Service.
- Entity Framework Core và PostgreSQL.
- Docker Compose chạy PostgreSQL và RabbitMQ cho phát triển cục bộ. FFmpeg/FFprobe và Web Client chưa được tích hợp.

```text
src/
  AsyncVideoProcessing.Shared/  Entity, DbContext, cấu hình EF Core
  MediaApi/                     ASP.NET Core API và migration
  MediaWorker/                  Worker Service (khung ban đầu)
web/Media.Web/                  Dành cho Web Client
tests/
  MediaDatabase.IntegrationTests/ Kiểm thử API/PostgreSQL/RabbitMQ
  Media.Worker.Tests/           Dành cho kiểm thử Worker
docs/                           Tài liệu yêu cầu và kiến trúc
storage/                        Dữ liệu cục bộ (không đưa nội dung vào Git)
```

## Trạng thái sau tuần 4

- Đã khảo sát cấu trúc, solution, project, cấu hình, entity, DbContext, migration và Git.
- Đã chuẩn hóa README, `.gitignore`, cấu hình connection string và loại bỏ endpoint thời tiết mẫu.
- Đã tạo checklist yêu cầu và tài liệu kiến trúc ban đầu trong `docs/`.
- Đã khắc phục cảnh báo bảo mật của `Microsoft.OpenApi` bằng cách nâng phiên bản lên 2.7.5.
- Đã áp dụng hai migration và kiểm thử lưu/truy vấn Video–Job trên PostgreSQL 16 cục bộ.
- Media API hỗ trợ upload, truy vấn Video/Job, lọc/phân trang và tạo Job với Outbox trong cùng transaction.
- Upload mặc định giới hạn 500.000.000 byte; định dạng được nhận diện bằng chữ ký cơ bản, chưa dùng FFprobe.
- Integration test API/Database/RabbitMQ: 16 test pass trên PostgreSQL và RabbitMQ thật.
- Media API có Outbox Publisher nền, durable exchange/queue, persistent messages và publisher confirms; đã kiểm tra retry khi broker dừng rồi khởi động lại. Tuần 4 build 0 warning/0 error và package audit không phát hiện lỗ hổng.
- Tài khoản database và RabbitMQ chỉ nằm trong `.env` cục bộ (được Git ignore), không commit vào source.
- `/health` chỉ xác nhận API đang phản hồi, không kiểm tra kết nối database.
- Worker hiện chỉ là khung dịch vụ nền, chưa nhận hay xử lý công việc video.

## Database tuần 2

Chi tiết schema, constraints và kết quả kiểm thử ở [docs/DATABASE_DESIGN.md](docs/DATABASE_DESIGN.md). Các lệnh chạy PostgreSQL:

```powershell
if (-not (Test-Path .\.env)) { Copy-Item .\.env.example .\.env }
# Đặt mật khẩu local riêng cho PostgreSQL và RabbitMQ trong .env.
docker compose up -d postgres rabbitmq
docker compose ps

$settings = ConvertFrom-StringData ((Get-Content .\.env) -join "`n")
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=$($settings.POSTGRES_PORT);Database=$($settings.POSTGRES_DB);Username=$($settings.POSTGRES_USER);Password=$($settings.POSTGRES_PASSWORD)"
$env:RabbitMq__HostName = "localhost"
$env:RabbitMq__Port = [int]$settings.RABBITMQ_PORT
$env:RabbitMq__UserName = $settings.RABBITMQ_USER
$env:RabbitMq__Password = $settings.RABBITMQ_PASSWORD
dotnet ef database update --project .\src\MediaApi\MediaApi.csproj --startup-project .\src\MediaApi\MediaApi.csproj
$env:RabbitMq__VirtualHost = "/"
dotnet test .\AsyncVideoProcessing.slnx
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

## RabbitMQ và Outbox

Tạo `.env` từ `.env.example`, đặt mật khẩu local riêng, rồi khởi động `docker compose up -d rabbitmq`. API đọc thông tin broker từ environment variables `RabbitMq__HostName`, `RabbitMq__Port`, `RabbitMq__UserName`, `RabbitMq__Password`, `RabbitMq__VirtualHost`; cấu hình topology và retry có thể ghi đè cùng tiền tố `RabbitMq__`.

Publisher gửi Outbox message theo cơ chế at-least-once. `MessageId` giữ nguyên theo Outbox ID để consumer có thể deduplicate; xem [luồng RabbitMQ và giới hạn delivery](docs/RABBITMQ_FLOW.md).

## Tài liệu

- [Checklist yêu cầu](docs/REQUIREMENTS_CHECKLIST.md)
- [Kiến trúc ban đầu](docs/ARCHITECTURE.md)
- [Thiết kế database](docs/DATABASE_DESIGN.md)
- [Tài liệu Media API](docs/API_DOCUMENTATION.md)
- [Luồng RabbitMQ và Transactional Outbox](docs/RABBITMQ_FLOW.md)
