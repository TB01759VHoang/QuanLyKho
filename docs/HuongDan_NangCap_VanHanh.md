# Nâng cấp vận hành QuanLyKho

Bản hướng dẫn nghiệm thu trên cơ sở thử ngày 25/11/2026. Mở web demo tại http://127.0.0.1:5164, dùng mật khẩu demo `123456`. Các tài khoản dùng trong kiểm tra gồm `admin`, `manager`, `operator`, `operator-b` và `sales`. Phạm vi thực tế của mỗi tài khoản được cấu hình trong quản trị.

## Sprint 1. Giữ tồn theo kho và kiểm đếm lại

1. `admin` mở **Cài đặt vận hành**. Chọn kho thử, đặt **Giữ hàng khi duyệt** và bật **Yêu cầu đếm lại**. Có thể để kho còn lại ở chế độ tham khảo.
2. `sales` lập đơn bán ở kho thử. `manager` duyệt đơn để giữ hàng. So sánh tồn hiện có, số đang giữ và số có thể bán. Hủy phần chưa xuất theo thỏa thuận với khách sẽ giải phóng lượng giữ còn lại.
3. `operator` tạo phiên **Kiểm kê** và lưu số thực. Phiên của kho bật đếm lại áp dụng ngưỡng thử từ 2 đơn vị, từ 2% hoặc khi chênh lệch làm tồn thực thấp hơn lượng đã giữ.
4. Một người có quyền đếm cùng kho dùng tài khoản khác để lưu lần đếm thứ hai. Người duyệt có quyền duyệt kiểm kê và phải khác những người đếm trên các dòng cần đếm lại. Phiên có tồn biến động cần lập lại để lấy số chụp mới.
5. Nếu tồn thực 96 và đang giữ 97, màn kiểm kê báo thiếu 1. Quản lý mở **Đơn bán cần xử lý**, nhận xử lý, mở đơn liên quan và ghi kết quả. Duyệt đơn bán mới cho SKU bị chặn khi còn xung đột.
6. Chế độ **Tạm dừng duyệt đơn mới** cho phép xử lý lượng giữ đã mở. Khi vô hiệu giữ tồn, hệ thống yêu cầu kho đã xử lý hết lượng giữ còn lại.

## Sprint 2. Bật đa đơn vị tính và thiết lập từng SKU

1. `admin` mở **Cài đặt vận hành**, bật **Đa đơn vị tính** rồi lưu. Bản cài mới bắt đầu ở chế độ tắt.
2. `manager` mở **Sản phẩm**, chọn sản phẩm và vào **Đơn vị và quy đổi**. Ví dụ, đơn vị cơ sở là tệp 400 tờ. Thêm đơn vị thùng, nhập **5 tệp cho 1 thùng**, chọn nghiệp vụ mua và bán, nhập giá bán **450.000 đ/thùng**.
3. Trên đơn mua, chọn thùng, nhập 2 thùng và giá nhập thỏa thuận theo thùng. Phiếu nhập nhận 2 thùng ghi tăng 10 tệp. Màn kiểm hàng dùng số lượng cơ sở.
4. Với giá niêm yết 100.000 đ/tệp, bán và xuất 3 tệp sẽ cho phiếu tính tiền **300.000 đ**. Phiếu đã lập lưu nhãn đơn vị, hệ số và đơn giá. Khi tắt chế độ, đơn mới chỉ có đơn vị cơ sở và chứng từ đã lập vẫn xử lý theo quy đổi đã lưu.
5. Khi phần hàng còn thiếu sau kiểm chất lượng không biểu diễn chính xác bằng đơn vị mua với hai chữ số thập phân, phiếu nhập đợt bù nhận bằng đơn vị cơ sở.

## Sprint 3. Nhận phần đạt và theo dõi hàng lỗi

1. `manager` duyệt đơn mua 100 và lập phiếu nhập. `operator` kiểm thực tế, nhập 96 đạt, 4 lỗi và chọn ô cách ly của kho nhận.
2. `manager` ghi sổ. Tồn thường tăng 96, tồn cách ly tăng 4. Tại **Đơn mua**, kiểm tra còn 4 đơn vị chờ nhận đạt. Phiếu nhập hiển thị số lỗi, ô cách ly và số đã trả.
3. Dùng **Trả nhà cung cấp từ phiếu này** để trả đúng phần lỗi còn lại từ ô cách ly đã ghi. Quản lý chốt phiếu trả.
4. Mở đơn mua gốc và lập phiếu nhập bù 4. Kiểm đạt, ghi sổ và đối chiếu tổng 100 đạt. Màn nhà cung cấp tính giá trị khoản nhập đã ghi sổ theo số đạt.

## Sprint 4. Chuyển kho hai bước

1. `manager` có quyền cả hai kho lập phiếu chuyển 10 đơn vị. `operator` ở kho nguồn mở chi tiết và chọn **Xác nhận xuất kho nguồn**.
2. Tồn nguồn giảm 10. Danh sách **Chuyển kho** với bộ lọc **Đang vận chuyển** hiển thị 10 còn trên đường. Tồn đích chưa tăng.
3. `operator-b` ở kho đích nhập thực nhận 9 và ghi chú thiếu 1. Tồn đích tăng 9. Phiếu chuyển lưu người xác nhận, thời điểm và lý do. Gửi lại cùng mã yêu cầu giữ nguyên số dư.
4. Nhận tiếp 1 khi hàng tới. Quản lý được cấp cả hai kho có thể xác nhận số thực tế thất lạc kèm lý do. Số thất lạc không cộng vào tồn kho đích.
5. Đối chiếu từng lần nhận trong **Lịch sử biến động** tại kho đích. Với chuyển giữa hai ô trong cùng kho, quản lý ghi sổ trong một thao tác.

## Chạy lại bộ nghiệm thu

Chạy từ thư mục dự án sau khi build. Đặt tên cơ sở thử mới có tiền tố `QuanLyKho_Integration_SalesB_`. Bộ chạy tạo dữ liệu thử riêng, chạy hồi quy bán hàng rồi đến từng Sprint. Các lần chạy lưu bằng chứng dưới `tests/acceptance/out`.

```powershell
dotnet build QuanLyKho.sln -m:1
.\tests\acceptance\Run-SalesWorkspace.ps1 -Database QuanLyKho_Integration_SalesB_Upgrade_Test -PlaywrightModule '<thư mục playwright>' -OperatingUpgrade
```

Cài mới hoặc nâng cấp theo thứ tự migration trong README. Nếu dùng cơ sở dữ liệu hiện có, chọn đúng cơ sở thử trước khi chạy.

## Kết quả ngày 25/11/2026

| Sprint | Đã xác minh trên cơ sở thử |
| --- | --- |
| 1 | 7 ca giữ tồn theo kho, đếm lần hai, tách người duyệt, theo dõi xử lý thiếu và chặn số chụp cũ. Hồi quy xác minh hai lượt duyệt đồng thời, xuất và hủy từng phần, chặn các nghiệp vụ làm tồn thấp hơn lượng giữ. |
| 2 | DV01–DV04 qua. Bật và tắt công tắc, quy đổi khi mua và nhập, tính tiền bán, giữ dữ liệu của đơn đã lưu. |
| 3 | QC01–QC03 qua. Ghi 96 đạt và 4 cách ly, trả đúng 4 lỗi, nhận bù về đủ 100. |
| 4 | CK01–CK04 qua. Hai kho xác nhận riêng, theo dõi phần thiếu, kiểm tra gửi lại và ghi xử lý thất lạc. |

Xem [kết quả hồi quy](../tests/acceptance/out/sales-b-20261125-062542/results.json) và các log từng Sprint trong [thư mục bằng chứng](../tests/acceptance/out/sales-b-20261125-062542). Build solution có 0 lỗi và 0 cảnh báo. Tám bài kiểm tra tích hợp đều qua. Đối chiếu sổ kho với số dư và SQL DBCC đều qua trên hai cơ sở thử và demo, mỗi cơ sở có 66 bảng và 163 khóa ngoại. Bản demo đã khởi động lại và kiểm tra đăng nhập cùng bảy màn ở chiều rộng 1440 px.

Đã cập nhật PB-31, PB-32, PB-36 và bổ sung kết quả Sprint 2, Sprint 3. PO sẽ nghiệm thu với dữ liệu vận hành. [Trello Quản lý kho thương mại](https://trello.com/b/l4EndpIc).

## Theo dõi khi đưa vào vận hành

Trong năm ngày làm việc đầu, quản lý kho ghi số đơn thiếu hàng ở bước xuất, số phiên cần đếm lại, số đơn giữ quá hạn và số hàng còn trên đường qua ca. PO xem các số liệu trước khi mở rộng sang kho tiếp theo.

