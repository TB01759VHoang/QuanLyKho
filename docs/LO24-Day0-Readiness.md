# LO-24 — Hồ sơ readiness Day 0

**Ngày cập nhật:** 03/12/2026  
**Trạng thái:** Đang chuẩn bị; **0/5 ngày pilot**.  
**Quyết định hiện tại:** **NO-GO** cho vận hành/ghi tồn tại kho thật; **GO** cho tiếp tục chuẩn bị.

Hồ sơ này là biểu mẫu điều hành. Giá trị `CHỜ XÁC NHẬN` có nghĩa là chưa có bằng chứng được PO/chủ sở hữu xác nhận; không được tự thay bằng dữ liệu giả. Nhật ký thực tế chỉ bắt đầu sau quyết định Go có chữ ký.

## 1. Đầu vào cần chốt

| Nhóm | Giá trị cần ghi | Trạng thái | Người xác nhận | Bằng chứng |
| --- | --- | --- | --- | --- |
| Kho | Mã/tên kho và các khu vực/ô được phép | CHỜ XÁC NHẬN | PO + quản lý kho | |
| Hàng | SKU, đơn vị cơ sở, lô/hạn và lượng pilot cho từng SKU | CHỜ XÁC NHẬN | PO + quản lý kho | |
| Lịch | 5 ngày vận hành, giờ ca, ngày nghỉ và múi giờ của kho | CHỜ XÁC NHẬN | Quản lý kho | |
| Quy tắc hạn | Chính sách xuất/nhận vào ngày hết hạn, ngưỡng cảnh báo và hàng cách ly | CHỜ XÁC NHẬN | PO | |
| FIFO/FEFO | Quy tắc cho tồn đầu kỳ và ngoại lệ được phép | CHỜ XÁC NHẬN | PO | |
| Nhân sự | Mã nhân viên, người thao tác/kiểm đếm/duyệt/quan sát và phạm vi kho | CHỜ XÁC NHẬN | Quản lý kho + quản trị hệ thống | |
| Quyền dữ liệu | Server/catalog, principal vận hành, quyền tối thiểu và kiểm thử ACL | CHỜ XÁC NHẬN | DBA + quản trị hệ thống | |
| Thiết bị | Máy quét, máy in, loại barcode/nhãn, điểm thử và kết quả | CHỜ XÁC NHẬN | Quản lý kho | |
| Baseline | Kiểm đếm vật lý, Stock, giữ hàng, transit, tồn lô và ledger | CHỜ XÁC NHẬN | Hai người kiểm đếm + quản lý kho | |
| Khôi phục | Bản backup trước pilot, restore thử, người quyết định dừng/khôi phục | CHỜ XÁC NHẬN | DBA + quản lý kho | |
| Phát hành | Bản build, migration, feature gate, giám sát và hỗ trợ trong ca | CHỜ XÁC NHẬN | Chủ sản phẩm + kỹ thuật | |
| Nghiệm thu | Người chủ trì Go/No-Go, người xử lý incident và người ký kết quả | CHỜ XÁC NHẬN | PO | |

Không đưa mật khẩu, cookie, token hay bí mật truy cập vào tài liệu này. Khi cần tham chiếu tài khoản, chỉ dùng mã principal/nhân viên được phê duyệt.

## 2. Cổng Go/No-Go

| Cổng | Điều kiện để đánh dấu GO | Bằng chứng tối thiểu | Hiện tại |
| --- | --- | --- | --- |
| LO-23 | T01–T11 và hồi quy bốn Sprint được chạy trên đúng bản phát hành; lỗi được phân loại, không còn blocker | Báo cáo suite có phiên bản, kết quả từng ca và người nghiệm thu | NO-GO |
| Phạm vi | Kho, SKU/lô, khu vực và loại giao dịch được giới hạn rõ | Danh sách được PO/quản lý kho ký | NO-GO |
| Chính sách | Múi giờ kho, hạn dùng, FIFO/FEFO, cách ly và ngoại lệ được duyệt | Quyết định/chính sách có chủ sở hữu | NO-GO |
| Baseline | Tồn vật lý khớp hệ thống hoặc sai lệch có chứng từ xử lý được duyệt | Biên bản đối chiếu Stock/giữ/transit/lô/ledger | NO-GO |
| Role/ACL | Mỗi tài khoản chỉ thao tác đúng kho và vai trò | Ma trận quyền và kết quả thử tài khoản vận hành | NO-GO |
| Khôi phục | Có backup nhất quán và restore đã thử; người ra quyết định dừng đã biết quy trình | Mã backup, log restore, xác nhận DBA/quản lý kho | NO-GO |
| Thiết bị/đào tạo | Quét/in đúng mẫu và người tham gia đã được hướng dẫn | Phiếu thử thiết bị và danh sách tham dự | NO-GO |
| Phát hành | Mã phát hành, migration, gate, giám sát và hỗ trợ đã kiểm tra | Release checklist và người trực | NO-GO |
| Lịch/chữ ký | Lịch đủ 5 ngày và người có thẩm quyền ký Go | Lịch ca và phiếu Go/No-Go | NO-GO |

### Bằng chứng kỹ thuật hiện có (chỉ là hỗ trợ readiness)

- `tests/acceptance/out/20261202-073214/results.json`: `AutomaticCodeFlow`, `Concurrency`, `DatabaseRules`, `Integration` đều PASS trên `QuanLyKho_Integration_Acceptance`.
- `tests/acceptance/out/20261203-141613/results.json`: bốn nhóm acceptance tổng quát đều PASS trên QA database mới `QuanLyKho_Integration_LO23_20261203_Handover02`.
- `tests/acceptance/out/supplier-20261202-073358/browser.log`: browser supplier PASS trên database acceptance tích hợp.
- `tests/acceptance/out/sales-b-20261202-073551/results.json`: B-T01–B-T10; `warehouse-pilot.json`: bảy ca pilot kho được đánh dấu PASS trên database `QuanLyKho_Integration_SalesB_LO23_20261202_Run01`.
- `tests/acceptance/out/complete-20261202/final-verification.json`: build, kiểm logic chọn lọc, report và trả hàng trên các bản kiểm chứng riêng; cùng các giới hạn phạm vi được mô tả tại sổ tiến độ.

Các suite trên là kiểm chứng QA/tích hợp. Chúng **không thay thế** T01–T11 chính thức, hồi quy đủ bốn Sprint, xác nhận role SQL vận hành, thử thiết bị tại kho hay chữ ký PO. Không tính các ca QA này thành ngày pilot.

## 3. Kế hoạch đã chuẩn bị

Kịch bản năm ngày và đối soát được mô tả tại [LO24-Pilot-Runbook.md](LO24-Pilot-Runbook.md). Phạm vi từng ngày là đề xuất cho PO/kho xác nhận; trạng thái chưa quan sát không được ghi là PASS. Trước mỗi ca cần kiểm tài khoản, thời gian theo múi giờ kho, thiết bị, kết nối, backup và điều kiện dừng.

Bộ dữ liệu tham chiếu tổng hợp đã tạo tại [`tests/acceptance/lo24-synthetic/`](../tests/acceptance/lo24-synthetic/README.md), với kho/SKU/lô, baseline 80 đơn vị tốt, kế hoạch nhận/lấy/chuyển/kiểm đếm và đối soát kỳ vọng. Bộ dữ liệu có trạng thái `PLANNED_NOT_RUN`, ngày neo 02/12/2026 và **không** phải phạm vi hoặc chính sách pilot đã duyệt. Xem chi tiết trong [`scenario.json`](../tests/acceptance/lo24-synthetic/scenario.json).

## 4. Biểu mẫu kết luận Go/No-Go

**Kho/phạm vi:** CHỜ XÁC NHẬN  
**Bản phát hành:** CHỜ XÁC NHẬN  
**Ngày pilot dự kiến + múi giờ:** CHỜ XÁC NHẬN  
**Cổng còn No-Go / ngoại lệ được duyệt:** CHỜ XÁC NHẬN  
**Quyết định:** NO-GO hiện tại  
**PO:** ____________________  **Ngày:** __________  
**Quản lý kho:** ____________________  **Ngày:** __________  
**DBA/kỹ thuật:** ____________________  **Ngày:** __________

## 5. Nhật ký sự cố/ngoại lệ

| Incident ID | Thời điểm + múi giờ | Kho/SKU/lô | Mô tả và ảnh hưởng | Chứng từ/bằng chứng | Chủ xử lý | Kết quả/đối soát | Phê duyệt tiếp tục |
| --- | --- | --- | --- | --- | --- | --- | --- |
| | | | | | | | |
