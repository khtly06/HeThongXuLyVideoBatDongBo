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

Worker khai báo thêm topology bền vững:

| Thành phần | Giá trị mặc định | Vai trò |
|---|---|---|
| Retry exchange/queue/key | `video.processing.retry` | Nhận retry đã được publisher confirm; message có TTL riêng rồi dead-letter trở lại main exchange/key. Queue retry dùng quorum và `at-least-once` dead-lettering. |
| Dead-letter exchange/queue/key | `video.processing.dead-letter` | Giữ message sai định dạng, lỗi vĩnh viễn hoặc đã hết giới hạn retry để điều tra/phát lại có chủ đích. |
| Infrastructure retries | `MediaWorker:MaxInfrastructureRetries=5` | Giới hạn retry khi DB/broker hoặc handoff bị lỗi; counter được lưu trong header message. Job processing attempts vẫn được giới hạn bởi `Jobs.MaxAttempts`. |

Các tên topology có thể cấu hình bằng `RabbitMq__RetryExchange`, `RabbitMq__RetryQueue`, `RabbitMq__RetryRoutingKey`, `RabbitMq__DeadLetterExchange`, `RabbitMq__DeadLetterQueue`, `RabbitMq__DeadLetterRoutingKey`. Không đổi kiểu queue sau khi đã khai báo queue với tên đó trên broker; cần migration topology có kiểm soát nếu đổi loại queue.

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

Việc commit PostgreSQL và publish RabbitMQ không thể là một distributed transaction. Nếu broker đã nhận message nhưng process chết trước khi commit trạng thái Published, message có thể được gửi lại sau khi restart. Vì vậy delivery là **at-least-once**, không phải exactly-once. `MessageId` ổn định qua mọi lần retry. Worker claim Job bằng cập nhật atomic, ACK duplicate đã Completed mà không tạo thêm kết quả và đưa Job Failed vào DLQ; mọi consumer tương lai cũng cần giữ xử lý idempotent theo Job/MessageId.

## Worker retry, dead-letter và phục hồi

Worker dùng manual ACK. Sau khi xử lý xong và commit Database, message được ACK. Khi cần retry, Worker publish bản persistent sang Retry Queue và chỉ ACK delivery hiện tại sau Publisher Confirm; TTL của message tạo khoảng chờ, sau đó RabbitMQ dead-letter message về Main Queue. Retry Queue cấu hình quorum `at-least-once` dead-lettering để không bỏ message khi chuyển queue. Nếu publish không được xác nhận, delivery cũ không được ACK và sẽ được giữ/requeue khi channel đóng.

Lỗi xử lý video được tính theo `AttemptCount/MaxAttempts`. File nguồn chưa có và lỗi công cụ có thể retry trong giới hạn; dữ liệu media không hợp lệ/loại tác vụ không hỗ trợ là lỗi vĩnh viễn. Khi hết attempt, Worker lưu `Failed` cùng `ErrorMessage`, rồi chuyển message vào DLQ sau confirm. Message sai cấu trúc hoặc không khớp Job cũng vào DLQ. Message trùng cho Job Completed được ACK mà không tạo lại JobResult.

Lỗi hạ tầng (ví dụ PostgreSQL unavailable) dùng counter riêng trong header và retry queue; hết `MaxInfrastructureRetries` sẽ vào DLQ. Khi Database không truy cập được, Worker không thể ghi `ErrorMessage` vào Database; nguyên nhân cuối được lưu ở header `x-dead-letter-reason` để vận hành xử lý. Không có thể bảo đảm ghi DB trong lúc chính DB ngừng hoạt động.

Job claim bằng một `UPDATE` atomic có fencing theo `AttemptCount`. Lease được gia hạn định kỳ và bởi progress FFmpeg. Message trùng gặp lease còn hạn được trì hoãn tới hạn lease thay vì bị bỏ; lease hết hạn được claim lại nếu còn lượt, hoặc chuyển `Failed`/DLQ nếu hết lượt. Khi Worker dừng trong khi đang xử lý, delivery chưa ACK sẽ được RabbitMQ redeliver; kết quả DB transaction và fencing ngăn attempt cũ ghi đè kết quả mới.

Log Worker dùng structured scope chứa `JobId`, `MessageId`, `CorrelationId`; ghi nhận nhận job, chạy FFmpeg, retry, lỗi, xác nhận handoff và ACK/NACK. Không ghi credentials.

## Kiểm thử thực tế

`RabbitMqOutboxPublisherIntegrationTests` kiểm thử API/Outbox trên PostgreSQL và RabbitMQ thật. `MediaWorkerEndToEndTests` kiểm thử xử lý bằng FFmpeg/FFprobe thật, retry rồi phục hồi, message trùng, file/media lỗi, lease hết hạn, Database unavailable với retry hữu hạn, DLQ, Worker shutdown khi còn delivery chưa ACK và đóng cưỡng bức kết nối Worker qua RabbitMQ Management API rồi xác nhận Worker kết nối lại.

Hướng dẫn lệnh, biến môi trường và phạm vi đã xác minh nằm trong [docs/TESTING.md](TESTING.md). Worker và API phải dùng chung đường dẫn vật lý Storage; Worker cần `ffmpeg` và `ffprobe`.
