# 01 · Tổng quan kiến trúc

QuanLyKho là ứng dụng web dùng để quản lý hàng theo kho và vị trí. Người dùng có thể xử lý hàng nhập từ nhà cung cấp, cấp hàng cho phòng ban, xuất theo đơn bán, tra cứu số dư và kiểm kê. Một phiếu có thể đi qua nhiều bước trước khi ghi sổ. Ví dụ, kiểm hàng nhập ghi kết quả đạt/lỗi, còn chốt nhập mới làm tăng tồn. [Màn hình làm việc](../Views/Shared/_WorkNavigation.cshtml) · [Kiểm và chốt nhập](../Controllers/ImportsController.cs#L123) · [Thủ tục ghi sổ](../database/011_TransferTransit.sql#L193)

## Đọc theo mục đích

| Muốn hiểu | Tài liệu |
|---|---|
| Các bảng chính, khóa và quan hệ | [02 · Database cốt lõi](02_database_cot_loi.md) |
| Ai đăng nhập, ai thao tác được ở đâu | [03 · Tài khoản và phân quyền](03_tai_khoan_phan_quyen.md) |
| Đơn mua, nhận hàng, kiểm hàng, chốt nhập | [04 · Nhập kho](04_nhap_kho.md) |
| Phòng ban yêu cầu hàng, sửa và duyệt phiếu | [05 · Yêu cầu và duyệt](05_yeu_cau_va_duyet.md) |
| Xuất bán, cấp nội bộ và cấp theo đợt | [06 · Xuất kho](06_xuat_kho.md) |
| Tra cứu tồn, đếm thực tế và điều chỉnh | [07 · Tồn kho và kiểm kê](07_ton_kho_kiem_ke.md) |
| Các nghiệp vụ hỗ trợ | [08 · Các phân hệ khác](08_cac_phan_he_khac.md) |

## Công nghệ và trách nhiệm của từng lớp

| Thành phần | Vai trò | Bằng chứng |
|---|---|---|
| C# trên .NET 10 và ASP.NET Core MVC | Nhận HTTP, điều hướng, xác thực và dựng HTML | [QuanLyKho.csproj](../QuanLyKho.csproj#L3) · [Program.cs](../Program.cs#L15) |
| `Views/` và `wwwroot/` | Razor dựng trang và form. JavaScript hỗ trợ tương tác trên trình duyệt | [Form yêu cầu nội bộ](../Views/DepartmentRequests/Create.cshtml) · [Đăng ký tài nguyên tĩnh](../Program.cs#L121) |
| `Controllers/` | Action nhận tham số, kiểm quyền và biểu mẫu, gọi nghiệp vụ, trả trang hoặc chuyển hướng. Một số action truy cập EF Core trực tiếp | [Chi tiết phiếu xuất](../Controllers/ExportsController.cs#L90) · [Tra tồn](../Controllers/InventoryController.cs#L14) |
| `Models/` | Mô hình dữ liệu của phiếu, trạng thái khởi tạo và tham số cho màn hình | [Phiếu nhập](../Models/PurchaseRecords.cs#L81) · [Phiếu xuất](../Models/SalesRecords.cs#L54) |
| `Data/` và EF Core | Ánh xạ SQL Server qua `WarehouseDbContext`, tạo quyền phiên đăng nhập, xử lý nghiệp vụ nội bộ và gọi thủ tục ghi sổ | [DbContext](../Data/WarehouseDbContext.cs#L8) · [Quyền phiên đăng nhập](../Data/AccountAccess.cs#L12) · [StockPostingService](../Data/StockPostingService.cs#L8) |
| `database/` | Bản định nghĩa bảng, khóa, view, thủ tục, trigger và các script bổ sung nghiệp vụ | [Lược đồ nền](../database/WarehouseManagement_Detailed_Full.sql) · [Yêu cầu nội bộ](../database/028_DepartmentRequests.sql#L17) · [Giữ chỗ đợt soạn](../database/059_ProtectStagedBatches.sql#L15) |
| `docs/` và tài liệu ở gốc | Hướng dẫn vận hành, thuật ngữ, bàn giao và kiểm tra tĩnh | [GLOSSARY.md](../GLOSSARY.md) · [HANDOFF.md](../HANDOFF.md) · [KIEM_TRA.md](../KIEM_TRA.md) |

Phiên bản khai báo của `Microsoft.EntityFrameworkCore.SqlServer` là `10.0.0` và của `Microsoft.EntityFrameworkCore.Relational` là `10.0.14`. Chưa xác định phiên bản máy chủ SQL đang vận hành vì tài liệu dựa trên mã nguồn. [Khai báo package](../QuanLyKho.csproj#L17) · [Đăng ký SQL Server](../Program.cs#L15)

## Đường đi và các mốc nghiệp vụ

1. Trình duyệt gửi form đến MVC. `Program.cs` đăng ký xác thực cookie, policy phân quyền, chống giả mạo form và route mặc định. [Cấu hình MVC](../Program.cs#L16) · [Cookie và policy](../Program.cs#L43) · [Route](../Program.cs#L122)
2. Controller kiểm quyền thao tác và phạm vi kho hoặc phòng ban. Kết quả có thể là đọc dữ liệu, thay đổi trạng thái phiếu, đăng ký giữ hàng hoặc gọi thủ tục ghi sổ. [Phạm vi kho](../Data/Access.cs#L52) · [Duyệt nội bộ](../Data/DepartmentRequestService.cs#L203) · [Duyệt và giữ hàng bán](../Controllers/SalesReservations.cs#L30)
3. Khi chốt một chứng từ kho, lớp gọi thủ tục chuyển mã phiếu, người ghi và mã thao tác xuống SQL. SQL kiểm điều kiện, cập nhật số dư và ghi dấu thao tác trong giao dịch. Cấp nội bộ có thủ tục riêng ở cùng lớp cơ sở dữ liệu. [StockPostingService](../Data/StockPostingService.cs#L8) · [PostStockDocument](../database/011_TransferTransit.sql#L193) · [PostDepartmentIssue](../database/028_DepartmentRequests.sql#L81)
4. Màn hình tồn đọc số dư và dữ liệu giữ chỗ. Xem lịch sử chứng từ để hiểu vì sao số dư thay đổi. [Tồn hiện tại](../Controllers/InventoryController.cs#L14) · [Lịch sử](../Controllers/InventoryController.cs#L58)

## Điểm vào khi cần đọc thêm

- Bắt đầu ở `Program.cs` để biết cách đăng ký hệ thống, điểm kiểm tra `/health/live` và `/health/ready`. README hướng dẫn riêng cách chạy demo và cấu hình môi trường chính, với các lệnh `dotnet restore`, `dotnet build` và `dotnet run`. Tham khảo hồ sơ bàn giao khi xem lại kiểm thử cũ. [Hướng dẫn chạy](../README.md#L82) [Program.cs](../Program.cs#L91) · [Health checks](../Program.cs#L116) · [HANDOFF.md](../HANDOFF.md)
- Tìm route bằng tên controller và action ghi trong từng tài liệu. Với bảng dùng chung, đọc script tạo ở [02 · Database cốt lõi](02_database_cot_loi.md) rồi theo các script bổ sung được dẫn ở từng nghiệp vụ.
- Bộ tài liệu mô tả mã hiện có. Tình trạng triển khai, dữ liệu thực tế và các phép thử HTTP/SQL hiện hành chưa được xác minh. Các vấn đề đã biết được dẫn tới [KIEM_TRA.md](../KIEM_TRA.md) để tách kết quả đọc mã khỏi kết quả vận hành.
