# HeThongXuLyVideoBatDongBo

Đồ án môn Phát triển ứng dụng phân tán: Hệ thống xử lý video bất đồng bộ.

## Công nghệ

- .NET 10 / ASP.NET Core
- Entity Framework Core 10
- PostgreSQL
- RabbitMQ
- Docker Compose
- HTML/CSS/JavaScript
- FFmpeg/FFprobe

## Cấu trúc thư mục

- `src/AsyncVideoProcessing.Shared`: entity và DbContext dùng chung.
- `src/MediaApi`: HTTP API.
- `src/MediaWorker`: worker xử lý nền.
- `web`: Web client.
- `storage`: dữ liệu video và kết quả.
- `tests`: kiểm thử.
- `docs`: tài liệu đồ án.

## Trạng thái triển khai

- Giai đoạn 1 - Khảo sát và khởi tạo: Hoàn thành.
- Giai đoạn 2 - Database: Đã tạo entity, DbContext và migration InitialCreate. Chưa thể áp dụng migration đến PostgreSQL vì Docker daemon hiện không khởi động được trong môi trường.

## Lệnh kiểm tra môi trường

```powershell
dotnet --info
docker --version
docker compose version
git --version
```

## Chạy database PostgreSQL

Docker Desktop phải đang chạy. Khi Docker Compose hoàn chỉnh ở Giai đoạn 8, database có thể khởi chạy bằng:

```powershell
docker compose up -d postgres
```

Trong giai đoạn hiện tại, chuỗi kết nối mặc định là:

```text
Host=localhost;Port=5432;Database=async_video;Username=postgres;Password=postgres
```
