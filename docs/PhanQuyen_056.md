# Phân quyền và bàn giao công việc ngày 16/12/2026

[Mở bản thử tại máy này](http://127.0.0.1:52992/) và chọn **Đăng nhập nhanh**. Dùng biểu tượng hai người ở đầu trang để chuyển tài khoản. Dữ liệu mẫu nằm trong một cơ sở SQL thử nghiệm mới. Bản trước vẫn ở cổng 52989.

## Dùng thử ngay

1. Đăng nhập `trang.ketoan`, mở [Duyệt nhiều phiếu](http://127.0.0.1:52992/Work/Review). Xem mục đích, mã và lượng hàng. Ban đầu phiếu 8 và 9 có thể duyệt cùng lúc. Phiếu 10 thiếu mực in cần xem riêng. Thử yêu cầu sửa và chuyển lại `linh.ketoan` để sửa trên chính phiếu 10.
2. Sau khi duyệt cấp phòng, đăng nhập `manager` để duyệt cấp kho rồi `operator` để [soạn theo đợt](http://127.0.0.1:52992/DepartmentBatches). Duyệt chưa làm giảm tồn. Nhận soạn giữ hàng 30 phút. Chỉ xác nhận xuất khi đã lấy đúng số thực tế.
3. Vào [Ủy quyền duyệt](http://127.0.0.1:52992/Work/Delegations) bằng `trang.ketoan`, giao cho `mai.ketoan` rồi thử thu hồi. Có thể chọn ngày bắt đầu trong vòng một năm và thời hạn 1 đến 30 ngày. Khi chọn hôm nay quyền bắt đầu ngay. Khi chọn ngày khác quyền bắt đầu lúc 0 giờ Việt Nam. Người nhận có thể xem xét phiếu đang chờ cấp phòng trong phạm vi được giao. Người này không được tự duyệt hoặc chuyển tiếp quyền chỉ nhờ ủy quyền.
4. Đăng nhập `demo.mua` để xem [đề xuất bổ sung mực in](http://127.0.0.1:52992/Work#ticket-1) từ `operator`. Đối chiếu nhu cầu và nguồn hàng, lưu trả lời. Mở lại công việc của người gửi để xem kết quả. Muốn đặt hàng cần lập đơn mua.
5. Dùng `demo.doisoat` mở [Thu chi hoàn tiền](http://127.0.0.1:52992/Work/Finance). Có 150.000 đ chờ chi cho khách và 68.000 đ chờ thu từ nhà cung cấp. Kiểm tra mã giao dịch trước khi xác nhận. Có thể lọc trạng thái và xuất bảng Excel. Không chuyển tiền thực qua ứng dụng.
6. Mở [Sổ kho](http://127.0.0.1:52992/Books), mở một mã ghi sổ và chọn báo sai lệch. Đăng nhập `manager` để kiểm tra và phản hồi. Phản hồi không tự tạo điều chỉnh. Giá trị tồn chỉ hiện khi phương pháp định giá đã được xác nhận độc lập.
7. Dùng `admin` xem [lịch sử quyền](http://127.0.0.1:52992/Work/History). Để thử thiếu người duyệt, đăng nhập `bao.kythuat` và gửi một yêu cầu ở kho Hà Nội khi phòng chỉ có một người duyệt. Phiếu được giữ ở nháp. Quản trị viên xem thông báo và giao người duyệt thay. Người lập gửi lại sau khi đủ người.

## Đối chiếu 15 hạng mục

| Mục | Kết quả trên bản thử |
| --- | --- |
| 01 | Đã rà 34 quyền gốc, thêm 4 quyền tách biệt. Xem [ma trận hiện tại](MaTran_Quyen_20261216.csv). |
| 02 | Nhân viên kho còn 14 quyền trực tiếp sau khi bỏ 4 quyền và thêm đề xuất bổ sung. |
| 03 | Kho không được xem giá mua, giá bán, quản lý danh mục hay lập đơn mua. Vẫn kiểm nhận, lập phiếu, soạn và cấp nội bộ. |
| 04 | Kế toán kho có 8 quyền trực tiếp. Xem giá và chứng từ trong kho được cấp, đọc sổ, xem định giá có điều kiện, báo lệch và xuất Excel hoàn tiền. |
| 05 | Quyền ghi khoản hoàn, xác nhận và xác nhận từ hạn mức độc lập với chốt hàng trả. Người lập không tự xác nhận. |
| 06 | Trưởng phòng và quản trị viên được phân công có thời hạn và thu hồi. |
| 07 | Hệ thống ưu tiên người đã nhận xem xét còn hiệu lực, tiếp đến người được ủy quyền hợp lệ, sau đó đến người đủ điều kiện theo mã tài khoản. Loại người lập và người phụ trách phiếu. |
| 08 | Phiếu chưa đủ người duyệt độc lập có cảnh báo. Người lập và quản trị viên thấy việc cần xử lý. Không tự duyệt khi quá hạn. |
| 09 | Kho gửi đề xuất cho mua hàng. Chặn đề xuất trùng đang chờ cho cùng sản phẩm tại cùng kho. |
| 10 | Duyệt từng vòng nội bộ, tối đa 30 phiếu mỗi lượt. Kiểm tra lại quyền, phiên bản, người được giao và ngoại lệ trước mỗi quyết định. Ghi riêng từng phiếu hợp lệ. Đơn mua, đơn bán và chốt kho vẫn xử lý từng chứng từ. |
| 11 | [Công việc của tôi](http://127.0.0.1:52992/Work) tập hợp việc theo quyền và phạm vi phân công. Tài xế chuyên trách tiếp tục vào chuyến của mình. |
| 12 | Thông báo nằm trong ứng dụng, cập nhật khi tải trang. Người gửi xem phản hồi ở phần đề xuất. Không gửi email hay tin nhắn ra ngoài. |
| 13 | Hiện tuổi việc, nhắc quá giờ và đưa ngoại lệ lên đầu. Phiếu duyệt tính từ sự kiện chuyển vòng, công việc kho tính theo ngày chứng từ, đề xuất tính từ lúc tạo. |
| 14 | Lưu quyền trước và sau mỗi lần sửa, người thao tác, thay đổi phạm vi tài khoản, người ủy quyền và thời gian thu hồi. |
| 15 | Kiểm thử trên cơ sở riêng bằng SQL Express, ASP.NET Core và Edge. Có kiểm tra tài khoản kiêm nhiệm, người nhận ủy quyền và giới hạn theo kho. |

## Vận hành

- SQL [056_RoleWork.sql](../database/056_RoleWork.sql) chạy sau 055, cập nhật quyền của các vai trò mẫu đang có. Tên lưu trong cơ sở của Kế toán kho vẫn là Kế toán đối soát để tương thích dữ liệu cũ. Quyền thực tế của tài khoản kiêm nhiệm là hợp quyền từ tất cả vai trò, kèm điều kiện nghiệp vụ. Bản thử có 24 tài khoản, 9 vai trò và 38 mã quyền. Admin dùng cơ chế quyền chung.
- Cấu hình `Work:ReminderHours` mặc định 24 giờ, cho phép 1 đến 720 giờ. Đây là ngưỡng nhắc việc. Với `Returns:SecondReviewFrom` dương, số tiền từ ngưỡng VND đó cần thêm quyền `REFUND_HIGH_CONFIRM`. Mặc định chưa đặt hạn mức. Mọi khoản vẫn cần người xác nhận khác người lập.
- Để nâng cấp dữ liệu thực, sao lưu và thử trên bản sao, rà các vai trò tùy chỉnh cần quyền mới, sau đó mới áp dụng vào môi trường vận hành. Không dùng đăng nhập nhanh trên mạng công cộng.

## Bằng chứng kiểm tra

- [Hồi quy vai trò](../tests/acceptance/Invoke-RoleChecks.ps1) đạt 252/252. Bài định giá kiểm tra quyền mới của kế toán và vẫn yêu cầu phê duyệt phương pháp.
- [Luồng công việc](../tests/acceptance/browser/workdesk.cjs) đạt 14 bố cục. Đã kiểm tra duyệt cùng lúc 2 phiếu, bỏ qua phiếu thiếu, thu hồi ngay, lịch tương lai, giữ nháp, quyền kế toán, xử lý trùng, phản hồi mua hàng và lịch sử quyền.
- [Tổng quan](../tests/acceptance/browser/dashboard-roles.cjs) đạt 20 bố cục trên 10 tài khoản. [Menu và luồng chính](../tests/acceptance/browser/ux-workflows.cjs) kiểm tra 9 vai trò và 10 bố cục. [Trả hàng](../tests/acceptance/browser/return-followup.cjs) đạt 8 bố cục với xác nhận độc lập cả hai chiều.
- Kiểm tra ở chiều rộng 390 và 1.366 px bằng Edge tự động và axe. Chưa khảo sát người dùng thật hay thử trên thiết bị vật lý. Các bộ tạo chứng từ chạy trên cơ sở QA riêng, có đánh dấu phiên. Giãn các đợt đăng nhập để tuân thủ giới hạn 10 lần mỗi phút.
