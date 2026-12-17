# Snapshot SQL Server công khai

`QuanLyKho_Current.bak` là bản sao lưu SQL Server 2025 của database được dựng lại từ một bản xuất logic đã ẩn danh. Bước dựng lại tạo tệp SQL và transaction log mới. Snapshot giữ cấu trúc, quan hệ, số dư kho và các chứng từ trong bản demo tại thời điểm đóng gói.

Tệp [manifest.json](manifest.json) chứa tên mặc định, SHA-256, Logical File Name dùng khi restore và số liệu kiểm tra. Chạy [Restore-CurrentDatabase.ps1](../../Restore-CurrentDatabase.ps1) với một tên database mới theo [hướng dẫn chạy demo](../../../README.md). Script kiểm tra checksum và thực hiện kiểm tra toàn vẹn khi restore.

Các tài khoản demo dùng đăng nhập nhanh trên loopback. Các hash xác thực ban đầu, thông tin liên hệ và dữ liệu định danh cá nhân đã được loại khỏi snapshot.
