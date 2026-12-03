# Đề tài 17 · RideBooking · Tuần 2

Mốc Tuần 2 nối tiếp phần đặt chuyến và lưu SQLite của Tuần 1. Thêm danh sách tài xế, phương tiện, gán xe cho tài xế và điều phối thủ công chuyến đang chờ.

## Chạy ứng dụng

Cần cài .NET SDK 10. Mở PowerShell ở thư mục `RideBooking` rồi chạy:

```powershell
dotnet run --project TripApi -- --urls http://localhost:5000
```

Mở trang đặt chuyến tại <http://localhost:5000> và trang điều phối tại <http://localhost:5000/operations.html>. Dữ liệu được lưu trong `RideBooking/data/rides-week1.db`. Cơ sở dữ liệu tự tạo dữ liệu mẫu cho hai hành khách, hai tài xế và ba xe khi chạy lần đầu.

## Luồng điều phối

1. Hành khách đặt chuyến; chuyến mới có trạng thái `Requested`.
2. Điều phối viên thêm tài xế và xe nếu cần, rồi gán một xe cho mỗi tài xế.
3. Với chuyến đang chờ, chọn tài xế đang rảnh và nhấn **Phân công**. Một tài xế không thể nhận hai chuyến cùng lúc và cần có xe.
4. Điều phối viên chuyển chuyến sang `InProgress`, sau đó `Completed`; tài xế tự trở lại trạng thái rảnh. Chuyến cũng có thể bị hủy.

Thông tin tài xế trong mốc này gồm tên, điện thoại, số bằng lái và ngày hết hạn. Hồ sơ có thể tạm nghỉ/kích hoạt. Xe có biển số, dòng xe và số ghế. Đây là trang học tập chạy cục bộ; đăng nhập, phân quyền, RabbitMQ và SignalR được bổ sung ở các mốc sau.

## API

| Phương thức | Đường dẫn | Công dụng |
|---|---|---|
| GET | `/health` | Kiểm tra API đang chạy |
| GET | `/passengers` | Danh sách hành khách mẫu |
| POST | `/trips` | Tạo chuyến |
| GET | `/trips` | Danh sách chuyến cho điều phối |
| GET | `/trips/{id}` | Chi tiết một chuyến |
| GET | `/users/{userId}/trips` | Lịch sử chuyến của hành khách |
| GET / POST | `/drivers` | Xem / thêm hồ sơ tài xế |
| GET | `/drivers/{id}` | Chi tiết tài xế |
| PUT | `/drivers/{id}/vehicle` | Gán hoặc gỡ xe của tài xế |
| PATCH | `/drivers/{id}/status` | Kích hoạt hoặc cho tài xế nghỉ |
| GET / POST | `/vehicles` | Xem / thêm xe |
| GET | `/vehicles/{id}` | Chi tiết xe |
| POST | `/trips/{id}/assign` | Gán tài xế và xe cho chuyến |
| PATCH | `/trips/{id}/status` | Bắt đầu, hoàn tất hoặc hủy chuyến |

Ví dụ tạo chuyến bằng PowerShell:

```powershell
$body = @{ userId = 1; pickup = 'Trường ICTU'; destination = 'Bến xe Thái Nguyên' } | ConvertTo-Json
Invoke-RestMethod http://localhost:5000/trips -Method Post -ContentType 'application/json' -Body $body
```

Mốc này vẫn chạy một API và dùng SQLite. Không mở trang điều phối ra Internet hoặc nhập thông tin cá nhân thật.
