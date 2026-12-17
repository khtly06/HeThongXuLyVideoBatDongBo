# Checklist khảo sát và yêu cầu

Checklist phản ánh trạng thái đã kiểm tra đến tuần 4. “Chưa thực hiện” không có nghĩa chức năng đã được kiểm thử.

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
| Kiểm tra Docker daemon | Đã kiểm tra | `docker info` phản hồi phiên bản server 26.1.4; PostgreSQL và RabbitMQ Compose healthy. |
| Kiểm tra Git | Đã kiểm tra | Git 2.55.0.windows.5. |
| Solution và các project | Đã kiểm tra | Solution có Shared, MediaApi và MediaWorker. |
| Git remote/lịch sử | Đã kiểm tra | Remote `origin` trỏ tới repository được yêu cầu; giữ nguyên lịch sử commit. |
| Build solution | Đã kiểm tra | `dotnet build .\AsyncVideoProcessing.slnx -m:1 --no-restore` thành công, 0 cảnh báo/0 lỗi. |
| Kiểm tra package bảo mật | Đã rà soát | Audit sau tích hợp không phát hiện package dễ tổn thương; `Microsoft.OpenApi` được giữ ở bản 2.7.5 đã khắc phục GHSA-v5pm-xwqc-g5wc. |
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
| RabbitMQ/Transactional Outbox publisher | Đã kiểm thử thực tế | Durable exchange/queue, persistent message, publisher confirms, khóa batch PostgreSQL và retry; phục hồi broker thật xác nhận bên dưới. |

## Tuần 4 — RabbitMQ và Transactional Outbox

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| RabbitMQ Compose | Đã kiểm tra thực tế | RabbitMQ khởi động healthy; dùng volume bền vững và credentials từ `.env` local. |
| Durable topology | Đã kiểm tra thực tế | RabbitMQ CLI xác nhận exchange direct durable `video.processing`, queue durable `video.processing`; routing key `video.processing.requested`. |
| Job + Outbox atomic | Đã kiểm thử thực tế | HTTP `POST /videos/{id}/jobs` trả 202; message DTO có đủ MessageId, JobId, VideoId, TaskType, CreatedAt, CorrelationId. |
| Publisher confirm và persistent delivery | Đã kiểm thử thực tế | Integration test đọc message thật từ queue, kiểm tra persistent delivery, metadata và Outbox Published sau confirm. |
| Retry khi broker unavailable | Đã kiểm tra thực tế | Khi RabbitMQ dừng, Outbox vẫn Pending và RetryCount tăng (đã quan sát 2 lần thử). |
| Phục hồi sau khi broker chạy lại | Đã kiểm tra thực tế | Cùng Outbox chuyển Published sau restart (RetryCount tiếp tục tăng trong outage); RabbitMQ queue ghi nhận message ready. Dữ liệu kiểm thử đã dọn. |
| Integration test tổng | Đã kiểm thử thực tế | `dotnet test .\AsyncVideoProcessing.slnx`: 16 passed, 0 failed trên PostgreSQL và RabbitMQ thật. |
| Ngữ nghĩa delivery | Đã tài liệu hóa | At-least-once; MessageId ổn định để Worker consumer idempotent/deduplicate. Không tuyên bố exactly-once. |

## Chức năng theo đề tài

| Hạng mục | Trạng thái |
|---|---|
| Upload và truy vấn video qua API | Đã kiểm thử |
| Tạo Job và truy vấn trạng thái | Đã kiểm thử; Worker chưa xử lý nên Job vẫn Pending |
| Worker xử lý thumbnail/metadata/transcode | Chưa thực hiện |
| RabbitMQ | API Publisher/retry đã kiểm thử; Worker consumer chưa thực hiện |
| Web Client | Chưa thực hiện |
| Docker Compose | Có PostgreSQL và RabbitMQ; API/Worker chưa container hóa |
| Kiểm thử database/API/RabbitMQ | Đã có 16 test pass trên PostgreSQL và RabbitMQ thật |
| Worker test | Chưa thực hiện |
| Tài liệu API, kiến trúc, checklist và database | Đã cập nhật |

## Việc cần làm tiếp

1. Triển khai Worker consumer idempotent, ACK/retry và xử lý video thật.
2. Dùng FFprobe để xác thực và trích xuất metadata media thực tế.
3. Bổ sung kiểm thử Worker, upload lỗi và môi trường triển khai.
