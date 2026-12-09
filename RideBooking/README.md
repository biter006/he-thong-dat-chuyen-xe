# Đề tài 17 · RideBooking · Tuần 3

Tuần 3 nối tiếp Tuần 2: mỗi chuyến mới được đưa vào RabbitMQ, một Matching Worker riêng nhận yêu cầu và tự ghép tài xế đang rảnh cùng xe.

## Chạy bằng Docker Compose

Cần có Docker Desktop và đợi Docker Engine chạy xong. Mở PowerShell tại thư mục `RideBooking`:

```powershell
Copy-Item .env.example .env
docker compose up --build -d
docker compose ps
```

Mở các trang:

- Đặt chuyến: <http://localhost:5050>
- Điều phối và xem tài xế: <http://localhost:5050/operations.html>
- RabbitMQ Management: <http://localhost:15672> (tài khoản cục bộ mặc định `rides` / `rides-demo`)

Khi dùng xong, chạy `docker compose down`. Dữ liệu SQLite và hàng đợi RabbitMQ vẫn được giữ trong volume. Không dùng `docker compose down -v` nếu muốn giữ dữ liệu.

## Luồng hoạt động

1. Trình duyệt gửi yêu cầu đặt chuyến tới Trip API.
2. API ghi chuyến và tin nhắn `trip.match` vào SQLite trong cùng giao dịch. Nếu RabbitMQ tạm ngắt, tin nhắn còn ở outbox để gửi lại sau.
3. Outbox Publisher trong Trip API gửi tin nhắn bền vững tới exchange `rides`; API chỉ đánh dấu đã gửi sau khi RabbitMQ xác nhận.
4. Matching Worker nhận tin từ hàng đợi `ride.match`, tìm tài xế đang hoạt động, đã được gán xe và không có chuyến đang chạy.
5. Worker lưu tài xế, xe và trạng thái `Matched` vào SQLite. Mở trang điều phối và nhấn **Tải lại** để xem kết quả.

Nếu chưa có tài xế phù hợp, chuyến giữ trạng thái `Requested`. Khi điều phối viên gán xe, kích hoạt tài xế hoặc một chuyến hoàn tất/bị hủy, các chuyến đang chờ được đưa vào hàng đợi thử lại. Điều phối viên cũng có thể gán thủ công trong trang điều phối. Tin nhắn trùng không tạo phân công trùng vì Worker chỉ xử lý chuyến còn ở trạng thái `Requested`.

## Xem log

```powershell
docker compose logs -f api matching-worker rabbitmq
```

Tạo một chuyến mới rồi xem log `matching-worker`: khi tìm được tài xế, log sẽ nêu mã chuyến, tên tài xế và biển số xe. Nhấn `Ctrl+C` chỉ dừng xem log.

## Cấu trúc dịch vụ

- `TripApi`: trang web, REST API, SQLite và Outbox Publisher.
- `MatchingWorker`: tiến trình nền nhận yêu cầu và ghép tài xế.
- `rabbitmq`: exchange, hàng đợi bền vững và trang quản lý hàng đợi.
- `Shared`: kết nối SQLite, quy tắc phân công và mã giao tiếp với RabbitMQ.

SQLite được chia sẻ giữa API và Worker trong volume Docker cục bộ cho bài học. Không đặt volume này trên thư mục mạng hoặc mở cổng ứng dụng ra Internet. SignalR và cập nhật trực tiếp được thêm ở Tuần 4; hiện tại hãy tải lại trang điều phối để xem trạng thái mới.
