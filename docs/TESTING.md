# Hướng dẫn kiểm thử

## Chuẩn bị

Tại thư mục gốc, tạo `.env` từ `.env.example` nếu chưa có và đặt mật khẩu local riêng. Khởi động PostgreSQL và RabbitMQ:

```powershell
docker compose up -d postgres rabbitmq
docker compose ps
$settings = ConvertFrom-StringData ((Get-Content .\.env) -join "`n")
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=$($settings.POSTGRES_PORT);Database=$($settings.POSTGRES_DB);Username=$($settings.POSTGRES_USER);Password=$($settings.POSTGRES_PASSWORD)"
$env:RabbitMq__HostName = "localhost"
$env:RabbitMq__Port = [int]$settings.RABBITMQ_PORT
$env:RabbitMq__ManagementPort = [int]$settings.RABBITMQ_MANAGEMENT_PORT
$env:RabbitMq__UserName = $settings.RABBITMQ_USER
$env:RabbitMq__Password = $settings.RABBITMQ_PASSWORD
$env:RabbitMq__VirtualHost = "/"
$env:MediaWorker__FfmpegPath = "ffmpeg"
$env:MediaWorker__FfprobePath = "ffprobe"
```

Nếu cổng RabbitMQ mặc định đang được tiến trình khác sử dụng, chọn cổng host chưa dùng trước khi tạo container:

```powershell
$env:RABBITMQ_PORT = "5673"
$env:RABBITMQ_MANAGEMENT_PORT = "15673"
docker compose up -d postgres rabbitmq
$env:RabbitMq__Port = 5673
$env:RabbitMq__ManagementPort = 15673
```

Không dừng tiến trình RabbitMQ khác để giải phóng cổng nếu tiến trình đó có thể phục vụ ứng dụng khác. Kiểm thử forced-disconnect cần RabbitMQ Management API bật và tài khoản có quyền quản trị; các test khác chỉ cần AMQP.

## Chạy kiểm thử

```powershell
dotnet build .\AsyncVideoProcessing.slnx -m:1 --no-restore
dotnet test .\AsyncVideoProcessing.slnx -m:1 --no-build --no-restore
```

Integration tests kết nối PostgreSQL/RabbitMQ thật; Worker tests cần FFmpeg/FFprobe trong `PATH` hoặc đặt hai biến `MediaWorker__FfmpegPath`, `MediaWorker__FfprobePath` thành đường dẫn executable. Mỗi Worker test khai báo exchange/queue riêng và dọn Job, Video, file test, queue sau khi chạy.

## Tình huống phục hồi có kiểm thử

| Tình huống | Kết quả được xác nhận |
|---|---|
| Worker shutdown khi đang giữ delivery chưa ACK | Lưu Job về Retry; message được broker redeliver và Worker thay thế hoàn tất Job, chỉ một JobResult tồn tại. |
| RabbitMQ đóng cưỡng bức kết nối Worker | Worker kết nối lại; Job mới được xử lý và chỉ một JobResult được ghi. |
| PostgreSQL không khả dụng cho Worker | Số lần retry hạ tầng bị giới hạn; message được handoff vào DLQ sau publisher confirm. Không thể ghi ErrorMessage vào PostgreSQL trong lúc chính PostgreSQL unavailable; nguyên nhân được giữ trong header DLQ. |
| Lease hết hạn còn attempt | Job được claim lại, xử lý hoàn tất với fencing theo AttemptCount. |
| Lease hết hạn đã hết attempt | Job chuyển Failed, ErrorMessage được lưu và message vào DLQ. |
| Job xử lý lâu hơn heartbeat interval | LeaseExpiresAt được gia hạn trong khi processor còn chạy; sau đó Job hoàn tất bình thường. |
| File nguồn mất tạm thời | Job retry có giới hạn; khi file xuất hiện trước attempt kế tiếp, Worker hoàn tất. |
| Media/FFmpeg không hợp lệ hoặc message sai | Job lỗi vĩnh viễn được ghi Failed khi có Job; message sai được chuyển DLQ. |
| Delivery trùng | Completed Job được ACK, không tạo JobResult trùng. |

Các test Worker chạy FFprobe/FFmpeg thực tế trên video mẫu; test DB outage dùng connection string hỏng riêng cho Worker, không dừng PostgreSQL dùng chung. Chúng không kiểm thử power-loss của máy, broker cluster partition hoặc khôi phục thủ công từ DLQ trên production.

Lượt xác minh Tuần 6: build thành công với 0 warning/0 error; 30 integration tests pass, 0 fail trên PostgreSQL, RabbitMQ và FFmpeg/FFprobe thật.
