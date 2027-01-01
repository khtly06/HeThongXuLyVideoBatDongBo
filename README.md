# Hệ thống xử lý video bất đồng bộ

Đồ án Đề tài 14 thuộc môn Phát triển ứng dụng phân tán: xây dựng API nhận video, tạo yêu cầu xử lý bất đồng bộ và lưu dữ liệu vào PostgreSQL.

## Công nghệ và cấu trúc

- .NET 10, ASP.NET Core Minimal API, .NET Worker Service.
- Entity Framework Core và PostgreSQL.
- Docker Compose chạy PostgreSQL, RabbitMQ, Media API, Media Worker và Web Client; Worker image bao gồm FFmpeg/FFprobe.

```text
src/
  AsyncVideoProcessing.Shared/  Entity, DbContext, cấu hình EF Core
  MediaApi/                     ASP.NET Core API và migration
  MediaWorker/                  RabbitMQ consumer và xử lý FFmpeg/FFprobe
web/Media.Web/                  Giao diện tiếng Việt (HTML/CSS/JavaScript)
tests/
  MediaDatabase.IntegrationTests/ Kiểm thử API/PostgreSQL/RabbitMQ/Worker
  MediaSystem.UnitTests/         Kiểm thử logic thuần xUnit
docs/                           Tài liệu yêu cầu và kiến trúc
storage/                        Dữ liệu cục bộ (không đưa nội dung vào Git)
```

## Trạng thái sau tuần 8

- Đã khảo sát cấu trúc, solution, project, cấu hình, entity, DbContext, migration và Git.
- Đã chuẩn hóa README, `.gitignore`, cấu hình connection string và loại bỏ endpoint thời tiết mẫu.
- Đã tạo checklist yêu cầu và tài liệu kiến trúc ban đầu trong `docs/`.
- Đã khắc phục cảnh báo bảo mật của `Microsoft.OpenApi` bằng cách nâng phiên bản lên 2.7.5.
- Đã áp dụng hai migration và kiểm thử lưu/truy vấn Video–Job trên PostgreSQL 16 cục bộ.
- Media API hỗ trợ upload, truy vấn Video/Job, lọc/phân trang và tạo Job với Outbox trong cùng transaction.
- Upload mặc định giới hạn 500.000.000 byte; định dạng được nhận diện bằng chữ ký cơ bản, chưa dùng FFprobe.
- Integration test API/Database/RabbitMQ/Worker: 34 test pass trên PostgreSQL và RabbitMQ thật; Worker xử lý video mẫu bằng FFmpeg/FFprobe.
- Unit tests xUnit: 22 test cho TaskType validation, retry delay, giới hạn số lần thử và xử lý message trùng; tuần 8 xác minh tổng cộng 56 test pass.
- Worker có Main/Retry/Dead Letter Queue bền vững; retry hữu hạn, publish confirm trước ACK, phân biệt lỗi vĩnh viễn/tạm thời và lưu lỗi Job.
- Claim Job atomic có fencing, gia hạn lease; Worker phục hồi delivery chưa ACK sau shutdown, job hết lease và kết nối RabbitMQ bị đóng.
- FFmpeg/FFprobe 9.1 đã chạy thực tế: tạo thumbnail JPEG, đọc duration/dimensions/frame rate/format/video+audio codec/file size, lưu metadata vào PostgreSQL.
- Build đạt 0 warning/0 error và package audit không phát hiện lỗ hổng.
- Tài khoản database và RabbitMQ chỉ nằm trong `.env` cục bộ (được Git ignore), không commit vào source.
- `/health` chỉ xác nhận API đang phản hồi, không kiểm tra kết nối database.
- Worker xử lý Thumbnail và Metadata; Transcode chưa được triển khai.
- Web Client tiếng Việt dùng HTML/CSS/JavaScript thuần, dữ liệu thực từ Media API; upload, danh sách, dashboard, metadata, thumbnail và theo dõi Job đã chạy thử qua trình duyệt.
- Docker Compose đã build/chạy đủ PostgreSQL, RabbitMQ, Media API, Media Worker và Web Client; kiểm thử upload và hai loại job end-to-end qua Web Client hoàn tất.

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
$env:RabbitMq__VirtualHost = "/"
$env:RabbitMq__ManagementPort = [int]$settings.RABBITMQ_MANAGEMENT_PORT
$env:MediaWorker__FfmpegPath = "ffmpeg"
$env:MediaWorker__FfprobePath = "ffprobe"
dotnet ef database update --project .\src\MediaApi\MediaApi.csproj --startup-project .\src\MediaApi\MediaApi.csproj
dotnet test .\AsyncVideoProcessing.slnx -m:1
```

## Chạy toàn hệ thống bằng Docker Compose

Docker Desktop (Linux containers) và Docker Compose v2 được yêu cầu. Sao chép `.env.example` thành `.env`, thay các mật khẩu mẫu bằng mật khẩu local riêng, rồi kiểm tra cấu hình và khởi động:

```powershell
if (-not (Test-Path .\.env)) { Copy-Item .\.env.example .\.env }
# Sửa POSTGRES_PASSWORD và RABBITMQ_PASSWORD trong .env trước khi chạy.
docker compose config -q
docker compose up -d --build
docker compose ps
docker compose logs --tail=100 media-api
docker compose logs --tail=100 media-worker
```

Mở Web Client tại `http://localhost:8080`, API tại `http://localhost:5137` và RabbitMQ Management tại `http://localhost:15672` (dùng thông tin trong `.env`). Nếu các cổng host đang được ứng dụng khác sử dụng, đổi `MEDIA_API_PORT`, `WEB_CLIENT_PORT`, `POSTGRES_PORT`, `RABBITMQ_PORT` hoặc `RABBITMQ_MANAGEMENT_PORT` trong `.env`; các container vẫn kết nối nhau bằng tên service và cổng nội bộ.

API áp dụng EF Core migrations trước khi báo healthy. PostgreSQL, RabbitMQ và Storage dùng named volume riêng; API và Worker chia sẻ cùng `media_storage`. `docker compose down` chỉ dừng/xóa container và network, giữ nguyên dữ liệu. **Không dùng `docker compose down -v` nếu chưa chủ động sao lưu và đồng ý xóa volume.**

## Chạy Media API và Worker ngoài Docker

Worker cần cùng PostgreSQL, RabbitMQ và thư mục Storage mà API sử dụng. Cài FFmpeg/FFprobe và bảo đảm `ffmpeg`/`ffprobe` nằm trong `PATH` (hoặc đặt `MediaWorker__FfmpegPath` và `MediaWorker__FfprobePath` thành đường dẫn executable). Toàn bộ integration test cũng cần các biến này. Trong mỗi terminal, nạp cấu hình:

```powershell
$settings = ConvertFrom-StringData ((Get-Content .\.env) -join "`n")
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=$($settings.POSTGRES_PORT);Database=$($settings.POSTGRES_DB);Username=$($settings.POSTGRES_USER);Password=$($settings.POSTGRES_PASSWORD)"
$env:RabbitMq__HostName = "localhost"
$env:RabbitMq__Port = [int]$settings.RABBITMQ_PORT
$env:RabbitMq__UserName = $settings.RABBITMQ_USER
$env:RabbitMq__Password = $settings.RABBITMQ_PASSWORD
$env:RabbitMq__VirtualHost = "/"
$env:MediaWorker__FfmpegPath = "ffmpeg"
$env:MediaWorker__FfprobePath = "ffprobe"
```

Chạy API trong một terminal để nhận request và publish Outbox:

```powershell
dotnet run --project .\src\MediaApi\MediaApi.csproj
```

Trong terminal khác, nạp cùng cấu hình và chạy Worker độc lập:

```powershell
$env:MediaWorker__StorageRootPath = (Resolve-Path .\storage).Path
dotnet run --project .\src\MediaWorker\MediaWorker.csproj
```

`MediaWorker__StorageRootPath` phải trỏ đúng Storage mà API sử dụng. Có thể cấu hình timeout, lease, prefetch và giới hạn retry hạ tầng qua `MediaWorker__ProcessingTimeoutSeconds`, `MediaWorker__LeaseDurationSeconds`, `MediaWorker__PrefetchCount`, `MediaWorker__MaxInfrastructureRetries`. Chi tiết queue/ACK/retry xem [docs/RABBITMQ_FLOW.md](docs/RABBITMQ_FLOW.md), [hướng dẫn kiểm thử](docs/TESTING.md) và checklist.

## Chạy Web Client

Khởi động PostgreSQL/RabbitMQ, Media API và Media Worker theo các phần trên. Mở terminal tại thư mục gốc rồi chạy máy chủ tĩnh:

```powershell
py -m http.server 8080 --directory .\web\Media.Web
```

Mở `http://localhost:8080`. Giao diện mặc định gọi API tại `http://localhost:5137`; nếu API chạy ở địa chỉ khác, chọn **Cấu hình kết nối API** ở thanh bên. API cần cho phép origin Web Client trong `WebClient:AllowedOrigins` (mặc định `http://localhost:8080` và `http://127.0.0.1:8080`).

Giao diện tải danh sách, số liệu tổng quan, trạng thái Job và kết quả trực tiếp từ Media API/PostgreSQL; không có dữ liệu mẫu. Chọn video trong thư viện để tạo tác vụ Thumbnail/Metadata. Trang theo dõi tự làm mới mỗi 3 giây và dừng khi Job hoàn thành, thất bại hoặc bị hủy. Thumbnail được đọc qua endpoint kết quả có kiểm tra Video/Result, Metadata hiển thị khi Worker đã ghi kết quả vào Database.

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
- [Hướng dẫn kiểm thử và phục hồi lỗi](docs/TESTING.md)
