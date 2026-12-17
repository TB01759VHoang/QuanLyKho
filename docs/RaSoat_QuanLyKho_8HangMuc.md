# Rà soát QuanLyKho theo 8 hạng mục

## 1. Kiến trúc và điểm kiểm soát

[Xem bản đồ kiến trúc và đề xuất theo phân hệ](KienTruc_QuanLyKho_20261216.html). Phạm vi đọc gồm các đường đi từ MVC đến giao dịch SQL của kho, mua hàng, cấp nội bộ, bán và giao, kiểm kê, chuyển kho, lô, trả hàng, đối soát và dashboard. Sửa lỗi ở thành phần đang sở hữu quy tắc. Khóa ghi sổ chung cùng thủ tục SQL là điểm giữ nhất quán cho tồn, sổ và hàng giữ.

## 2. Thuật ngữ nghiệp vụ

[GLOSSARY.md](../GLOSSARY.md) định nghĩa tồn theo vị trí, tồn đủ điều kiện xuất, khả dụng, các ngưỡng, hàng đã giữ và hàng theo đợt. Phân biệt *còn phải xuất* trên đơn bán, *còn phân giao* trên phiếu xuất và *khách đã nhận*.

## 3. Đối chiếu 81 tình huống

Đã so khớp mã giữa [danh sách gốc](TinhHuong_TheoVaiTro_20261214.csv) và [ma trận kiểm tra](NghiemThu_81_TinhHuong.md). Có 81 mã duy nhất, gồm 30 mức A, 44 mức B và 7 mức C. Một mã có thể có nhiều kiểm tra SQL, HTTP hoặc giao diện. KK04, KK05 và XK04 có bằng chứng riêng. Các hạn chế đã ghi trong ma trận vẫn được tính riêng khi đọc kết quả.

## 4. Chức năng trùng và thao tác khó hiểu

- Dùng tên **Soạn theo đợt** thống nhất giữa tiêu đề, đường dẫn công việc và các nút đi tắt. Giữ cụm “Xuất tự động theo đợt” làm từ khóa tìm nhanh.
- Các lối vào Soạn theo đợt dùng cùng một màn hình. Sổ đối soát và Lịch sử xử lý phục vụ hai việc khác nhau, lần lượt là đọc số dư đã ghi và theo dõi việc xử lý đang diễn ra.
- Chỉ rõ phạm vi của số việc cá nhân trên Tổng quan khi biểu đồ đang lọc một kho. Danh sách Công việc của tôi tổng hợp các kho được phép xử lý.
- Đơn mua dùng cùng một số còn cần đạt ở bảng và phần giải thích. Giữ số thiếu giao thực tế và lượng đã đóng ở hai mục riêng.

## 5. Quyền và bàn giao

Đối chiếu giao diện và quyền máy chủ theo kho, phòng ban và chuyến được phân. Lượt kiểm tra bao gồm người lập yêu cầu, người duyệt, kho, kinh doanh, kế toán, quản lý và tài xế. Trường hợp phân tài xế từ trang cũ sau khi địa chỉ thay đổi được thêm vào kiểm thử giao hàng. Đợt có khay đã lưu cần người được phép xác nhận hàng đã trả đúng ô khi hết giờ.

## 6. Mô phỏng

[Mở bản mô phỏng Soạn theo đợt](MoPhong_SoanTheoDot.html). Có ba quy tắc để so sánh theo cùng số liệu. Đổi tồn đủ điều kiện xuất, lượng đã giữ, số từng phiếu và điều kiện chờ đủ. Nút **Thử ca chờ đủ 6 và 4** mở ca đã sửa. Bản này minh họa một sản phẩm.

## 7. Kiểm thử hồi quy

- [RoleAcceptance](../tests/QuanLyKho.IntegrationTests/RoleAcceptance.cs) kiểm số còn cần đạt sau đóng đơn mua, chia theo tỷ lệ cho phiếu chỉ nhận đủ, khay hết hạn và ảnh chụp kiểm kê thiếu dòng tồn mới.
- [Delivery planning](../tests/acceptance/browser/delivery-planning.cjs) kiểm tạo, sửa, hủy, đồng thời, bàn giao và trường hợp phân tài xế khi phiên bản thông tin giao nhận đã cũ.
- Dùng [New-UpgradeQa](../tests/acceptance/New-UpgradeQa.ps1) để tạo bản sao có đánh dấu riêng. Áp dụng từng migration hai lượt và chạy CHECKDB trước khi dùng bản sao.

## 8. Lỗi đã xử lý và phạm vi nghiệp vụ

| Ca | Cách xử lý |
|---|---|
| XK08. Tồn 4, hai phiếu chỉ nhận đủ cần 6 và 4 | Loại yêu cầu không thể đủ khỏi lượt chia tỷ lệ trước. Phiếu cần 4 có thể nhận đủ. |
| QL06. Khay đã lưu quá hạn | Giữ lượng đã phân đến khi chủ đợt hoặc quản lý xác nhận trả đúng ô. Khay hết hạn đã được giải phóng trước ngày nâng cấp không được tự khôi phục. |
| MH05. Đã nhận đạt 85 trên 100, đóng 15 | Còn cần đạt 0. Phần chưa giao thực tế 10 và phần đã đóng 15 trình bày riêng. |
| KK02. Kho phát sinh dòng tồn mới sau lúc chụp | Cảnh báo dòng mới và chặn duyệt phiên toàn kho. Quy tắc SQL cũng kiểm tra tại bước ghi sổ. |
| GH06. Phân tài xế từ thông tin đã cũ | Yêu cầu mở lại sau khi dữ liệu đợt giao đổi. Chuyến lịch sử dùng cách điều phối cũ. |

Cấp nội bộ theo lô và hoàn giao hoặc điều chỉnh có hàng quản lý theo lô cần có nguồn lô và quy tắc duyệt tương ứng. Giữ điều kiện kích hoạt hiện tại. Báo cáo chưa đo thông lượng hay thời gian giữ khóa dưới tải thực tế. Mã số lượng hiện dùng số nguyên theo đơn vị cơ sở trên các form kho, nên lượng thập phân cần được quyết định đồng bộ với danh mục đơn vị trước khi mở rộng.

## Kết quả nghiệm thu cuối

| Phạm vi | Kết quả và bằng chứng |
|---|---|
| 81 tình huống | Đối chiếu 81 mã duy nhất giữa CSV gốc và ma trận. Có 30 mã mức A, 44 mã mức B và 7 mã mức C. |
| Nghiệp vụ và quyền | [259 kiểm tra SQL và HTTP đạt](../tests/acceptance/out/upgrade-ca05bc8546e94219ad769a107713064c/roles-final.log). Ca mới nhất kiểm tra chặn ghi điều chỉnh nếu có ô mới phát sinh tồn sau duyệt kiểm kê. |
| Quản lý lô | [8 kiểm tra thu hồi và điều kiện kích hoạt đạt](../tests/acceptance/out/upgrade-8df4e45af51d428d9d1a8904ee3131b8/roles-lots-final.log). [Bộ kiểm tra đơn vị về lô](../tests/acceptance/out/review59-lot-unit.log) đạt 581 kiểm tra, gồm T09 về loại lô hết hạn, cách ly hoặc chưa xác minh. |
| Dashboard | [10 tài khoản và 20 bố cục đạt](../tests/acceptance/out/upgrade-20affa295e5a463c9698c5c15ac4cfeb/dashboard-roles.cjs.log). Không có tràn ngang, lỗi trang hoặc vi phạm mà bộ quét axe báo trong các màn đã thử. Chạy trên phiên QA riêng để số lần đăng nhập của bộ giao hàng không ảnh hưởng. |
| Luồng trên trình duyệt | [Giao hàng](../tests/acceptance/out/upgrade-c52950a048744ba090df77efc72f7be8/delivery-planning.cjs.log) và [cấp nội bộ bốn vai trò](../tests/acceptance/out/upgrade-0d62e3e72d92416eaf41608446f3025d/role-workflows.cjs.log) đạt. |
| Hiển thị và mô phỏng | Impeccable không báo vấn đề ở các tệp giao diện thay đổi và hai báo cáo HTML. Đã thử ba cách phân bổ, gồm ca tồn 4, phiếu chờ đủ 6 và 4, ở 390 px và 1.440 px. |
| Bản demo | [Bản 52992](http://127.0.0.1:52992/) đã áp dụng 058 và 059, kiểm tra sẵn sàng đạt. Số sản phẩm và bút toán trước và sau cập nhật lần lượt là 20 và 37. |

## Skill cài cho dự án

Nguồn được chốt tại commit [0cf239c](https://github.com/mattpocock/skills/tree/0cf239c83ccd814b53e8d526dd7bef0e9a49aca3). Cài 12 thư mục tại `.agents/skills/`, gồm `domain-modeling`, `grill-with-docs`, `improve-codebase-architecture`, `tdd`, `prototype`, `code-review`, `diagnosing-bugs`, `codebase-design`, `to-tickets`, `setup-matt-pocock-skills`, `grilling` và `writing-for-agents`. Dự án dùng Markdown cục bộ để theo dõi công việc. Impeccable tiếp tục cung cấp quy tắc giao diện và kiểm tra hiển thị.
