# Hệ thống xử lý video bất đồng bộ

Đồ án Đề tài 14 thuộc môn Phát triển ứng dụng phân tán. Tuần 1 tập trung khảo sát và chuẩn hóa nền tảng dự án; các chức năng xử lý video sẽ được triển khai ở các tuần tiếp theo.

## Công nghệ và cấu trúc

- .NET 10, ASP.NET Core Minimal API, .NET Worker Service.
- Entity Framework Core và PostgreSQL.
- RabbitMQ, Docker Compose, FFmpeg/FFprobe và Web Client là các thành phần mục tiêu, chưa được tích hợp ở tuần 1.

```text
src/
  AsyncVideoProcessing.Shared/  Entity, DbContext, cấu hình EF Core
  MediaApi/                     ASP.NET Core API và migration
  MediaWorker/                  Worker Service (khung ban đầu)
web/Media.Web/                  Dành cho Web Client
tests/
  Media.Api.Tests/              Dành cho kiểm thử API
  Media.Worker.Tests/           Dành cho kiểm thử Worker
docs/                           Tài liệu yêu cầu và kiến trúc
storage/                        Dữ liệu cục bộ (không đưa nội dung vào Git)
```

## Trạng thái tuần 1

- Đã khảo sát cấu trúc, solution, project, cấu hình, entity, DbContext, migration và Git.
- Đã chuẩn hóa README, `.gitignore`, cấu hình connection string và loại bỏ endpoint thời tiết mẫu.
- Đã tạo checklist yêu cầu và tài liệu kiến trúc ban đầu trong `docs/`.
- Đã khắc phục cảnh báo bảo mật của `Microsoft.OpenApi` bằng cách nâng phiên bản lên 2.7.5.
- Entity và migration hiện có là nền tảng ban đầu; chưa xác nhận migration trên một PostgreSQL đang chạy.
- `/health` chỉ xác nhận API đang phản hồi, không kiểm tra kết nối database.
- Worker hiện chỉ là khung dịch vụ nền, chưa nhận hay xử lý công việc video.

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

## Cấu hình database khi cần chạy ứng dụng

Không lưu thông tin đăng nhập database trong file cấu hình được commit. Đặt biến môi trường cho tiến trình cần kết nối, ví dụ:

```powershell
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=5432;Database=async_video;Username=postgres;Password=<mat-khau-cuc-bo>"
```

Chưa có Docker Compose hoặc cấu hình database cục bộ trong phạm vi tuần 1. Migration `InitialCreate` nằm trong `src/MediaApi/Migrations/`; chỉ áp dụng sau khi đã cung cấp PostgreSQL và connection string hợp lệ.

## Tài liệu

- [Checklist yêu cầu](docs/REQUIREMENTS_CHECKLIST.md)
- [Kiến trúc ban đầu](docs/ARCHITECTURE.md)
