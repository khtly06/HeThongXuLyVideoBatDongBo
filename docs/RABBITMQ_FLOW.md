# Luồng RabbitMQ và Transactional Outbox

## Luồng gửi

1. `POST /videos/{id}/jobs` tạo Job Pending và một `OutboxMessage` trong cùng PostgreSQL transaction. Payload không chứa nội dung video; chỉ có `MessageId`, `JobId`, `VideoId`, `TaskType`, `CreatedAt` và `CorrelationId`.
2. `OutboxPublisherBackgroundService` tìm các bản ghi Pending theo thứ tự thời gian trong batch nhỏ, khóa bằng `FOR UPDATE SKIP LOCKED` để các API instance không cùng xử lý một bản ghi.
3. Publisher khai báo topology bền vững, gửi JSON với delivery mode Persistent, bật publisher confirms và chờ RabbitMQ ACK.
4. Chỉ sau confirm, Outbox được cập nhật `Published` và `PublishedAt` trong PostgreSQL. Lỗi publish làm tăng `RetryCount`, giữ status Pending và retry theo exponential backoff; dữ liệu payload sai được đánh dấu Failed và log.

## Topology

| Thành phần | Giá trị mặc định |
|---|---|
| Exchange | `video.processing` — direct, durable |
| Queue | `video.processing` — durable, không exclusive, không auto-delete |
| Routing key | `video.processing.requested` |
| Message | JSON, persistent, `MessageId` bằng ID Outbox, CorrelationId dùng để trace |

RabbitMQ được cung cấp trong `compose.yaml` cùng PostgreSQL. Management UI local: `http://localhost:15672`.

## Cấu hình

Không commit credentials. Copy `.env.example` thành `.env`, đặt mật khẩu local riêng và chạy:

```powershell
docker compose up -d postgres rabbitmq
$settings = ConvertFrom-StringData ((Get-Content .\.env) -join "`n")
$env:RabbitMq__HostName = "localhost"
$env:RabbitMq__Port = [int]$settings.RABBITMQ_PORT
$env:RabbitMq__UserName = $settings.RABBITMQ_USER
$env:RabbitMq__Password = $settings.RABBITMQ_PASSWORD
$env:RabbitMq__VirtualHost = "/"
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=$($settings.POSTGRES_PORT);Database=$($settings.POSTGRES_DB);Username=$($settings.POSTGRES_USER);Password=$($settings.POSTGRES_PASSWORD)"
dotnet run --project .\src\MediaApi\MediaApi.csproj
```

Các tên biến môi trường .NET dùng dấu `__` để phân cấp. Có thể tùy chỉnh `RabbitMq__Exchange`, `RabbitMq__Queue`, `RabbitMq__RoutingKey`, `RabbitMq__PollIntervalMilliseconds`, `RabbitMq__BatchSize`, `RabbitMq__RetryBaseDelaySeconds` và `RabbitMq__RetryMaxDelaySeconds`. Dùng `RabbitMq__OutboxPublisherEnabled=false` để tạm dừng publisher nhưng vẫn nhận API request và ghi Outbox.

## Retry và ngữ nghĩa delivery

Khi RabbitMQ dừng, API vẫn có thể nhận yêu cầu: Job/Outbox đã commit, bản ghi vẫn Pending, RetryCount tăng và publisher tiếp tục thử khi broker sẵn sàng. Row lock và `SKIP LOCKED` tránh việc nhiều publisher chủ động gửi cùng một Outbox cùng lúc.

Việc commit PostgreSQL và publish RabbitMQ không thể là một distributed transaction. Nếu broker đã nhận message nhưng process chết trước khi commit trạng thái Published, message có thể được gửi lại sau khi restart. Vì vậy delivery là **at-least-once**, không phải exactly-once. `MessageId` ổn định qua mọi lần retry. Worker claim Job bằng cập nhật atomic và ACK duplicate đã Completed/Failed, giúp lần giao trùng không tạo thêm kết quả; mọi consumer tương lai cũng cần giữ xử lý idempotent theo Job/MessageId.

## Kiểm thử thực tế

Integration test `RabbitMqOutboxPublisherIntegrationTests` chạy với PostgreSQL và RabbitMQ đang hoạt động, gọi API tạo Job, đọc message từ queue, xác nhận message persistent/metadata và Outbox Published sau confirm.

Đã kiểm tra recovery thực tế với API đang chạy: dừng container RabbitMQ, gọi API tạo Job (HTTP 202), xác nhận Outbox Pending/RetryCount tăng; sau khi khởi động RabbitMQ, cùng Outbox chuyển Published và queue ghi nhận message. RabbitMQ CLI xác nhận exchange/queue durable. Bộ integration test tổng hiện có kiểm thử Worker thực tế; build đạt 0 warning/0 error; package audit không phát hiện lỗ hổng.

## Worker consumer

Media Worker dùng cùng exchange/queue/routing key, manual ACK và prefetch mặc định 1. Job được claim atomic theo status/lease/attempt, kết quả và trạng thái được lưu trước ACK. Lỗi xử lý được ghi vào Job; còn lượt thử thì NACK/requeue sau exponential backoff, hết lượt thì Job Failed và message ACK. Job đang được lease hoặc đã hoàn tất sẽ không được xử lý song song lần nữa.

Tham khảo hướng dẫn chạy Worker trong README. Worker và API phải dùng chung đường dẫn vật lý Storage; Worker cần `ffmpeg` và `ffprobe`.
