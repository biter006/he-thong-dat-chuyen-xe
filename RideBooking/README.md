# Đề tài 17 · RideBooking · Tuần 1

Đây là mốc đầu tiên của dự án: một ứng dụng nhỏ để hiểu luồng đặt chuyến trước khi thêm các dịch vụ phân tán ở những tuần sau.

## Tuần 1 làm được gì?

- Trang web cho chọn một trong hai hành khách mẫu, nhập điểm đón và điểm đến.
- API kiểm tra dữ liệu, tạo chuyến với trạng thái `Requested`, xem chi tiết và xem lịch sử chuyến của hành khách.
- SQLite lưu hành khách và chuyến; khởi động lại ứng dụng vẫn giữ dữ liệu.
- Không cần Docker, RabbitMQ hay SignalR trong mốc này.

## Luồng dễ hiểu

1. Người dùng điền biểu mẫu trên trang.
2. Trình duyệt gửi `POST /trips` đến Trip API.
3. API kiểm tra dữ liệu rồi nhờ `Store` ghi chuyến vào SQLite.
4. API trả lại chuyến vừa tạo; trang gọi `GET /users/{id}/trips` để cập nhật lịch sử.

## Chạy ứng dụng

Cần cài .NET SDK 10. Mở PowerShell tại thư mục `RideBooking`, sau đó chạy:

```powershell
dotnet run --project TripApi -- --urls http://localhost:5000
```

Mở <http://localhost:5000>. Dữ liệu cục bộ được lưu ở `RideBooking/data/rides-week1.db`.

## Thử API

Mở `RideBooking.http` bằng extension REST Client trong VS Code, hoặc dùng PowerShell:

```powershell
$body = @{ userId = 1; pickup = 'Trường ICTU'; destination = 'Bến xe Thái Nguyên' } | ConvertTo-Json
Invoke-RestMethod http://localhost:5000/trips -Method Post -ContentType 'application/json' -Body $body
Invoke-RestMethod http://localhost:5000/users/1/trips
```

API chính:

| Phương thức | Đường dẫn | Công dụng |
|---|---|---|
| GET | `/health` | Kiểm tra API đang chạy |
| GET | `/passengers` | Danh sách hành khách mẫu |
| POST | `/trips` | Tạo chuyến |
| GET | `/trips/{id}` | Xem một chuyến |
| GET | `/users/{userId}/trips` | Xem lịch sử của hành khách |

## Các mốc tiếp theo

- Tuần 2: hồ sơ tài xế, xe và điều phối chuyến.
- Tuần 3: RabbitMQ và worker ghép tài xế.
- Tuần 4: SignalR cập nhật trạng thái trực tiếp và đăng nhập quản lý.
- Tuần 5: dashboard, báo cáo, hoàn thiện tài liệu và triển khai.
