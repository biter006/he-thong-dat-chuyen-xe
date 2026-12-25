# RideBooking – Đề tài 17

Hệ thống nhận yêu cầu đặt chuyến, ghép tài xế qua RabbitMQ và gửi trạng thái về trình duyệt bằng SignalR. Trip API, Matching Worker và Notification Service chạy trong các container riêng. SQLite lưu dữ liệu và hộp thư gửi sự kiện.

## Chạy bằng Docker

1. Cài Docker Desktop và mở Docker Engine.
2. Mở PowerShell tại thư mục `RideBooking`, nơi có `docker-compose.yml`.
3. Sao chép cấu hình mẫu và đổi mật khẩu, mã mời nếu cần.

```powershell
Copy-Item .env.example .env
docker compose -p ridebooking-full up --build -d
docker compose -p ridebooking-full ps
```

Mở các trang sau khi các dịch vụ đã chạy.

- Hành khách và đặt chuyến tại http://localhost:5050
- Điều phối tại http://localhost:5050/operations.html
- Kiểm tra Notification Service tại http://localhost:5051/health
- RabbitMQ Management tại http://localhost:15673

Tài khoản quản trị được tạo từ `ADMIN_EMAIL` và `ADMIN_PASSWORD` trong `.env` khi cơ sở dữ liệu được khởi tạo. Cấu hình mẫu dùng `admin@ridebooking.local` và `DemoAdmin-Change-Me` cho máy học tập. Mã mời tạo tài khoản điều phối là `DemoInvite-Change-Me` trong cấu hình mẫu. Hãy đổi các giá trị này trước khi dùng ngoài máy học tập. Không đưa `.env` lên Git.

Đăng ký một hành khách ở trang đặt chuyến. Mở cửa sổ ẩn danh để đăng nhập quản trị ở trang điều phối. Dùng hai phiên trình duyệt riêng vì cookie đăng nhập được dùng chung giữa các tab. Tạo chuyến, quan sát trạng thái và tài xế xuất hiện tự động. Trong trang điều phối, chọn bắt đầu rồi hoàn tất chuyến. Hành khách sẽ nhận từng cập nhật.

## Kiểm tra tự động

Cần .NET 10 SDK và hệ thống Docker đang chạy. Kiểm tra trình duyệt cần Node.js 24 và Chrome. Công cụ tạo dữ liệu mẫu để kiểm tra API, quyền truy cập, ghép chuyến và SignalR. Script phục hồi tạm dừng RabbitMQ, Worker và Notification Service của project đã chọn, sau đó khởi động lại chúng.

```powershell
dotnet run --project tools/SmokeRunner
.\tools\verify-recovery.ps1 -Project ridebooking-full -EnvFile .env
node tools/browser-smoke.mjs
```

Công cụ mặc định dùng tài khoản quản trị trong `.env.example`. Nếu đã đổi tài khoản, đặt `RIDE_ADMIN_EMAIL` và `RIDE_ADMIN_PASSWORD` trong môi trường PowerShell trước khi chạy. Có thể đổi `RIDE_API_URL` và `RIDE_HUB_URL` nếu đổi cổng. Mỗi lượt kiểm tra lưu thêm dữ liệu vào cơ sở dữ liệu đang chạy.

## Theo dõi và dừng

```powershell
docker compose -p ridebooking-full logs -f api matching-worker notifications rabbitmq
docker compose -p ridebooking-full down
```

Lệnh `down` giữ volume dữ liệu. Chỉ thêm `-v` vào lệnh `down` khi muốn xóa toàn bộ dữ liệu và hàng đợi của project này. Dùng cùng tên project cho mọi lệnh.

## Kiến trúc

```mermaid
flowchart LR
    P[Passenger Web] -->|REST| A[Trip API]
    O[Operations Web] -->|REST| A
    A --> D[(SQLite và outbox)]
    A -->|trip.match| R[RabbitMQ]
    R -->|ride.match| W[Matching Worker]
    W --> D
    D -->|Outbox Publisher trong API| A
    A -->|trip.status| R
    R -->|ride.notifications| N[Notification Service]
    N -->|SignalR| P
    N -->|SignalR| O
```

Khi tạo chuyến, API lưu chuyến và yêu cầu ghép trong cùng giao dịch. Publisher gửi bản ghi outbox đến RabbitMQ rồi đánh dấu đã gửi khi broker xác nhận. Worker lấy yêu cầu, chọn tài xế rảnh có xe và lưu trạng thái cùng sự kiện. Notification Service đọc hàng đợi sự kiện và gửi qua SignalR đến hành khách tương ứng và trang điều phối. Khi kết nối lại, trang tải lịch sử từ API.

## API chính

| Phương thức | Đường dẫn | Quyền và mục đích |
|---|---|---|
| POST | `/auth/register` | Tạo tài khoản hành khách |
| POST | `/auth/register-dispatcher` | Tạo tài khoản điều phối bằng mã mời |
| POST | `/auth/login` | Đăng nhập bằng email và mật khẩu |
| POST | `/auth/logout` | Đăng xuất |
| GET | `/auth/me` | Xem phiên hiện tại |
| POST | `/trips` | Tạo chuyến cho hành khách của mình |
| GET | `/trips/{id}` | Xem chuyến của mình hoặc theo quyền điều phối |
| GET | `/users/{userId}/trips` | Xem lịch sử của mình hoặc theo quyền điều phối |
| PATCH | `/trips/{id}/status` | Điều phối đổi trạng thái hợp lệ |
| GET | `/drivers/available` | Điều phối xem tài xế đang rảnh |
| GET, POST | `/drivers` | Điều phối xem và thêm tài xế |
| GET, POST | `/vehicles` | Điều phối xem và thêm xe |
| PUT | `/drivers/{id}/vehicle` | Gán xe cho tài xế |
| PATCH | `/drivers/{id}/status` | Kích hoạt hoặc tạm nghỉ tài xế |
| POST | `/trips/{id}/assign` | Phân công thủ công chuyến đang chờ |
| GET | `/operations/dashboard` | Chỉ số và cảnh báo vận hành |
| GET | `/operations/fleet` | Dữ liệu khách hàng, tuyến, ca làm và đối soát |
| POST | `/fare/quote` | Tính cước dự kiến của hành khách |
| GET, POST | `/routes` | Xem hoặc tạo tuyến, giờ chạy và giá tuyến |
| GET | `/reports/finance?from=YYYY-MM-DD&to=YYYY-MM-DD` | Báo cáo tài chính theo ngày |
| PATCH | `/trips/{id}/payment` | Ghi nhận chuyến đã thanh toán |
| POST | `/expenses` | Ghi chi phí vận hành |

Trạng thái chuyến gồm `Requested`, `Matched`, `InProgress`, `Completed` và `Cancelled`. Chuyến chỉ chuyển theo các bước hợp lệ. Nếu chưa có tài xế rảnh, chuyến tiếp tục chờ và được đưa lại vào hàng đợi khi tài xế hoặc xe sẵn sàng.

Trang điều phối có biểu mẫu sửa hồ sơ tài xế, lịch bảo dưỡng, ca làm và chấm công, đánh giá, khiếu nại, vi phạm, khách VIP hoặc đại lý, mã ưu đãi, tuyến và giờ chạy. Cước tuyến được ưu tiên khi điểm đi và điểm đến trùng tuyến. Các chuyến khác dùng giá mở cửa và đơn giá theo km. Khách VIP được giảm 5%, có thể dùng thêm mã ưu đãi.

Ở mục vị trí, chọn tài xế và bật chia sẻ để gửi vị trí thiết bị đang mở trình duyệt. Trình duyệt sẽ xin quyền vị trí. Bản đồ OpenStreetMap cần Internet. Khi hoàn tất chuyến, điều phối viên ghi nhận thanh toán và chi phí để xem báo cáo, hoa hồng và lịch sử trả tài xế.

## Cấu hình

| Biến | Ý nghĩa |
|---|---|
| `API_PORT`, `NOTIFICATION_PORT` | Cổng HTTP trên máy |
| `APP_ORIGIN` | Origin của trang web được SignalR cho phép |
| `SIGNALR_PUBLIC_URL` | URL hub mà trình duyệt truy cập |
| `RABBITMQ_USER`, `RABBITMQ_PASSWORD` | Tài khoản broker |
| `ADMIN_EMAIL`, `ADMIN_PASSWORD` | Tài khoản quản trị khởi tạo, mật khẩu tối thiểu 12 ký tự |
| `DISPATCHER_INVITE_CODE` | Mã mời điều phối, tối thiểu 12 ký tự |
| `FARE_BASE_VND`, `FARE_PER_KM_VND` | Giá mở cửa và đơn giá mỗi km |
| `COMMISSION_PERCENT` | Tỷ lệ hoa hồng tài xế theo phần trăm |

Docker cấp tên dịch vụ `rabbitmq` qua mạng Compose. Dữ liệu SQLite và khóa bảo vệ cookie nằm trong volume `ridedata`. Đổi cổng thì cập nhật đồng thời `APP_ORIGIN` và `SIGNALR_PUBLIC_URL`.

## Báo cáo

Xem [báo cáo đề tài](docs/Bao-cao-RideBooking.docx) và [bản văn bản](docs/BAO-CAO.md). Báo cáo trình bày yêu cầu, kiến trúc, thiết kế, cách triển khai và kết quả kiểm tra.

## Phạm vi sử dụng

Bản này phục vụ thực hành trên một máy. SQLite và khóa cookie dùng volume chung, phù hợp với Docker cục bộ. Khi triển khai nhiều máy, cần cơ sở dữ liệu dùng chung có máy chủ, quản lý khóa tập trung, HTTPS và quy trình cấp quyền phù hợp. SignalR không lưu lịch sử sự kiện cho trình duyệt mất kết nối. Sau khi kết nối lại, ứng dụng đọc trạng thái mới nhất qua REST.
