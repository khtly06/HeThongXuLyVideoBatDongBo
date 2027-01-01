# Checklist khảo sát và yêu cầu

Checklist phản ánh trạng thái đã kiểm tra đến tuần 8. “Chưa thực hiện” không có nghĩa chức năng đã được kiểm thử.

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
| Integration test Tuần 4 | Đã kiểm thử thực tế | Tại thời điểm tích hợp API/Database/RabbitMQ: 16 passed, 0 failed trên PostgreSQL và RabbitMQ thật. |
| Ngữ nghĩa delivery | Đã tài liệu hóa | At-least-once; MessageId ổn định để Worker consumer idempotent/deduplicate. Không tuyên bố exactly-once. |

## Tuần 5 — Media Worker

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Cấu hình consumer RabbitMQ | Đã kiểm thử thực tế | Worker kết nối broker từ environment variables; khai báo durable topology; tự kết nối lại nếu broker unavailable. |
| Consumer, prefetch và manual ACK | Đã kiểm thử thực tế | Consumer chạy trên queue thật, prefetch mặc định 1; ACK chỉ sau khi trạng thái/kết quả được lưu. |
| Kiểm tra message/job/file | Đã kiểm thử thực tế | Kiểm tra message ID, correlation, task, quan hệ job-video và file nguồn; message sai được handoff vào DLQ ở Tuần 6. |
| Claim job an toàn | Đã kiểm thử thực tế | SQL update atomic theo status/lease/AttemptCount; fencing ngăn attempt cũ ghi đè job đã được claim lại. |
| Retry và terminal failure | Đã kiểm thử thực tế | AttemptCount/MaxAttempts; lỗi được lưu, handoff Retry Queue có TTL đến Failed; test phục hồi khi source file xuất hiện. |
| Metadata bằng FFprobe | Đã kiểm thử với video mẫu thật | Duration, width, height, frame rate, format, video/audio codec, file size được ghi JSON; width/height/duration cập nhật Video. |
| Thumbnail bằng FFmpeg | Đã kiểm thử với video mẫu thật | FFmpeg tạo JPEG vào Storage; đường dẫn được lưu JobResult và file được kiểm tra tồn tại/không rỗng. |
| Timeout, cancellation, tiến độ | Đã triển khai | `ProcessStartInfo.ArgumentList`, không shell; timeout cho tiến trình; progress dựa trên FFmpeg `out_time_us`; file output không truyền qua RabbitMQ. |
| Lỗi file nguồn/FFprobe/FFmpeg | Đã kiểm thử thực tế | Test xác nhận job Failed sau MaxAttempts, không tạo JobResult giả và message được ACK sau khi lưu trạng thái. |
| Integration test tổng | Đã kiểm thử thực tế | `dotnet test .\AsyncVideoProcessing.slnx`: 23 passed, 0 failed trên PostgreSQL/RabbitMQ thật và FFmpeg/FFprobe 9.1. |
| RabbitMQ → Worker end-to-end | Đã kiểm thử | Worker test dùng queue riêng trên broker thật; API/Outbox được kiểm thử riêng trong các integration test. |

## Tuần 6 — Xử lý lỗi và phục hồi

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Main Queue, Retry Queue, Dead Letter Queue | Đã kiểm thử thực tế | Durable exchange/queue; Retry Queue là quorum, TTL per-message và `at-least-once` dead-letter về Main Queue. |
| Handoff retry/DLQ và ACK | Đã kiểm thử thực tế | Persistent publish bật Publisher Confirms; chỉ ACK delivery cũ sau khi broker xác nhận; lỗi handoff giữ/requeue delivery chưa ACK. |
| Retry hữu hạn và phân loại lỗi | Đã kiểm thử thực tế | `MaxAttempts` giới hạn xử lý Job; `MaxInfrastructureRetries` giới hạn lỗi DB/handoff; media không hợp lệ/message sai vào DLQ. |
| Lưu ErrorMessage | Đã kiểm thử thực tế | Lỗi Job được ghi trước handoff DLQ. Trong outage Database, không thể ghi DB; lý do cuối được lưu trong header DLQ. |
| Idempotency và claim an toàn | Đã kiểm thử thực tế | Atomic claim theo status/lease/attempt và fencing; duplicate không tạo JobResult trùng; không ghi đè kết quả Completed. |
| Lease renewal và expired recovery | Đã kiểm thử thực tế | Heartbeat và tiến độ FFmpeg gia hạn lease; lease hết hạn còn attempt được claim lại; hết lượt chuyển Failed/DLQ. |
| Worker shutdown khi đang xử lý | Đã kiểm thử thực tế | Worker dừng khi giữ delivery chưa ACK; replacement Worker nhận lại và hoàn tất Job, chỉ một JobResult. |
| RabbitMQ đóng kết nối Worker | Đã kiểm thử thực tế | RabbitMQ Management API đóng kết nối đang hoạt động; Worker kết nối lại và xử lý Job mới. |
| PostgreSQL không khả dụng | Đã kiểm thử thực tế | Worker dùng kết nối DB hỏng riêng; số lần retry hữu hạn và message được xác nhận handoff vào DLQ. |
| Logging | Đã triển khai | Structured scope theo JobId/MessageId/CorrelationId; có log nhận, FFmpeg, retry, lỗi, confirm, ACK/NACK; không log credentials. |
| Integration test tổng | Đã kiểm thử thực tế | `dotnet test .\AsyncVideoProcessing.slnx -m:1 --no-build --no-restore`: 30 passed, 0 failed. |

## Tuần 7 — Web Client

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Giao diện HTML/CSS/JavaScript tiếng Việt | Đã kiểm tra trên trình duyệt | Responsive layout; không dùng framework hoặc dữ liệu mẫu. |
| Tổng quan dữ liệu | Đã kiểm tra thực tế | `/dashboard/summary` đếm Video/Job từ PostgreSQL; test xác minh các trạng thái. |
| Upload video | Đã kiểm tra thực tế | Qua form multipart thật, hiển thị tên/dung lượng; API 201 đưa người dùng tới chi tiết. |
| Xử lý lỗi upload | Đã kiểm tra thực tế | Video có chữ ký không hợp lệ trả HTTP 400 và giao diện hiện thông báo tiếng Việt. |
| Danh sách/tìm kiếm/lọc Video | Đã kiểm thử thực tế | API hỗ trợ phân trang, lọc trạng thái và tìm tên tệp không phân biệt hoa thường; CORS cho localhost. |
| Tạo Thumbnail và Metadata | Đã kiểm tra end-to-end | Trình duyệt tạo Job qua API; Outbox/RabbitMQ/Worker xử lý video sample thật. |
| Theo dõi trạng thái Job | Đã kiểm tra thực tế | Polling mỗi 3 giây; UI dừng polling ở trạng thái terminal. |
| Hiển thị Metadata | Đã kiểm tra thực tế | Chỉ đọc ResultData từ Database; trình duyệt hiển thị duration, dimensions, frame rate, format và codecs. |
| Hiển thị Thumbnail | Đã kiểm tra thực tế | Ảnh được tải từ endpoint chỉ trả Result Thumbnail đã lưu cho đúng Video; ảnh thực tế load thành công. |
| Kết nối API và lỗi HTTP | Đã kiểm tra thực tế | Có trạng thái kết nối, cấu hình địa chỉ API, loading, Problem Details và thông báo lỗi. |
| Kiểm thử API tổng | Đã kiểm thử thực tế | Tổng suite: 34 passed, 0 failed trên PostgreSQL/RabbitMQ và FFmpeg/FFprobe thật. |

## Chức năng theo đề tài

| Hạng mục | Trạng thái |
|---|---|
| Upload và truy vấn video qua API | Đã kiểm thử |
| Tạo Job, xử lý trạng thái | Đã kiểm thử; Worker xử lý Thumbnail và Metadata |
| Worker xử lý thumbnail | Đã kiểm thử bằng FFmpeg và video mẫu thật |
| Worker xử lý metadata | Đã kiểm thử bằng FFprobe và video mẫu thật |
| Worker transcode | Chưa thực hiện; API chưa hỗ trợ tạo tác vụ Transcode |
| RabbitMQ | API Publisher và Worker consumer đã kiểm thử trên broker thật |
| Web Client | Đã kiểm tra thực tế với Media API và Worker |
| Docker Compose | Đã có PostgreSQL, RabbitMQ, Media API, Media Worker và Web Client; kiểm tra trạng thái thực tế ở Tuần 8 bên dưới |
| Kiểm thử database/API/RabbitMQ/Worker | Integration tests chạy trên PostgreSQL, RabbitMQ và FFmpeg thật; có unit-test project riêng |
| Tài liệu API, kiến trúc, checklist, database và chạy Web Client | Đã cập nhật |

## Tuần 8 — Docker và kiểm thử toàn hệ thống

| Hạng mục | Trạng thái | Ghi chú |
|---|---|---|
| Multi-stage Dockerfile cho Media API và Media Worker | Đã triển khai | Build context ở repository root để resolve Shared project reference; runtime chạy non-root. |
| FFmpeg/FFprobe trong Worker image | Đã triển khai | Cài gói FFmpeg từ image Debian runtime; kiểm tra binary khi Worker khởi động. |
| Docker Compose đầy đủ | Đã triển khai | PostgreSQL, RabbitMQ, API, Worker và Web Client trên network riêng; restart policy và healthcheck được cấu hình. |
| PostgreSQL/RabbitMQ/Storage persistence | Đã triển khai | Named volumes giữ dữ liệu; không sử dụng lệnh xóa volume trong kiểm thử. |
| Nội bộ Docker networking | Đã triển khai | API và Worker dùng `postgres`/`rabbitmq` theo service name; Storage dùng chung giữa API và Worker. |
| API migration trong deployment | Đã triển khai | API migrate PostgreSQL trước khi nhận healthcheck thành công. |
| `.env.example` và secret handling | Đã triển khai | `.env` thật được ignore; cấu hình mật khẩu yêu cầu khi validate Compose. |
| Unit tests xUnit | Đã bổ sung | TaskType parsing, retry delay, maximum attempts và duplicate ACK policy. |
| Integration tests xUnit | Đã có | PostgreSQL, RabbitMQ, upload/API, Worker, Thumbnail và Metadata. |
| Docker Compose build và chạy container | Đã kiểm tra thực tế | `docker compose up -d --build`; postgres, rabbitmq, media-api, media-worker và web đều healthy. |
| API migration trong container | Đã kiểm tra thực tế | API khởi động, kết nối PostgreSQL và healthcheck chỉ healthy sau khi migration thành công. |
| FFmpeg/FFprobe và shared storage trong containers | Đã kiểm tra thực tế | Worker báo cả hai executable sẵn sàng; API/Worker cùng mount named volume `media_storage`. |
| Manual test qua Web Client trong Compose | Đã kiểm tra thực tế | Upload video mẫu qua UI; Metadata và Thumbnail jobs Completed; kết quả đọc được từ API và hiển thị trong Web Client. |
| Unit/integration xUnit | Đã kiểm tra thực tế | `dotnet test .\AsyncVideoProcessing.slnx -m:1`: 22 unit + 34 integration pass, 0 failed. |

## Việc cần làm tiếp

1. Triển khai Transcode nếu nằm trong phạm vi đồ án.
2. Xây dựng quy trình quan sát, khôi phục và phát lại message từ DLQ trên môi trường triển khai.
