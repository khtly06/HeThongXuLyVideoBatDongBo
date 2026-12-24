# Thiết kế kiến trúc ban đầu

## Mục tiêu

Xây dựng hệ thống nhận video, tạo yêu cầu xử lý bất đồng bộ, thực thi bằng Worker và cho phép người dùng theo dõi kết quả. Tài liệu này mô tả kiến trúc mục tiêu; các thành phần chưa triển khai được ghi rõ bên dưới.

## Sơ đồ thành phần mục tiêu

```mermaid
flowchart LR
    Client[Web Client] -->|HTTP| API[Media API]
    API -->|đọc/ghi| DB[(PostgreSQL)]
    API -->|ghi job và outbox trong cùng giao dịch| DB
    Outbox[Outbox Publisher] -->|đọc message chưa gửi| DB
    Outbox -->|publish| MQ[RabbitMQ]
    MQ -->|consume| Worker[Media Worker]
    Worker -->|cập nhật trạng thái/kết quả| DB
    Worker -->|đọc/ghi video, thumbnail, output| Storage[(File Storage)]
    API -->|trả trạng thái/kết quả| Client
```

Không xử lý video kéo dài trong HTTP request. API tiếp nhận yêu cầu và tạo job; Worker xử lý nền độc lập.

## Trách nhiệm các thành phần

| Thành phần | Trách nhiệm mục tiêu | Trạng thái hiện tại (đã kiểm tra đến tuần 4) |
|---|---|---|
| Media API | HTTP API cho upload, tạo job, tra cứu trạng thái/kết quả | Đã có các endpoint Video/Job, ghi PostgreSQL và outbox |
| Media Worker | Nhận job và gọi FFmpeg/FFprobe để xử lý nền | Đã consume RabbitMQ; Thumbnail/Metadata được kiểm thử với video mẫu FFmpeg thật |
| Shared | Chia sẻ entity và cấu hình database | Đã có entity, `MediaDbContext` và cấu hình EF Core |
| PostgreSQL | Lưu video metadata, job, kết quả và outbox | Đã chạy PostgreSQL 16 cục bộ và áp dụng hai migration |
| RabbitMQ | Chuyển thông điệp job giữa API/outbox và Worker | Durable exchange/queue; API publish persistent; Worker consume manual ACK/prefetch |
| Outbox Publisher | Gửi message có thể thử lại sau khi DB commit | BackgroundService dùng row lock, publisher confirms và retry |
| File Storage | Lưu video gốc và sản phẩm xử lý | Có thư mục giữ chỗ `storage/`; chưa có logic lưu file |
| Web Client | Upload và hiển thị trạng thái/kết quả | Thư mục giữ chỗ, chưa có giao diện |

## Mô hình dữ liệu hiện có

- `videos`: thông tin file gốc, đường dẫn, MIME type, dung lượng và metadata media tùy chọn.
- `jobs`: loại tác vụ, trạng thái, tiến độ, lần thử, mốc thời gian và lease tùy chọn; mỗi job thuộc một video.
- `job_results`: kết quả JSON và/hoặc đường dẫn file; mỗi kết quả thuộc một job.
- `outbox_messages`: event/payload, trạng thái gửi và số lần thử.

Entity, Fluent API và migration nằm trong `src/AsyncVideoProcessing.Shared/` và `src/MediaApi/Migrations/`. API ghi outbox cùng transaction với job. Outbox Publisher khóa từng batch bằng `FOR UPDATE SKIP LOCKED`, chỉ cập nhật Published sau Publisher Confirm. Delivery là at-least-once; consumer cần deduplicate theo MessageId vì không thể gộp transaction PostgreSQL và RabbitMQ.

## Luồng xử lý mục tiêu

1. Client tải video lên Media API.
2. API xác thực dữ liệu, lưu file gốc và metadata.
3. API ghi job cùng outbox message trong một giao dịch PostgreSQL.
4. Outbox Publisher gửi message đến RabbitMQ và cập nhật trạng thái sau xác nhận publish.
5. Worker kiểm tra message, claim Job bằng cập nhật atomic với attempt/lease, xác minh file nguồn và thực thi FFmpeg/FFprobe với timeout.
6. Worker commit kết quả/trạng thái vào PostgreSQL, lưu thumbnail vào File Storage, sau đó ACK; lỗi được Retry hoặc Failed theo MaxAttempts.
7. Client truy vấn API để theo dõi job và xem kết quả.

Các bước trên là thiết kế; chỉ schema database và khung project hiện có trong code tuần 1.

## Cấu hình và vận hành

- Connection string được lấy từ cấu hình .NET `ConnectionStrings:PostgreSql`; cung cấp qua biến môi trường `ConnectionStrings__PostgreSql` hoặc secret store.
- RabbitMQ credentials và endpoint được lấy từ `RabbitMq__HostName`, `RabbitMq__Port`, `RabbitMq__UserName`, `RabbitMq__Password` và `RabbitMq__VirtualHost`.
- Không commit mật khẩu thật vào `appsettings.json`.
- Endpoint `/health` hiện chỉ xác nhận tiến trình API đang phản hồi, không phải kiểm tra readiness của PostgreSQL hay RabbitMQ.
- Compose chạy PostgreSQL và RabbitMQ; Dockerfile cho API/Worker và triển khai consumer chưa được thực hiện.
