# Đề tài 17 · RideBooking · Tuần 4

Tuần 4 nối tiếp Tuần 3: chuyến được ghép sẽ báo trạng thái trực tiếp qua SignalR, trang điều phối có đăng nhập và đăng ký tài khoản.

## Chạy bằng Docker Compose

Cần cài Docker Desktop và đợi Docker Engine chạy xong. Mở PowerShell ở thư mục `RideBooking`:

```powershell
Copy-Item .env.example .env
docker compose up --build -d
docker compose ps
```

Mở các trang:

- Đặt chuyến: <http://localhost:5050>
- Điều phối: <http://localhost:5050/operations.html>
- Tình trạng SignalR: <http://localhost:5051/health>
- RabbitMQ Management: <http://localhost:15672> (tài khoản cục bộ mặc định `rides` / `rides-demo`)

Ở trang điều phối, tạo tài khoản bằng email và mật khẩu ít nhất 12 ký tự; tài khoản đăng ký có quyền Dispatcher. Muốn tạo admin ban đầu, điền `ADMIN_EMAIL` và `ADMIN_PASSWORD` trong `.env` trước khi chạy. Không gửi file `.env` lên GitHub.

Khi dùng xong, chạy `docker compose down`. Dữ liệu SQLite và hàng đợi RabbitMQ vẫn được giữ trong volume. Không dùng `docker compose down -v` nếu muốn giữ dữ liệu.

## Luồng hoạt động

1. Hành khách gửi yêu cầu đặt chuyến tới Trip API.
2. API lưu chuyến cùng tin nhắn `trip.match` trong SQLite. Outbox Publisher gửi tin tới RabbitMQ sau khi lưu thành công.
3. Matching Worker đọc hàng đợi, tìm tài xế đang hoạt động và có xe, rồi lưu trạng thái `Matched` cùng tài xế/xe vào SQLite.
4. Worker tạo sự kiện `trip.status` trong outbox cùng giao dịch. Outbox Publisher chuyển sự kiện qua RabbitMQ tới hàng đợi `ride.notifications`.
5. Notification Service phát `TripChanged` qua SignalR tới trình duyệt của hành khách liên quan. Trang đặt xe và điều phối tự tải lại dữ liệu; không cần bấm làm mới.

Trang điều phối dùng cookie đăng nhập, mật khẩu được băm, mật khẩu tối thiểu 12 ký tự và giới hạn số lần thử đăng nhập. API quản lý tài xế, xe và chuyến yêu cầu tài khoản Dispatcher hoặc Admin. Đăng ký hiện kích hoạt tài khoản Dispatcher ngay để dễ thực hành.

## Xem log và thử realtime

```powershell
docker compose logs -f api matching-worker notifications rabbitmq
```

Mở trang đặt chuyến và trang điều phối ở hai cửa sổ. Tạo chuyến; trạng thái và tên tài xế sẽ tự hiện khi Worker ghép xong. Nếu chưa có tài xế rảnh, hoàn tất/hủy một chuyến hoặc gán xe rồi theo dõi yêu cầu được thử lại.

## Dịch vụ

- `TripApi`: trang web, REST API, đăng nhập cookie và Outbox Publisher.
- `MatchingWorker`: nhận yêu cầu từ `ride.match` và ghép tài xế.
- `NotificationService`: nhận sự kiện từ `ride.notifications` và phát SignalR Hub `/hubs/trips`.
- `rabbitmq`: broker và hàng đợi bền vững.
- `Shared`: SQLite, outbox và kết nối RabbitMQ dùng chung.

## Giới hạn của bản học tập

SQLite được chia sẻ giữa các container trên volume Docker cục bộ, không phù hợp để đặt trên thư mục mạng hoặc nhiều máy. SignalR chỉ gửi sự kiện cho trình duyệt đã đăng ký theo mã hành khách. Hãy chỉ chạy cục bộ; không nhập thông tin cá nhân thật hoặc mở dịch vụ ra Internet. Đăng ký Dispatcher đang mở cho mục đích thực hành; nếu triển khai thực tế cần quy trình admin duyệt và cấp vai trò.
