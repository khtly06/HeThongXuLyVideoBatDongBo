# Checklist khảo sát và yêu cầu

Checklist phản ánh trạng thái đã kiểm tra đến tuần 3. “Chưa thực hiện” không có nghĩa chức năng đã được kiểm thử.

## Tuần 3 — Media API

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Upload multipart và giới hạn kích thước | Đã kiểm thử | 500.000.000 byte mặc định; test file hợp lệ và file quá giới hạn. |
| Kiểm tra định dạng upload | Đã kiểm thử | Dựa trên chữ ký MP4/MOV/AVI/MKV; test từ chối chữ ký không hợp lệ. Chưa dùng FFprobe để kiểm tra giải mã toàn bộ. |
| Tên lưu trữ an toàn và Storage | Đã kiểm thử | UUID + extension nhận diện; test tên traversal và file tồn tại trong Storage. |
| Ghi Video vào PostgreSQL | Đã kiểm thử | Test truy vấn lại metadata Video sau HTTP upload. |
| Tạo Job và Outbox | Đã kiểm thử | Thumbnail/Metadata; lưu trong cùng transaction, trả 202; test xác nhận Outbox trong PostgreSQL. |
| Lọc/phân trang/sắp xếp Video | Đã kiểm thử | Test status, TaskType, page/pageSize và sortOrder. |
| Chi tiết Video và trạng thái Job | Đã kiểm thử | Test quan hệ Jobs/Results và endpoint `/jobs/{id}`. |
| ProblemDetails, logging, cancellation, OpenAPI | Đã triển khai | OpenAPI JSON ở Development; lỗi đầu vào trả ProblemDetails. |
| Kiểm thử API | Đã kiểm thử thực tế | `dotnet test .\AsyncVideoProcessing.slnx`: 15 passed, 0 failed trên PostgreSQL 16. |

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
| Upload và truy vấn video qua API | Đã kiểm thử |
| Tạo Job và truy vấn trạng thái | Đã kiểm thử; Worker chưa xử lý nên Job vẫn Pending |
| Worker xử lý thumbnail/metadata/transcode | Chưa thực hiện |
| RabbitMQ | Chưa tích hợp |
| Web Client | Chưa thực hiện |
| Docker Compose | Đã có một service PostgreSQL; API/Worker chưa container hóa |
| Kiểm thử database tích hợp | Đã có 1 test, chạy thành công trên PostgreSQL thật |
| API integration test | Đã có, 15 test pass |
| Worker test | Chưa thực hiện |
| Tài liệu API, kiến trúc, checklist và database | Đã cập nhật |

## Việc cần làm tiếp

1. Tích hợp RabbitMQ publisher/Worker để xử lý các Outbox message đang chờ.
2. Dùng FFprobe để xác thực và trích xuất metadata media thực tế.
3. Bổ sung kiểm thử cho Worker, retry, upload lỗi và môi trường triển khai.
