# Checklist khảo sát và yêu cầu

Checklist phản ánh trạng thái đã kiểm tra tại tuần 1 và cập nhật tiến độ database tuần 2. “Chưa thực hiện” không có nghĩa chức năng đã được kiểm thử.

## Nền tảng dự án

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Kiểm tra .NET SDK | Đã kiểm tra | SDK 10.0.102 và 9.0.304 được cài đặt. |
| Kiểm tra Docker CLI/Compose | Đã kiểm tra | Docker 26.1.4, Compose v2.27.1. |
| Kiểm tra Docker daemon | Đã kiểm tra | `docker info` phản hồi phiên bản server 26.1.4; PostgreSQL Compose đang healthy. |
| Kiểm tra Git | Đã kiểm tra | Git 2.55.0.windows.5. |
| Solution và các project | Đã kiểm tra | Solution có Shared, MediaApi và MediaWorker. |
| Git remote/lịch sử | Đã kiểm tra | Remote `origin` trỏ tới repository được yêu cầu; giữ nguyên lịch sử commit. |
| Build solution | Đã kiểm tra | `dotnet build .\AsyncVideoProcessing.slnx` thành công sau thay đổi cuối, 0 cảnh báo/0 lỗi. |
| Kiểm tra package bảo mật | Đã rà soát và xử lý | `Microsoft.OpenApi` 2.0.0 bị GHSA-v5pm-xwqc-g5wc; đã nâng lên 2.7.5. Lệnh kiểm tra không còn package bị cảnh báo. |
| Kiểm tra endpoint API | Đã kiểm tra | Chạy API cục bộ; `GET /health` trả HTTP 200 và `{"status":"ok"}`. |

## Database và cấu hình

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Entity Video, ProcessingJob, JobResult, OutboxMessage | Đã có | Entity và cấu hình Fluent API nằm trong Shared. |
| Quan hệ, index và constraint | Đã có | Video–Job–Result; kiểm tra giới hạn tiến độ và số lần thử. |
| MediaDbContext | Đã có | Đăng ký trong API và Worker. |
| Migration InitialCreate | Đã có | Tạo các bảng videos, jobs, job_results, outbox_messages. |
| Connection string trong Worker | Đã sửa | Trước đây bị lồng nhầm trong Logging; hiện ở đúng cấu trúc gốc và không chứa mật khẩu mặc định. |
| Áp dụng migration lên PostgreSQL | Đã kiểm tra thực tế | PostgreSQL 16 từ `compose.yaml`; `InitialCreate` và `AddDatabaseConstraints` đã áp dụng thành công. |
| Tạo và truy vấn Video/Job qua EF Core | Đã kiểm tra thực tế | Integration test thêm Video và Job, tải lại Job theo Video, xác minh khóa ngoại và dữ liệu. Dữ liệu kiểm thử được dọn sau test. |
| Ràng buộc dữ liệu PostgreSQL | Đã kiểm tra thực tế | Có check constraints cho file size/duration/dimensions, progress/attempts/enums và trạng thái outbox; test xác nhận đủ constraint và từ chối file size âm. |
| PostgreSQL migration history | Đã kiểm tra thực tế | Bảng `__EFMigrationsHistory` có hai migration đã áp dụng. |
| RabbitMQ/Transactional Outbox publisher | Chưa thực hiện | Có bảng outbox, nhưng chưa có publisher hay gửi message. |

## Chức năng theo đề tài

| Hạng mục | Trạng thái |
|---|---|
| Upload và quản lý video | Chưa thực hiện |
| Tạo và theo dõi job | Chưa thực hiện |
| Worker xử lý thumbnail/metadata/transcode | Chưa thực hiện |
| RabbitMQ | Chưa tích hợp |
| Web Client | Chưa thực hiện |
| Docker Compose | Đã có một service PostgreSQL; API/Worker chưa container hóa |
| Kiểm thử database tích hợp | Đã có 1 test, chạy thành công trên PostgreSQL thật |
| Các unit/API/Worker test khác | Chưa thực hiện |
| Tài liệu kiến trúc, checklist và database | Đã có bản ban đầu/cập nhật |

## Việc cần làm tiếp

1. Tiếp tục xây dựng Media API và Worker dựa trên schema đã kiểm tra.
2. Tích hợp RabbitMQ và luồng Transactional Outbox.
3. Bổ sung kiểm thử cho API, Worker và xử lý lỗi.
