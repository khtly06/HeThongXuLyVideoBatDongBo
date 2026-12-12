# Checklist khảo sát và yêu cầu

Checklist phản ánh trạng thái đã kiểm tra tại tuần 1. “Chưa thực hiện” không có nghĩa chức năng đã được kiểm thử.

## Nền tảng dự án

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Kiểm tra .NET SDK | Đã kiểm tra | SDK 10.0.102 và 9.0.304 được cài đặt. |
| Kiểm tra Docker CLI/Compose | Đã kiểm tra | Docker 26.1.4, Compose v2.27.1. |
| Kiểm tra Docker daemon | Đã kiểm tra | `docker info` phản hồi phiên bản server 26.1.4; hiện không có container đang chạy. |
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
| Áp dụng migration lên PostgreSQL | Chưa thực hiện | Docker daemon hoạt động nhưng chưa có container/database PostgreSQL; chưa xác nhận schema và dữ liệu trên PostgreSQL thật. |
| RabbitMQ/Transactional Outbox publisher | Chưa thực hiện | Có bảng outbox, nhưng chưa có publisher hay gửi message. |

## Chức năng theo đề tài

| Hạng mục | Trạng thái |
|---|---|
| Upload và quản lý video | Chưa thực hiện |
| Tạo và theo dõi job | Chưa thực hiện |
| Worker xử lý thumbnail/metadata/transcode | Chưa thực hiện |
| RabbitMQ | Chưa tích hợp |
| Web Client | Chưa thực hiện |
| Dockerfile/Docker Compose cho hệ thống | Chưa thực hiện |
| Unit/integration test | Chưa có test project hoặc test case |
| Tài liệu kiến trúc và checklist | Đã tạo bản ban đầu |

## Việc cần làm tiếp

1. Cung cấp PostgreSQL và kiểm tra áp dụng migration.
2. Hoàn thiện cấu hình chạy môi trường cục bộ/container mà không commit thông tin bí mật.
3. Triển khai các giai đoạn chức năng tiếp theo theo kiến trúc trong `ARCHITECTURE.md`.
