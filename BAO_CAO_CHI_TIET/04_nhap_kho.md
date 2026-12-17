# 04 · Nhập kho

## Chức năng và người dùng

Bộ phận mua hàng tạo và duyệt đơn mua theo quyền. Nhân viên kho lập phiếu nhận từ đơn đã duyệt, người kiểm hàng tách lượng đạt/lỗi và người có quyền ghi sổ chốt phiếu. Khi kiểm xong nhưng chưa chốt, lượng đó vẫn là hàng chờ xử lý. [Đơn mua](../Controllers/PurchasesController.cs#L130) · [Lập phiếu nhập](../Controllers/ImportsController.cs#L15) · [Kiểm và chốt nhập](../Controllers/ImportsController.cs#L123)

## Màn hình, thao tác và đường đi

| Màn hình | Các bước của người dùng | View → Controller → Service → SQL |
|---|---|---|
| Danh sách và chi tiết đơn mua | 1. Lọc đơn theo kho/trạng thái. 2. Mở đơn. 3. Xem lượng đã nhận và lượng còn; mở lập phiếu nhập khi được phép | [Chi tiết đơn mua](../Views/Purchases/Details.cshtml#L41) → [PurchasesController.Index / Details](../Controllers/PurchasesController.cs#L14) → EF và [ReceivingProgress](../Data/ReceivingProgress.cs#L9) → [PurchaseProgress](../database/037_Dock.sql#L30) |
| Tạo và duyệt đơn mua | 1. Lập đơn, chọn kho, nhà cung cấp và các dòng sản phẩm. 2. Lưu đơn. 3. Người có quyền mở chi tiết và duyệt bản đang xem | [Form đơn mua](../Views/Purchases/Create.cshtml) · [Chi tiết](../Views/Purchases/Details.cshtml) → [PurchasesController.Create](../Controllers/PurchasesController.cs#L130) và [Approve](../Controllers/PurchasesController.cs#L213) → EF ghi `PurchaseOrders` và `PurchaseOrderDetails` |
| Lập phiếu nhập | 1. Chọn đơn nguồn từ màn hình đơn mua. 2. Chọn dòng, số lượng nhận và ô. 3. Lưu để đưa vào hàng chờ kiểm | [Imports/Create.cshtml](../Views/Imports/Create.cshtml#L8) → [ImportsController.Create GET/POST](../Controllers/ImportsController.cs#L15) → controller đọc tiến độ dưới khóa và lưu EF → `ImportReceipts`, `ImportDetails`. [Tính lượng có thể lập](../Controllers/ImportsController.cs#L52) |
| Hàng chờ kiểm và phân công | 1. Mở danh sách nhập. 2. Chọn phiếu đang chờ hoặc dùng chức năng phân công khi có quyền. 3. Mở chi tiết phiếu | [Imports/Index.cshtml](../Views/Imports/Index.cshtml#L11) → [InspectionQueue](../Controllers/InspectionQueue.cs#L50) → EF đọc hàng chờ, ưu tiên và liên kết; lưu phân công. [Ghi phân công](../Controllers/InspectionQueue.cs#L74) |
| Ô nhận và kiểm hàng | 1. Mở phiếu. 2. Tách ô khi cần. 3. Nhập lượng đạt/lỗi và ô cách ly phù hợp nếu yêu cầu. 4. Lưu biên bản | [Form tách ô và kiểm hàng](../Views/Imports/Details.cshtml#L43) → [InspectionQueue](../Controllers/InspectionQueue.cs#L12) hoặc [ImportsController.Inspect](../Controllers/ImportsController.cs#L123) → EF ghi `ImportChecks` và `ImportCheckDetails` |
| Sửa hoặc hủy trước khi chốt | 1. Chọn Sửa/Hủy khi action và trạng thái cho phép. 2. Nếu sửa, nhập lại các dòng hợp lệ và lưu. 3. Nếu hủy, xác nhận trên form | [Chi tiết nhập](../Views/Imports/Details.cshtml) → [ImportsDrafts.Edit](../Controllers/ImportsDrafts.cs#L35) hoặc [Cancel](../Controllers/ImportsDrafts.cs#L85) → EF cập nhật phiếu/dòng trong giao dịch |
| Chốt và tra lại | 1. Mở chi tiết và đối chiếu biên bản. 2. Xác nhận đã rà soát. 3. Chốt nhập. 4. Kiểm tra trạng thái và số dư | [Form chốt](../Views/Imports/Details.cshtml#L82) → [ImportsController.Post](../Controllers/ImportsController.cs#L192) → [StockPostingService.PostAsync](../Data/StockPostingService.cs#L8) → [PostStockDocument](../database/011_TransferTransit.sql#L193) và trigger [ReviewImportBeforePost](../database/037_Dock.sql#L19) |

Nếu tính năng lô được bật, từ chi tiết có đường dẫn phân bổ hàng nhập theo lô sau khi có biên bản. Hướng dẫn trên đây theo luồng nhập thông thường. [Nút phân bổ lô](../Views/Imports/Details.cshtml#L11) · [Pilot lô](../docs/LO24-Pilot-Runbook.md)

## Bảng đọc, ghi và trạng thái

| Giai đoạn | Đọc | Ghi |
|---|---|---|
| Đơn mua và lập phiếu | `PurchaseOrders`, `PurchaseOrderDetails`, `PurchaseProgress`, danh mục sản phẩm và vị trí | `ImportReceipts` và `ImportDetails` khi lập; phân hệ mua ghi đơn mua. [Create](../Controllers/ImportsController.cs#L28) · [PurchaseProgress](../database/037_Dock.sql#L30) |
| Kiểm hàng | Phiếu, dòng nhận, ô kho, kết quả đã có | `ImportChecks`, `ImportCheckDetails`; luồng phân công sử dụng `ReceiptAssignments`. [Inspect](../Controllers/ImportsController.cs#L123) · [InspectionQueue](../Controllers/InspectionQueue.cs#L74) |
| Chốt | Dòng nhận, biên bản, đơn mua và vị trí | `ReceivingReviews`, `Stock`, `StockPostings` và trạng thái phiếu nhập. Tiến độ đơn nguồn được tính từ số đã nhận. [Post](../Controllers/ImportsController.cs#L192) · [Ghi sổ](../database/011_TransferTransit.sql#L497) · [Tiến độ đơn](../Data/ReceivingProgress.cs#L28) |

- Đơn mua mới ở `NEW` và chuyển `APPROVED` khi duyệt. Màn hình tiếp nhận tính nhãn `PARTIAL`, `COMPLETED` hoặc `CLOSED` từ số lượng đã nhận và phần thiếu đã đóng. Đơn hủy hiển thị `CANCELLED`. [Duyệt đơn](../Controllers/PurchasesController.cs#L213) · [Cách tính tiến độ](../Data/ReceivingProgress.cs#L28)
- Phiếu tạo từ MVC đi vào `CHECKING`. `PASS`, `PARTIAL` và `FAIL` là kết quả biên bản kiểm. Kết quả kiểm và các ô nhận là dữ liệu đầu vào cho chốt; SQL đưa phiếu đã ghi sổ sang `COMPLETED`. Nhánh hủy trước khi ghi sổ kiểm trạng thái tại controller. [Khởi tạo](../Models/PurchaseRecords.cs#L81) · [Inspect](../Controllers/ImportsController.cs#L123) · [Cancel](../Controllers/ImportsDrafts.cs#L85) · [Chốt](../database/011_TransferTransit.sql#L328)
- Sau `COMPLETED`, chi tiết có đường riêng để trả nhà cung cấp nếu có quyền. Luồng sửa phiếu nhập thường tiếp tục áp dụng điều kiện trạng thái riêng. [Nút trả nhà cung cấp](../Views/Imports/Details.cshtml#L36) · [Sửa phiếu nhập](../Controllers/ImportsDrafts.cs#L35)

## Đoạn mã cần hiểu

Biểu thức kiểm tra một dòng trong biên bản:

```csharp
line.GoodQuantity + line.BadQuantity == original.Quantity
```

Tổng lượng đạt và lỗi phải khớp lượng nhận của dòng. Biên bản này giúp SQL biết phần tăng tại ô thường và phần ở ô cách ly theo quy tắc vị trí. [Kiểm hợp lệ dòng](../Controllers/ImportsController.cs#L138) · [Ứng xử trong thủ tục](../database/011_TransferTransit.sql#L328)

## Lỗi đã biết và câu hỏi hội đồng

- **NK-01.** Nhánh sửa có thể bỏ qua tổng lượng chờ trên các phiếu khác cùng dòng đơn mua. [Sửa phiếu](../Controllers/ImportsDrafts.cs#L34) · [Giới hạn khi tạo](../Controllers/ImportsController.cs#L52)
- **NK-02.** Lần chốt thất bại có thể đã lưu bản xác nhận rà soát, khiến sửa sau đó vướng liên kết. [Lưu rà soát](../Controllers/ImportsController.cs#L201) · [Khóa ngoại](../database/037_Dock.sql#L6)
- **NK-03 và NK-04.** Khi hai người thao tác gần nhau, cảnh báo thiếu ô cách ly có thể bị cũ, hoặc thao tác lưu kiểm có thể tiếp tục sau khi người khác hủy. [Inspect](../Controllers/ImportsController.cs#L142) · [Bắt đầu giao dịch](../Controllers/ImportsController.cs#L165) · [Báo cáo kiểm tra](../KIEM_TRA.md)
- **Lúc nào tồn tăng?** Lúc thủ tục chốt nhập ghi vào `Stock`. Lưu phiếu và lưu biên bản là hai bước trước đó. [StockPostingService](../Data/StockPostingService.cs#L8) · [Cập nhật số dư](../database/011_TransferTransit.sql#L497)
- **Vì sao một đơn mua có thể có nhiều lần nhập?** Lượng đặt, lượng chờ và lượng đã nhận được theo dõi theo dòng đơn mua. Mỗi lần nhận lưu phiếu và dòng riêng có tham chiếu đến đơn nguồn. [Create](../Controllers/ImportsController.cs#L52) · [PurchaseProgress](../database/037_Dock.sql#L30)
