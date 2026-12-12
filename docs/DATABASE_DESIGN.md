# Thiết kế cơ sở dữ liệu PostgreSQL

## Công nghệ và cấu hình

- PostgreSQL 16 chạy cục bộ bằng Docker Compose (`compose.yaml`).
- EF Core 10 Code First với Npgsql provider.
- UUID được ánh xạ từ `Guid`; thời gian dùng `DateTimeOffset` và PostgreSQL `timestamp with time zone`.
- `ResultData` và `Payload` dùng PostgreSQL `jsonb`.
- Không lưu thông tin xác thực thật trong source. Sao chép `.env.example` thành `.env`, thay mật khẩu trước khi khởi chạy; `.env` đã được Git ignore.

## Lược đồ

```mermaid
erDiagram
    VIDEOS ||--o{ JOBS : contains
    JOBS ||--o{ JOB_RESULTS : produces

    VIDEOS {
        uuid id PK
        varchar original_file_name
        varchar stored_file_name
        varchar original_file_path
        varchar content_type
        varchar file_extension
        bigint file_size
        double duration
        int width
        int height
        timestamptz created_at
    }
    JOBS {
        uuid id PK
        uuid video_id FK
        varchar task_type
        varchar status
        int progress
        int attempt_count
        int max_attempts
        text error_message
        timestamptz created_at
        timestamptz started_at
        timestamptz completed_at
        timestamptz updated_at
        timestamptz lease_expires_at
    }
    JOB_RESULTS {
        uuid id PK
        uuid job_id FK
        varchar result_type
        varchar output_file_path
        jsonb result_data
        timestamptz created_at
    }
    OUTBOX_MESSAGES {
        uuid id PK
        varchar event_type
        jsonb payload
        timestamptz created_at
        timestamptz published_at
        varchar status
        int retry_count
    }
```

`jobs.video_id` tham chiếu `videos.id`; `job_results.job_id` tham chiếu `jobs.id`. Hai khóa ngoại hiện dùng cascade delete. Outbox độc lập, chưa có publisher trong phạm vi tuần này.

## Index và ràng buộc

- Index: `videos.created_at`; `jobs.video_id`, `jobs.status`, `jobs.task_type`; `job_results.job_id`; `(outbox_messages.status, created_at)`.
- Job progress nằm trong [0, 100]; số lần thử không âm và `max_attempts` lớn hơn 0.
- Task type, job status và outbox status bị giới hạn bởi các giá trị enum hiện tại.
- Video file size/thời lượng không âm; chiều rộng/chiều cao nếu có phải dương.
- Outbox retry count không âm; bản ghi Published phải có `published_at`.
- EF Core quản lý các ràng buộc qua entity configurations và migrations.

## Migrations

- `20261120072129_InitialCreate`: tạo bốn bảng, khóa, quan hệ và index ban đầu.
- `AddDatabaseConstraints`: bổ sung ràng buộc dữ liệu; không sửa hoặc thay thế migration cũ.
- Migration được lưu trong `src/MediaApi/Migrations/`. API chỉ định assembly `MediaApi`; kiểm thử tích hợp cũng dùng migration assembly này.

## Chạy PostgreSQL và áp dụng migration

Từ PowerShell tại thư mục gốc:

```powershell
if (-not (Test-Path .\.env)) { Copy-Item .\.env.example .\.env }
# Sửa POSTGRES_PASSWORD trong .env trước khi chạy.
docker compose up -d postgres
docker compose ps

$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=5432;Database=async_video;Username=video_app;Password=<mat-khau-trong-env>"
# Cài dotnet-ef một lần nếu máy chưa có:
dotnet tool install --global dotnet-ef --version 10.0.4
dotnet ef database update --project .\src\MediaApi\MediaApi.csproj --startup-project .\src\MediaApi\MediaApi.csproj
dotnet test .\tests\MediaDatabase.IntegrationTests\MediaDatabase.IntegrationTests.csproj
```

Integration test áp dụng migration nếu cần, ghi Video và Job qua EF Core, đọc lại quan hệ, xác nhận các bảng kết quả/outbox truy vấn được, rồi xóa các dòng kiểm thử. Test yêu cầu `ConnectionStrings__PostgreSql` trỏ đến database kiểm thử; không chạy trên database production.

## Kết quả kiểm tra tuần 2

- PostgreSQL 16 Alpine khởi động khỏe mạnh qua Docker Compose.
- EF Core áp dụng `20261120072129_InitialCreate` và `20261212014130_AddDatabaseConstraints`.
- PostgreSQL xác nhận các bảng `videos`, `jobs`, `job_results`, `outbox_messages` và `__EFMigrationsHistory`.
- Integration test thành công: lưu Video và Job qua EF Core, đọc lại quan hệ Video–Job, xác nhận migrations/constraints và kiểm tra database từ chối file có dung lượng âm.
- Không còn thay đổi model chưa có migration; EF Core nhận diện cả hai migration là đã áp dụng.
- Test dọn các dòng Video/Job tạo ra; migration và database local vẫn được giữ lại.
