# Test theo vai trò — demo thương mại

Mở http://localhost:5164/. Các tài khoản admin, manager, operator, operator-b và sales dùng mật khẩu `123456`.

Mọi mã nội bộ tự cấp khi lưu, không gõ mã. Khi cần trao đổi giữa các phiên, ghi lại mã ở trang chi tiết.

| Tài khoản | Quyền/phạm vi |
|---|---|
| admin | Quản trị toàn bộ, tài khoản/vai trò và hai kho |
| manager | Nghiệp vụ, duyệt/chốt trong Hà Nội và Đà Nẵng; không vào quản trị |
| operator | Lập đơn mua, nhập/kiểm, lập xuất/giao/trả/đếm trong kho Hà Nội; không duyệt/chốt |
| operator-b | Cùng quyền chức năng, chỉ kho Đà Nẵng |
| sales | Lập đơn bán, tra tồn tại kho được cấp và theo dõi xuất giao |

Dùng hồ sơ trình duyệt riêng hoặc đăng xuất khi đổi tài khoản.

1. Admin vào sản phẩm, tạo một mặt hàng mới chỉ nhập tên/nhóm/đơn vị. Mã SP tự xuất hiện sau lưu. Thử sửa tên, mã vẫn giữ nguyên.
2. Nhân viên Hà Nội tạo đơn mua, chọn nhà cung cấp/kho/mặt hàng/số12/giá; lưu không nhập mã.
3. Manager mở đúng đơn mới, duyệt.
4. Nhân viên mở đơn, lập nhập12, chọn ô, lưu. Điền kiểm đạt12, lưu biên bản; nhân viên không có nút chốt.
5. Manager chốt nhập. Tồn tăng12, có mã ghi sổ.
6. Manager tạo/duyệt đơn bán10 cho khách. Nhân viên lập xuất3 từ ô có tồn; Manager chốt.
7. Nhân viên lập đợt giao3, gửi giao và đánh dấu đã giao. Tồn SKU mới còn9.
8. Nhân viên Đà Nẵng thử mở link chứng từ Hà Nội: bị403. Manager được xem cả hai.
9. Có thể thử khách trả1, chuyển2 Hà Nội→Đà Nẵng, trảNCC1, kiểm kê+3 theo các màn tương ứng; người có quyền duyệt/chốt thực hiện bước cuối.
10. Tạo nhiều phiếu và kiểm tra mã khác nhau, không cần nhập hoặc sửa mã ở form.

Bộ dữ liệu đã có phiếu mẫu từng loại để xem chi tiết. Thời điểm, mã và số dư của từng phiếu cần lấy từ bản demo đang mở, không dùng ID từ database kiểm thử cũ.

Script database/Setup-CommercialDemo.ps1 chuẩn bị demo; tests/acceptance/Set-DemoPassword.ps1 đặt lại bốn mật khẩu. Xem DuLieuMau_Va_MaTuSinh.md để biết quy tắc mã và kết quả xác minh.

