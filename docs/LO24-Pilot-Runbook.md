# LO-24 — Kế hoạch thí điểm vận hành 5 ngày

**Trạng thái:** Day 0 đang chuẩn bị từ 02/12/2026; số ngày pilot thực tế = **0**. Readiness hiện tại là **NO-GO** vì phạm vi thực địa và một số cổng nghiệm thu chưa có bằng chứng/chữ ký. Chưa có kho/SKU, ngày, múi giờ, nhân sự/role, quy tắc nghiệp vụ, thiết bị hoặc người ký được xác nhận. Không điền số liệu giả vào nhật ký.

Hồ sơ điền thông tin và theo dõi cổng: [LO24-Day0-Readiness.md](LO24-Day0-Readiness.md). Bằng chứng hồi quy kỹ thuật được tổng hợp tại `tests/acceptance/out/lo24-readiness-20261202/readiness.json`.

## Việc Day 0 đã làm và bằng chứng hiện có

- Đã đối chiếu LO-23 theo sổ tiến độ và đọc lại các kết quả mới nhất. Bộ acceptance tổng quát đạt 4/4 nhóm trên `QuanLyKho_Integration_Acceptance`; browser supplier đạt; suite SalesB B-T01–B-T10 và bảy ca warehouse pilot được đánh dấu PASS trên database tích hợp riêng.
- Bằng chứng tổng hợp trước đó ghi build 0 lỗi/0 cảnh báo, 581 kiểm logic chọn lọc, report HTTP–SQL 3/3 và return HTTP–SQL/native post 18/18 trên các bản cô lập.
- Những kết quả trên hỗ trợ đánh giá sẵn sàng phần mềm nhưng **không xác nhận** ma trận LO-23 chính thức T01–T11, hồi quy đủ bốn Sprint, quyền SQL/warehouse trên tài khoản vận hành, thao tác thiết bị hoặc nghiệp vụ ở kho thật. Vì thế cổng LO-23 hiện vẫn No-Go.
- Đã chuẩn bị biểu mẫu xác nhận phạm vi, danh sách nhân sự/role, baseline tồn, thiết bị, incident và chữ ký. Các bảng ghi giao dịch thực tế vẫn để trống cho tới khi có pilot được duyệt.

## Điều kiện bắt đầu (Go/No-Go)

Chỉ đánh dấu Go khi mọi ô dưới đây có bằng chứng và chủ sở hữu phù hợp xác nhận:

| Cổng | Bằng chứng cần có | Trạng thái hiện tại |
| --- | --- | --- |
| LO-23 | T01–T11 và hồi quy bốn Sprint chạy trên đúng bản phát hành, mọi lỗi/blocker đã phân loại | No-Go: còn thiếu nghiệm thu ma trận chính thức và đủ bốn Sprint |
| Phạm vi pilot | Tên kho, danh sách SKU, đơn vị cơ sở, khu vực được phép và nhóm giao dịch pilot do PO/kho ký | Chưa chốt |
| Chính sách | Múi giờ từng kho, ngày hết hạn được phép, cách xử lý trong ngày hết hạn, FIFO cho tồn đầu kỳ và chính sách hàng lỗi | Chưa chốt |
| Baseline | Kiểm kê vật lý và đối chiếu Stock, giữ hàng, hàng đang chuyển, số dư lô/ledger; sai lệch được xử lý bằng chứng từ được duyệt | Chưa có baseline pilot |
| Database/role | Đúng server/catalog được chỉ định; principal, quyền tối thiểu, warehouse scope và tài khoản từng vai trò đã kiểm thử | Chưa xác nhận |
| Khôi phục | Backup nhất quán trước pilot và bằng chứng restore đã thử; quy trình dừng/khôi phục được quản lý kho và DBA xác nhận | Chưa có |
| Thiết bị/đào tạo | Máy quét, máy in, loại barcode/nhãn, khu vực thử; người thao tác và người quan sát đã được hướng dẫn | Chưa chốt |
| Cổng phần mềm | Bản phát hành đã duyệt; migration, feature gates, theo dõi lỗi và hỗ trợ trong ca được xác nhận; không dùng test principal thay tài khoản thật | Chưa nghiệm thu |
| Lịch | Năm ngày vận hành, giờ bắt đầu/kết thúc và người trực được xác nhận | Chưa xếp lịch |

**Quyết định hiện tại: NO-GO cho ghi sổ/pilot thực địa; GO cho công việc chuẩn bị Day 0.** Chỉ đổi sang GO vận hành sau khi mọi cổng có bằng chứng, chủ sở hữu và xác nhận theo hồ sơ readiness.

## Bộ dữ liệu diễn tập tổng hợp

Đã tạo [`scenario.json`](../tests/acceptance/lo24-synthetic/scenario.json) với mã thực thể `SYN-*`: 2 kho, 3 SKU, baseline **80 đơn vị tốt**, nhận **18 tốt + 2 cách ly**, xuất **12**, chuyển 6/nhận 4/còn transit 2, và kiểm kê lệch 1 đơn vị cần duyệt. Đối soát sau các giao dịch dự kiến là 83 đơn vị tốt tại kho + 2 transit + 2 cách ly. Đây là dữ liệu QA `PLANNED_NOT_RUN`, ngày được neo từ 02/12/2026; không phải tồn kho thật, không được nạp vào DB vận hành và không thể đổi trạng thái sang pilot nếu chưa có Go.

Nếu bất kỳ cổng nào là No-Go, pilot chưa bắt đầu. Không bỏ qua cổng bằng cách bật tracking hoặc đổi dữ liệu trực tiếp.

## Kế hoạch năm ngày

Các luồng trong bảng là đề xuất để PO/kho xác nhận, không phải kết quả đã chạy hay thay thế ma trận T01–T11.

| Ngày | Phạm vi quan sát | Đối soát trước khi kết thúc ngày |
| --- | --- | --- |
| 1 | Xác nhận tài khoản, kho/SKU/phạm vi; kiểm baseline; một quy trình nhận hàng đã duyệt nếu thuộc phạm vi | Số lượng nhận/đạt/lỗi, lô, vị trí và chứng từ gốc khớp; không có lệch Stock–lô |
| 2 | Nhận nhiều lô, hàng cách ly và tra cứu hạn theo chính sách đã ký | Mỗi lô truy được về nguồn; phần lỗi không trở thành tồn đạt; đối chiếu tồn và ledger |
| 3 | Lấy hàng theo FEFO/FIFO, giữ hàng, xác nhận nguồn và thiết bị quét/in nếu được duyệt | Nguồn/lô/ô/nhãn khớp; phần giữ và hàng chưa xuất không bị ảnh hưởng sai |
| 4 | Trả khách/NCC, chuyển kho và nhận từng phần nếu được duyệt trong phạm vi | Provenance lô, pending/nhận/mất, replay và tồn hai kho được đối soát |
| 5 | Kiểm kê hai lượt, báo cáo hạn/thẻ kho/vòng quay, chốt ngoại lệ và kiểm kê cuối kỳ | Stock, giữ, transit, số dư lô, ledger và danh sách lỗi cùng được quản lý kho ký |

PO có thể thay thứ tự theo nghiệp vụ, nhưng cần ghi rõ phạm vi từng ngày trước khi đồng hồ pilot bắt đầu. Nếu thiếu giao dịch của một luồng, đánh dấu “chưa quan sát”, không đánh dấu “đạt”.

## Nhật ký từng giao dịch

Mỗi giao dịch quan trọng ghi một dòng. Dùng mã nhân viên/chứng từ, không lưu mật khẩu, cookie hoặc token.

| Thời điểm + múi giờ | Ngày pilot | Kho/ô | Người thao tác + role | Luồng/chứng từ | SKU/lô | Số trước → biến động → số sau | Kết quả mong đợi/thực tế | Request ID | Replay/stale/thiết bị | Bằng chứng | Incident ID |
| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |
| | | | | | | | | | | | |

## Nhật ký cuối ngày và sự cố

| Ngày | Số chứng từ | Sai lệch Stock/lô/giữ/transit | Replay/stale/device/auth | Incident | Chủ xử lý + hạn | Quyết định tiếp tục/dừng | Chữ ký quản lý kho |
| --- | ---: | --- | --- | --- | --- | --- | --- |
| | | | | | | | |

Chỉ ghi sự kiện quan sát được và mã tham chiếu bằng chứng; không chép mật khẩu, cookie, token hoặc thông tin đăng nhập vào hồ sơ.

## Tiêu chí dừng ngay

Dừng ghi sổ trong phạm vi bị ảnh hưởng và báo quản lý kho/PO/DBA nếu có: lệch Stock với tổng lô; thiếu hoặc trùng bút toán; request replay làm đổi tồn lần hai; dùng nhầm kho/ô/SKU/lô; role truy cập ngoài phạm vi; ngày kho/chính sách hạn không khớp; giữ/transit thay đổi ngoài chứng từ; nhãn quét ra nội dung sai; lỗi không rõ kết quả sau khi gửi. Đối soát bằng giao diện/báo cáo và chứng từ hợp lệ; không sửa trực tiếp bảng SQL để “cho khớp”. Chỉ tiếp tục sau khi incident được chủ sở hữu xử lý và ký.

## Kết thúc LO-24

LO-24 chỉ đạt khi có năm ngày thực tế với lịch/nhân sự và bằng chứng đầy đủ, đối soát cuối kỳ được ký, mọi incident có trạng thái/kết quả, và không còn sai lệch tồn/ledger chưa giải quyết. PO nghiệm thu/bàn giao thuộc LO-25 và cần chữ ký riêng. Không quy đổi các log tự động hoặc database `QuanLyKho_Integration_Lots_*` thành ngày pilot.
