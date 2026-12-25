# Kết quả kiểm tra thực tế

Đã dựng hệ thống bằng Docker Compose trong project ridebooking-full. Trip API, Matching Worker và Notification Service đều chạy. RabbitMQ báo healthy. Các cổng thử nghiệm chỉ mở trên máy cục bộ.

Lệnh build .NET 10 và quá trình dựng ba image .NET hoàn tất. Lần build trên máy có cảnh báo NU1900 do không truy cập được nguồn kiểm tra lỗ hổng NuGet. Cảnh báo không làm thất bại bản build.

Kiểm tra Chrome đã tạo tài khoản hành khách, đăng nhập quản trị ở phiên riêng, kết nối SignalR, lưu tuyến và chi phí, đặt chuyến, bắt đầu và hoàn tất chuyến. Trình duyệt hành khách nhận các trạng thái Matched, InProgress và Completed. Hình trong báo cáo được chụp từ giao diện đang chạy với dữ liệu thử nghiệm.

SmokeRunner đã kiểm tra đăng ký, đăng nhập, phân quyền, tạo tài xế và xe, gán xe, ghép chuyến qua RabbitMQ, nhận sự kiện SignalR, lịch sử, chuyển trạng thái, hủy chuyến, cước, thanh toán và báo cáo. Kết quả kết thúc thành công.

Kiểm tra phục hồi đã tạm dừng RabbitMQ, Worker và Notification Service, tạo một chuyến ở trạng thái Requested rồi khởi động lại các dịch vụ. Worker ghép được chuyến sau khi broker hoạt động trở lại. Các dịch vụ đã được khởi động lại sau phép thử.

Các phép thử tạo thêm dữ liệu mẫu trong volume. Việc chia sẻ vị trí cần người dùng cho phép trình duyệt truy cập vị trí. Bản đồ cần Internet. Thanh toán được ghi nhận thủ công, quãng đường do người đặt nhập. Các tính năng này chưa kết nối thiết bị GPS chuyên dụng, cổng thanh toán hoặc dịch vụ tính đường đi.
