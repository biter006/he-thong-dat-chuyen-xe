# Báo cáo bài tập lớn
## Hệ thống đặt chuyến xe và phân phối tài xế

Học phần Phát triển ứng dụng phân tán

### 1. Bài toán và mục tiêu

Hành khách cần đặt xe từ một điểm đón đến một điểm đến và biết khi nào có tài xế nhận chuyến. Điều phối viên cần theo dõi các chuyến, quản lý tài xế và xe, xử lý chuyến đang chờ và cập nhật trạng thái. Nếu việc tìm tài xế diễn ra ngay trong yêu cầu HTTP, hành khách phải chờ toàn bộ quá trình xử lý. Hệ thống đưa yêu cầu vào RabbitMQ để Worker xử lý độc lập và dùng SignalR báo kết quả đến trình duyệt.

Sản phẩm gồm trang đặt chuyến, trang điều phối, API, Worker, dịch vụ thông báo và cơ sở dữ liệu. Mục tiêu là minh họa trao đổi qua REST, hàng đợi và kết nối thời gian thực trong một hệ thống có thể chạy bằng Docker Compose.

### 2. Yêu cầu chức năng

| Chức năng | Cách thực hiện |
|---|---|
| Tạo chuyến | Hành khách đăng nhập, nhập điểm đón và điểm đến. API lưu chuyến ở trạng thái Requested. |
| Ghép tài xế | Worker chọn tài xế đang hoạt động, đã gán xe và chưa có chuyến Matched hoặc InProgress. |
| Quản lý trạng thái | Điều phối viên chuyển chuyến qua Matched, InProgress, Completed hoặc Cancelled theo quy tắc. |
| Thông báo | Sự kiện trạng thái đi qua RabbitMQ đến Notification Service và được gửi bằng SignalR. |
| Tra cứu | Hành khách xem chi tiết và lịch sử của mình. Điều phối viên xem các chuyến và tài xế khả dụng. |
| Điều phối | Điều phối viên thêm tài xế, thêm xe, gán xe và phân công thủ công chuyến đang chờ. |
| Tổng quan | Trang điều phối hiển thị chuyến mới, chuyến đang chạy, tài xế rảnh và bận, doanh thu, tỷ lệ hủy và cảnh báo. |
| Quản lý đội xe | Điều phối viên cập nhật hồ sơ, giấy phép, lịch bảo dưỡng, ca làm, chấm công, đánh giá và vị trí được chia sẻ. |
| Tuyến và khách hàng | Điều phối viên lưu tuyến, điểm dừng, giờ chạy, giá tuyến, nhóm khách và mã ưu đãi. |
| Tài chính | Hệ thống tính cước, ghi nhận thanh toán, chi phí và hoa hồng. Điều phối viên ghi khoản đã trả cho tài xế. |

### 3. Kiến trúc

Hình dưới đây mô tả đường đi của yêu cầu và sự kiện.

```mermaid
flowchart LR
  P[Passenger Web] -->|REST| A[Trip API]
  O[Operations Web] -->|REST| A
  A --> D[(SQLite và outbox)]
  D --> A
  A -->|trip.match hoặc trip.status| R[RabbitMQ]
  R -->|ride.match| W[Matching Worker]
  W --> D
  R -->|ride.notifications| N[Notification Service]
  N -->|SignalR| P
  N -->|SignalR| O
```

Trip API phục vụ trang web và các điểm cuối REST. Matching Worker đọc hàng đợi ghép chuyến. Notification Service đọc hàng đợi trạng thái và phát cập nhật đến nhóm SignalR. Shared chứa mã truy cập SQLite, quy tắc dữ liệu, cấu hình bảo mật và kết nối RabbitMQ. Mỗi dịch vụ .NET có Dockerfile riêng, dùng mạng nội bộ của Compose để tìm RabbitMQ bằng tên dịch vụ.

SQLite giữ hành khách, tài khoản, tài xế, xe, chuyến và outbox. Outbox là bảng lưu tin nhắn cần gửi. API và Worker ghi thay đổi dữ liệu cùng tin nhắn trong một giao dịch SQLite. Publisher trong API đọc outbox, gửi tin bền vững và chỉ đánh dấu đã gửi khi RabbitMQ xác nhận.

Giá chuyến dùng giá tuyến nếu điểm đi và điểm đến trùng tuyến đã lưu. Các chuyến khác dùng giá mở cửa cộng quãng đường dự kiến nhân đơn giá. Khách VIP được giảm 5% và có thể dùng thêm một mã ưu đãi còn hiệu lực. Cước được chốt khi tạo chuyến. Quãng đường do người đặt nhập, hệ thống chưa tính đường đi trên bản đồ.

### 4. Thiết kế dữ liệu và quy tắc

Hành khách có mã và tên. Tài khoản lưu email, vai trò, trạng thái, mật khẩu đã băm và mã hành khách nếu là tài khoản hành khách. Tài xế có hồ sơ, thông tin giấy phép, trạng thái và xe được gán. Xe có biển số duy nhất, mẫu xe và số ghế. Chuyến liên kết hành khách với điểm đón, điểm đến, thời điểm tạo, trạng thái, tài xế và xe.

Các chuyển trạng thái được kiểm tra trong giao dịch. Requested có thể chuyển sang Cancelled hoặc được ghép thành Matched. Matched có thể chuyển sang InProgress hoặc Cancelled. InProgress có thể chuyển sang Completed hoặc Cancelled. Chuyến đã kết thúc không được mở lại bằng API đổi trạng thái.

Worker chỉ ghép chuyến còn Requested. Giao dịch ghi của SQLite ngăn hai lần xử lý đồng thời chọn cùng tài xế đang rảnh. Nếu một tin ghép được giao lại, Worker kiểm tra trạng thái hiện tại trước khi cập nhật. Khi tài xế hoặc xe sẵn sàng, hệ thống đưa các chuyến đang chờ vào hàng đợi để thử lại.

Tài xế cần có giấy phép còn hạn và xe đã gán để được ghép. Ca làm, điểm danh và phản hồi được lưu để điều phối viên tra cứu. Thống kê tài xế tính số chuyến hoàn tất, quãng đường, điểm đánh giá và hoa hồng trên các chuyến đã đối soát.

### 5. Giao tiếp giữa các thành phần

REST nhận yêu cầu đồng bộ của trình duyệt. Các điểm cuối bắt buộc gồm POST /trips, GET /trips/{id}, GET /users/{userId}/trips, PATCH /trips/{id}/status và GET /drivers/available. API trả lỗi khi dữ liệu không hợp lệ, người dùng thiếu quyền hoặc trạng thái không cho phép thay đổi.

RabbitMQ dùng exchange rides với routing key trip.match và trip.status. Hàng đợi ride.match dành cho Worker, còn ride.notifications dành cho Notification Service. Consumer xác nhận tin sau khi xử lý thành công. Tin sai định dạng bị loại bỏ và lỗi xử lý tạm thời được đưa lại hàng đợi sau một khoảng chờ.

SignalR dùng hub /hubs/trips. Sau khi đăng nhập, hành khách chỉ được tham gia nhóm theo mã hành khách của tài khoản. Điều phối viên tham gia nhóm điều phối. Khi nhận TripChanged, trình duyệt tải lại dữ liệu qua REST. Sau khi kết nối lại, trang cũng tải dữ liệu mới nhất để bù trạng thái có thể đã bỏ lỡ.

### 6. Xác thực và cấu hình

Mật khẩu được băm bằng PasswordHasher của ASP.NET Core. Cookie phiên có thuộc tính HttpOnly và SameSite Strict. Tài khoản hành khách được tạo qua trang đặt chuyến. Tài khoản điều phối cần mã mời. Tài khoản Admin ban đầu được tạo từ cấu hình môi trường. API kiểm tra quyền trên từng chuyến và hub kiểm tra quyền trước khi cho tham gia nhóm.

File .env.example cung cấp cấu hình mẫu cho máy học tập. File .env chứa cấu hình của máy và không nên đưa lên Git. API và Notification Service dùng chung khóa bảo vệ cookie trong volume dữ liệu. Khi triển khai ngoài máy học tập cần thay mật khẩu mẫu, dùng HTTPS và quản lý bí mật phù hợp.

### 7. Triển khai và trình bày

Mở PowerShell trong thư mục RideBooking, sao chép .env.example thành .env và chạy các lệnh trong README.md. Compose tạo RabbitMQ, Trip API, Matching Worker và Notification Service. Dữ liệu SQLite và hàng đợi nằm trong volume nên được giữ khi dừng bằng docker compose down.

Trang điều phối cung cấp biểu mẫu quản lý tuyến, khách hàng, mã ưu đãi, ca làm, phản hồi, lịch bảo dưỡng và khoản thanh toán. Bản đồ hiển thị vị trí gần nhất đã chia sẻ. Khi bật chia sẻ, trình duyệt xin quyền vị trí thiết bị và gửi tọa độ cho tài xế được chọn. Bản đồ dùng OpenStreetMap và cần kết nối Internet.

![Trang tổng quan điều phối](images/dashboard.png)

![Hành khách theo dõi chuyến](images/passenger.png)

Sau khi chuyến hoàn tất, điều phối viên ghi nhận thanh toán tiền mặt hoặc chuyển khoản. Báo cáo theo ngày lấy doanh thu đã đối soát, trừ chi phí đã nhập và hoa hồng theo tỷ lệ cấu hình. Khoản trả tài xế được ghi vào lịch sử đối soát. Hệ thống chưa kết nối cổng thanh toán.

Để trình bày, đăng ký hành khách trong một cửa sổ trình duyệt và đăng nhập điều phối trong cửa sổ ẩn danh. Tạo chuyến, quan sát tài xế và trạng thái Matched xuất hiện. Điều phối viên bắt đầu rồi hoàn tất chuyến. Mở log của các dịch vụ để theo dõi yêu cầu qua RabbitMQ và sự kiện qua SignalR.

### 8. Kiểm tra và đánh giá

SmokeRunner tạo dữ liệu riêng có mã ngẫu nhiên, gọi API với các phiên khác nhau và kết nối SignalR qua WebSocket. Công cụ kiểm tra phân quyền, tạo tài xế và xe, ghép chuyến, cập nhật trạng thái, thông báo và lịch sử. Chạy công cụ bằng lệnh trong README.md khi Compose đang hoạt động.

Kết quả chạy thực tế được ghi trong KET-QUA-KIEM-TRA.md. Các bước kiểm tra cần môi trường đang chạy và tạo thêm dữ liệu mẫu trong volume.

### 9. Khả năng phục hồi và giới hạn

Nếu RabbitMQ tạm dừng, API giữ tin trong outbox và thử kết nối lại. Worker và Notification Service thử kết nối lại broker. Tin có thể được giao nhiều lần sau sự cố, vì vậy Worker kiểm tra trạng thái chuyến trước khi ghép. Thông báo thời gian thực có thể lặp khi giao lại tin. Trang tải dữ liệu hiện tại từ API để hiển thị trạng thái cuối cùng.

SQLite và khóa cookie dùng volume chung trên một máy. Cách triển khai này phù hợp cho buổi thực hành. Khi mở rộng nhiều máy cần cơ sở dữ liệu có máy chủ, khóa tập trung, HTTPS và cơ chế quan sát, bảo mật phù hợp. Vị trí được nhập qua thiết bị đang mở trang điều phối. Hệ thống chưa tích hợp thiết bị GPS chuyên dụng, cổng thanh toán hay tối ưu tuyến đường.

### 10. Kết luận

Hệ thống minh họa một yêu cầu đặt chuyến được tiếp nhận qua REST, xử lý bởi Worker qua RabbitMQ và phản hồi qua SignalR. Việc tách các dịch vụ cho phép quan sát từng bước, thử tình huống gián đoạn và mở rộng quy tắc ghép tài xế sau này.

Tài liệu tham khảo của bài gồm đề tài 17 và Hướng dẫn chung cho bài tập lớn của học phần Phát triển ứng dụng phân tán. Mã nguồn, cấu hình và hướng dẫn chạy nằm trong thư mục RideBooking của repository.
