# Quản lý kho

Ứng dụng ASP.NET Core MVC và SQL Server cho các luồng mua và nhập kho, yêu cầu cấp vật tư nội bộ, duyệt hai cấp, xuất bán, giao hàng, tồn kho và kiểm kê.

## Chạy demo với cơ sở dữ liệu đi kèm

Cần .NET 10 SDK, SQL Server 2025 và lệnh `sqlcmd`. Mở PowerShell tại thư mục chứa `QuanLyKho.csproj`.

```powershell
dotnet restore .\QuanLyKho.csproj
dotnet build .\QuanLyKho.csproj -c Release --no-restore

$server = '.\SQLEXPRESS'
$demoDb = 'QuanLyKho_Integration_PublicDemo'
.\database\Restore-CurrentDatabase.ps1 -Server $server -Database $demoDb
.\tests\acceptance\Start-DepartmentDemo.ps1 -Server $server -Database $demoDb -Port 53012 -Configuration Release
```

Mở [demo cục bộ](http://127.0.0.1:53012/Account/Login) và chọn **Đăng nhập nhanh**. Khi mở lại cơ sở dữ liệu đã tạo, chỉ chạy lệnh `Start-DepartmentDemo.ps1`. Script restore dừng nếu database đích đã tồn tại.

| Vai trò | Tài khoản demo |
|---|---|
| Mua hàng | `demo.mua` |
| Quản lý kho | `demo.quanlykho` |
| Nhân viên kho | `demo.kho` |
| Nhân viên phòng ban | `demo.nhanvien` |
| Trưởng phòng | `demo.truongphong` |

Database public là snapshot logic của bản demo cục bộ tại thời điểm đóng gói. Bản này giữ sản phẩm, số dư, bút toán và phiếu nghiệp vụ. Tên người, thông tin liên hệ, nội dung ghi chú và thông tin xác thực đã được thay thế hoặc lược bỏ. Các tài khoản trong snapshot dùng **Đăng nhập nhanh** ở chế độ Development trên loopback. Khi triển khai một môi trường dùng thật, cấu hình kết nối và cấp tài khoản mới bằng cơ chế quản trị.

## Tài liệu

- [Kiến trúc và các phân hệ](BAO_CAO_CHI_TIET/01_tong_quan_kien_truc.md)
- [Database cốt lõi và ERD](BAO_CAO_CHI_TIET/02_database_cot_loi.md)
- [Nhập kho](BAO_CAO_CHI_TIET/04_nhap_kho.md)
- [Yêu cầu nội bộ và duyệt](BAO_CAO_CHI_TIET/05_yeu_cau_va_duyet.md)
- [Xuất kho và soạn theo đợt](BAO_CAO_CHI_TIET/06_xuat_kho.md)
- [Tồn kho và kiểm kê](BAO_CAO_CHI_TIET/07_ton_kho_kiem_ke.md)
- [Thông tin bản sao dữ liệu](database/snapshots/current/README.md)
