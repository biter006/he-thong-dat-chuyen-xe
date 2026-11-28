# Đề tài 17 — Hệ thống đặt chuyến xe và phân phối tài xế

Ứng dụng minh họa môn Phát triển ứng dụng phân tán. Hành khách tạo chuyến qua REST API, RabbitMQ chuyển yêu cầu cho Worker ghép tài xế, SignalR thông báo trạng thái về trình duyệt. Giao diện và tài liệu bằng tiếng Việt.

## Kiến trúc và luồng xử lý

1. **Trip API** phục vụ giao diện, REST API và ghi chuyến vào SQLite. API đồng thời lưu thông điệp vào bảng outbox trong cùng giao dịch.
2. **Outbox Publisher** trong API chuyển thông điệp bền vững đến exchange `rides` của RabbitMQ và chờ xác nhận trước khi đánh dấu đã gửi. Nếu RabbitMQ ngắt, thông điệp chờ được gửi lại.
3. **Matching Worker** nhận `trip.match` từ hàng đợi `ride.match`, chọn tài xế khả dụng có ID nhỏ nhất. Giao dịch SQLite `BEGIN IMMEDIATE` khóa ghi khi chọn/gán, tránh hai worker gán cùng tài xế. Nếu nhận lại yêu cầu, worker bỏ qua chuyến đã không còn `Requested`.
4. Khi trạng thái thay đổi, API hoặc Worker lưu `trip.status` vào outbox. Publisher đẩy thông điệp, **Notification Service** nhận từ `ride.notifications`, gửi SignalR event `TripChanged` đến nhóm hành khách.
5. Trình duyệt cập nhật lịch sử và danh sách tài xế khi nhận thông báo. Dữ liệu lưu trên volume Docker, vẫn còn khi dừng container.

SQLite được chọn vì gọn và không cần cài server CSDL. Ba tiến trình cùng máy chia sẻ một volume. Đây là ví dụ học tập; không dùng SQLite trên volume mạng hoặc nhiều máy. Dùng PostgreSQL và outbox dispatcher có cơ chế claim/lease nếu mở rộng nhiều máy hoặc nhiều bản sao API.

## Yêu cầu

- Docker Desktop có Docker Compose, đã khởi động Docker Engine và dùng Linux containers.
- VS Code (khuyến nghị cài extension Docker và REST Client).
- Internet để tải Docker image, gói NuGet khi build và thư viện SignalR trên CDN khi mở giao diện.
- Cổng máy 5000, 5001 và 15672 chưa được chương trình khác sử dụng.

## Chạy bằng VS Code

1. Mở thư mục dự án trong VS Code: **File → Open Folder**.
2. Mở Docker Desktop và đợi Docker Engine chạy xong.
3. Tạo file `.env` từ `.env.example`, đặt email và mật khẩu admin (tối thiểu 14 ký tự). Ví dụ PowerShell:

   ```powershell
   Copy-Item .env.example .env
   notepad .env
   ```

   Sửa `ADMIN_EMAIL` và `ADMIN_PASSWORD`; không chia sẻ hoặc đưa file `.env` lên Git. Tài khoản admin đầu tiên được tạo tự động khi ứng dụng khởi động lần đầu.
4. Mở **Terminal → New Terminal**, chạy:

   ```powershell
   docker compose up --build -d
   docker compose ps
   ```

5. Mở <http://localhost:5000/operations.html>, đăng nhập bằng email/mật khẩu admin đã cấu hình. Tài khoản mới đăng ký sẽ chờ admin duyệt tại mục **Tài khoản**; admin gán vai trò Dispatcher, Accountant hoặc Driver rồi bật Active.
6. Trang đặt xe công khai là <http://localhost:5000>. Dùng trang này để tạo chuyến mẫu; nhân viên đăng nhập ở trang quản lý để xem đơn, điều phối và cập nhật dữ liệu. Có thể mở RabbitMQ tại <http://localhost:15672>.
7. Xem log bằng `docker compose logs -f api worker notifications`. Nhấn `Ctrl+C` để dừng xem log. Dừng hệ thống bằng `docker compose down` (dữ liệu vẫn giữ).

### Vai trò trên trang quản lý

| Vai trò | Quyền chính |
|---|---|
| Admin | Toàn quyền, quản lý tài khoản và dữ liệu nhạy cảm tài xế |
| Dispatcher | Đơn chuyến, phân công, tài xế, xe và hồ sơ vận hành |
| Accountant | Dashboard, báo cáo tài chính, cước, chi phí và đối soát |
| Driver | Xem chuyến và hồ sơ ca làm được liên kết với tài khoản |

Tại trang **Tài xế**, admin xem được đầy đủ CCCD và số bằng lái; vai trò khác chỉ nhận dữ liệu đã che. Bản đồ/GPS hiện là dữ liệu mô phỏng, không lấy vị trí thật.

Trang quản lý RabbitMQ: <http://localhost:15672>, tài khoản/mật khẩu mặc định cho bài thực hành: `rides` / `rides-demo`. Đây chỉ là tài khoản ví dụ dùng cục bộ. Để đổi, sao chép `.env.example` thành `.env` và sửa trước lần chạy đầu; không đưa `.env` lên Git. RabbitMQ giữ tài khoản ban đầu trong volume đã tạo.

## Kiểm thử API

Mở `RideBooking.http` bằng extension REST Client hoặc dùng PowerShell. Ví dụ tạo chuyến:

```powershell
Invoke-RestMethod http://localhost:5000/trips -Method Post -ContentType 'application/json' -Body '{"userId":1,"pickup":"Truong ICTU","destination":"Ben xe"}'
```

Phản hồi HTTP 201 có dạng (ID và thời gian thay đổi):

```json
{"id":1,"userId":1,"pickup":"Truong ICTU","destination":"Ben xe","status":"Requested","driverId":null,"driverName":null,"createdAt":"2026-01-01T00:00:00+00:00"}
```

Các endpoint:

| Phương thức | Đường dẫn | Chức năng |
|---|---|---|
| POST | `/trips` | Tạo chuyến với `userId`, `pickup`, `destination` |
| GET | `/trips/1` | Chi tiết chuyến có ID 1 |
| GET | `/users/1/trips` | Lịch sử của hành khách 1 |
| PATCH | `/trips/1/status` | Đổi trạng thái, ví dụ `{"status":"InProgress"}` |
| GET | `/drivers/available` | Danh sách tài xế khả dụng |

Các thao tác GET trả về JSON; chuyến không tồn tại trả 404, dữ liệu tạo sai trả 400, chuyển trạng thái sai trả 409. Mã hành khách mẫu 1 là Nguyễn An và 2 là Trần Bình; tài xế có ID 1–3. Thứ tự ghép theo ID tăng dần, không dựa trên vị trí thực tế.

Chuyển trạng thái: `Requested → Matched` do Worker thực hiện; `Matched → InProgress → Completed`; có thể hủy từ `Requested`, `Matched`, `InProgress`. Khi hoàn thành hoặc hủy, tài xế được trả về trạng thái khả dụng.

**Kiểm tra realtime:** mở hai tab, chọn hai hành khách khác nhau; tạo chuyến ở tab thứ nhất. Tab thứ nhất nhận `TripChanged` và cập nhật lịch sử; tab thứ hai không nhận sự kiện của chuyến đó. Có thể xem kết nối tại `http://localhost:5001/hubs/trips` bằng SignalR client. Sau khi mất kết nối, client tự kết nối lại và đọc lại lịch sử.

## Giới hạn và lưu ý bảo mật

- Khi không còn tài xế, chuyến giữ `Requested`; phiên bản này chưa tự ghép lại khi tài xế rảnh, có thể hủy và đặt lại. Đây là giới hạn nghiệp vụ được biết đến.
- Outbox có thể gửi lại sự kiện nếu tiến trình dừng sau lúc RabbitMQ xác nhận nhưng trước lúc đánh dấu đã gửi. Ghép tài xế có kiểm tra trạng thái để tránh gán lặp; thông báo có thể xuất hiện lặp. Thiết kế hiện tại giả định chỉ chạy một API publisher và một Notification Service; không scale ngang các dịch vụ này.
- Trang quản lý và nhóm SignalR vận hành dùng cookie đăng nhập, phân quyền phía máy chủ, chống CSRF và giới hạn thử đăng nhập. Hãy giữ bí mật `.env` và volume `ridedata` (chứa SQLite, khóa mã hóa CCCD/bằng lái và khóa cookie). Không xóa volume khi cần giữ dữ liệu.
- Giao diện hành khách và API đặt xe mẫu vẫn phục vụ bài thực hành, dùng mã hành khách minh họa; không coi đó là xác thực khách hàng thực tế. Chỉ chạy cục bộ, không đưa dữ liệu cá nhân thật hoặc mở cổng lên Internet. Trạng thái có thể đọc lại qua API; thông báo không lưu hộp thư cho người đang offline.
- Chưa tích hợp GPS thật, bản đồ, bảng giá, thanh toán, xuất báo cáo CSV, tự ghép theo vị trí/ca/loại xe, hoặc quy trình nghiệp vụ nhiều bước. Các phần chấm công, lịch ca, đánh giá và đối soát có endpoint quản lý; màn hình quản lý tập trung vào luồng vận hành cơ bản.
- Dùng CDN cho thư viện SignalR nên giao diện cần Internet. Không tích hợp bản đồ, giá cước hoặc thanh toán.

## Tình trạng kiểm tra

Các project TripApi, MatchingWorker và NotificationService được build bằng .NET SDK. Docker Compose và luồng chạy nhiều container cần được xác minh trên máy có Docker Engine.
