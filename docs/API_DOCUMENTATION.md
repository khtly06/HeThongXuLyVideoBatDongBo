# Tài liệu Media API

## Chạy API

Yêu cầu PostgreSQL và RabbitMQ chạy bằng `docker compose up -d postgres rabbitmq`, migration đã được áp dụng, và các biến môi trường `ConnectionStrings__PostgreSql`, `RabbitMq__HostName`, `RabbitMq__Port`, `RabbitMq__UserName`, `RabbitMq__Password` được cấu hình. Ví dụ PowerShell từ thư mục gốc:

```powershell
$settings = ConvertFrom-StringData ((Get-Content .\.env) -join "`n")
$env:ConnectionStrings__PostgreSql = "Host=localhost;Port=$($settings.POSTGRES_PORT);Database=$($settings.POSTGRES_DB);Username=$($settings.POSTGRES_USER);Password=$($settings.POSTGRES_PASSWORD)"
$env:RabbitMq__HostName = "localhost"
$env:RabbitMq__Port = [int]$settings.RABBITMQ_PORT
$env:RabbitMq__UserName = $settings.RABBITMQ_USER
$env:RabbitMq__Password = $settings.RABBITMQ_PASSWORD
$env:RabbitMq__VirtualHost = "/"
dotnet run --project .\src\MediaApi\MediaApi.csproj
```

Mặc định API dùng `https://localhost:7258` và `http://localhost:5137` theo launch profile. Trong môi trường Development, OpenAPI JSON ở `/openapi/v1.json`. Không có Swagger UI trong phạm vi hiện tại.

## Quy ước chung

- API dùng ASP.NET Core Minimal API, DTO riêng cho request/response, DI và `CancellationToken`.
- Lỗi validation trả `application/problem+json`, gồm `status`, `title`, `detail`, mã `code` và `traceId`. Lỗi ngoài dự kiến được ghi log và trả lỗi 500 không lộ chi tiết exception.
- Enum trong response JSON được viết dạng chuỗi PascalCase; các DTO job biểu diễn `TaskType` và `Status` dưới dạng chuỗi PascalCase.
- API không xử lý video trong request. Tạo job ghi trạng thái Pending và Outbox message trong một transaction; BackgroundService publish qua RabbitMQ. Media Worker độc lập consume message và xử lý nền.

## `POST /videos`

Nhận `multipart/form-data` với một file trong field `file`.

- Kích thước tối đa cấu hình tại `VideoStorage:MaxUploadSizeBytes`, mặc định **500.000.000 byte (500 MB)**.
- Chấp nhận MP4, MOV, AVI và MKV dựa trên chữ ký file (ISO-BMFF `ftyp`, RIFF/AVI, EBML), không tin phần mở rộng hay MIME do client gửi.
- Chữ ký chỉ là kiểm tra định dạng cơ bản, không thay thế FFprobe hoặc xác nhận toàn bộ file có thể giải mã.
- Tên gốc được chuẩn hóa thành basename, giới hạn 255 ký tự. File trên Storage được đặt tên từ UUID và extension đã nhận diện.
- MIME, extension, dung lượng, tên lưu và đường dẫn tương đối được lưu vào PostgreSQL. File được ghi theo stream; nếu ghi DB lỗi thì file mới được dọn.

Ví dụ:

```powershell
curl.exe -F "file=@C:\videos\sample.mp4" http://localhost:5137/videos
```

Thành công: **201 Created**, `Location: /videos/{id}` và body `VideoResponse`.

Các lỗi thường gặp: `400` (`multipart_required`, `file_required`, `multiple_files_not_allowed`, `empty_file`, `invalid_file_name`, `unsupported_video_format`) và `413` (`upload_too_large`).

## `POST /videos/{id}/jobs`

Request JSON:

```json
{ "taskType": "Thumbnail" }
```

`taskType` hỗ trợ `Thumbnail` hoặc `Metadata` (không phân biệt hoa thường). `Transcode` chưa được hỗ trợ và trả `400`. Video không tồn tại trả `404`.

API tạo job Pending cùng Outbox message `VideoProcessingRequested` trong cùng PostgreSQL transaction. Thành công trả **202 Accepted**, `Location: /jobs/{jobId}` và body `JobResponse`. Outbox Publisher chuyển message tới RabbitMQ sau khi transaction commit; message có thể chưa được gửi ngay nếu broker đang unavailable. Media Worker nhận message và cập nhật trạng thái/kết quả bất đồng bộ. Xem [docs/RABBITMQ_FLOW.md](RABBITMQ_FLOW.md) để biết topology, retry và delivery semantics.

## `GET /videos`

Trả danh sách phân trang, sắp xếp theo `CreatedAt` (ID dùng để phân định khi thời gian bằng nhau).

| Query | Mặc định | Quy tắc |
|---|---:|---|
| `page` | 1 | Số trang, phải >= 1 |
| `pageSize` | 20 | Từ 1 đến 100 |
| `status` | không lọc | Pending, Processing, Completed, Failed, Retry, Cancelled |
| `taskType` | không lọc | Thumbnail, Metadata, Transcode |
| `search` | không lọc | Tìm chuỗi con trong tên tệp gốc |
| `sortOrder` | desc | asc hoặc desc |

Khi truyền đồng thời `status` và `taskType`, một Job của Video phải thỏa cả hai điều kiện. Lỗi tham số trả `400`. Response là `PagedResponse<VideoListItemResponse>` gồm items, page, pageSize, totalCount, totalPages.

## `GET /videos/{id}`

Trả `VideoResponse`, bao gồm thông tin file, danh sách Jobs và kết quả của từng Job. Không tìm thấy Video trả `404` (`video_not_found`).

## `GET /jobs/{id}`

Trả `JobResponse` gồm VideoId, TaskType, Status, Progress, AttemptCount, MaxAttempts, thông báo lỗi, các mốc thời gian và Results. Không tìm thấy Job trả `404` (`job_not_found`).

## `GET /dashboard/summary`

Trả số liệu được đếm trực tiếp từ PostgreSQL: `totalVideos`, `totalJobs`, `pendingJobs`, `processingJobs`, `completedJobs` và `failedJobs`. Các Job ở trạng thái Retry/Cancelled vẫn nằm trong `totalJobs`, nhưng không cộng vào các nhóm trạng thái riêng phía trên.

## `GET /videos/{id}/results/{resultId}/file`

Trả ảnh JPEG của kết quả Thumbnail khi Result thuộc Video đó và tệp tồn tại trong Storage. Kết quả không tồn tại, không phải Thumbnail hoặc tệp chưa được lưu trả `404` (`result_file_not_found`). Endpoint không cung cấp đường dẫn file tùy ý.

## Web Client và CORS

Web Client tĩnh nằm trong `web/Media.Web`. API cho phép origin `http://localhost:8080` và `http://127.0.0.1:8080` theo cấu hình `WebClient:AllowedOrigins`; tùy môi trường có thể đặt danh sách origin chính xác bằng `WebClient__AllowedOrigins__0`, `WebClient__AllowedOrigins__1`, ... Không dùng wildcard origin.

## Kiểm thử

Các request tích hợp dùng PostgreSQL thật. Kiểm thử RabbitMQ cần broker đang chạy và cấu hình môi trường theo phần Chạy API:

```powershell
dotnet test .\AsyncVideoProcessing.slnx
```

Bộ test kiểm tra upload hợp lệ, chữ ký không hợp lệ, vượt giới hạn, tạo job/outbox, Video không tồn tại, task type sai/không hỗ trợ, lọc/phân trang Video, chi tiết Video/Results, trạng thái Job và publish message thực tới RabbitMQ.
