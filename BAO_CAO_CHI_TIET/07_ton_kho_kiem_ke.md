# 07 · Tồn kho và kiểm kê

## Chức năng và người dùng

Người có quyền xem kho tra số dư, lịch sử và báo cáo trong phạm vi kho. Nhân viên kiểm kê chụp số sổ rồi ghi số thực đếm. Người có quyền duyệt đối chiếu kết quả. Khi có chênh lệch, người có quyền chốt mới ghi điều chỉnh vào tồn thật. Bước đếm độc lập và kiểm soát cam kết áp dụng theo cấu hình hoặc điều kiện phiếu. [InventoryController](../Controllers/InventoryController.cs#L14) · [CountsController](../Controllers/CountsController.cs#L43) · [Duyệt và chốt](../Controllers/CountsController.cs#L203)

## Màn hình tồn và báo cáo

| Màn hình | Các bước của người dùng | View → Controller → Service → SQL |
|---|---|---|
| Tồn kho | 1. Chọn kho hoặc tìm sản phẩm. 2. Xem số hiện tại và khả dụng. 3. Mở lịch sử khi cần đối chiếu | [Inventory/Index.cshtml](../Views/Inventory/Index.cshtml) → [InventoryController.Index](../Controllers/InventoryController.cs#L14) → EF trong controller → `Stock`, thông tin kho/sản phẩm và `SalesAvailability` |
| Lịch sử kho | 1. Lọc thời gian, kho, sản phẩm hoặc nhóm biến động. 2. Mở kết quả để xác định nguồn tăng/giảm | [Inventory/History.cshtml](../Views/Inventory/History.cshtml) → [InventoryController.History](../Controllers/InventoryController.cs#L58) → EF đọc `StockHistory`. [DDL view](../database/WarehouseManagement_Detailed_Full.sql#L773) |
| Nhập–xuất–tồn | 1. Chọn khoảng ngày và bộ lọc. 2. So đầu kỳ, biến động trong kỳ, cuối kỳ | [Inventory/Balance.cshtml](../Views/Inventory/Balance.cshtml) → [InventoryController.Balance](../Controllers/InventoryBalance.cs#L18) → tính kỳ từ `Stock` và `StockHistory`. Cuối kỳ suy từ tồn hiện tại trừ biến động sau kỳ; đầu kỳ suy từ cuối kỳ và biến động trong kỳ |
| Hạn/lịch sử theo lô, vòng quay | Khi có quyền và tính năng tương ứng, mở báo cáo, chọn sản phẩm, kho và phạm vi thời gian | [LotExpiry](../Views/Inventory/LotExpiry.cshtml) · [LotCard](../Views/Inventory/LotCard.cshtml) · [Turnover](../Views/Inventory/Turnover.cshtml) → [LotExpiry / LotCard](../Controllers/InventoryController.cs#L101) hoặc [Turnover](../Controllers/InventoryController.cs#L170) → đọc truy vấn báo cáo của từng action |

## Màn hình kiểm kê và ghi sổ

| Màn hình | Các bước của người dùng | View → Controller → Service → SQL |
|---|---|---|
| Danh sách và lập phiếu | 1. Mở Kiểm kê, chọn kho. 2. Chọn phạm vi theo form và chế độ đếm nếu có. 3. Tạo phiên và chụp dữ liệu theo ô/sản phẩm | [Counts/Index.cshtml](../Views/Counts/Index.cshtml) · [Counts/Create.cshtml](../Views/Counts/Create.cshtml#L4) → [CountsController.Index / Create](../Controllers/CountsController.cs#L20) → EF trong controller, khóa [LockSalesStock](../database/004_SalesWorkspace.sql#L68) → đọc `Stock`, ghi đầu và dòng kiểm kê |
| Ghi số thực đếm | 1. Mở phiếu `COUNTING`. 2. Điền số thực đếm từng dòng. 3. Lưu và kiểm tra dòng còn trống | [Chi tiết và form Record](../Views/Counts/Details.cshtml#L18) → [CountsController.Record](../Controllers/CountsController.cs#L164) → giao dịch và EF → cập nhật `StockCheckDetails` |
| Đếm lại hoặc làm hồ sơ thiếu | 1. Xem dòng chênh. 2. Đếm độc lập khi được yêu cầu. 3. Nếu thiếu ảnh hưởng lượng đã giữ, mở hồ sơ thiếu và rà lại biện pháp xử lý | [Independent.cshtml](../Views/Counts/Independent.cshtml#L2) · [Form Recount](../Views/Counts/Details.cshtml#L69) → [CountsController.Recount](../Controllers/CountRecounts.cs#L13); hồ sơ thiếu qua [CountShortagesController](../Controllers/CountShortagesController.cs#L33) → [CountShortageWorkflow](../Data/CountShortageWorkflow.cs#L119) → `StockCheckDetails` và bảng đếm lại/giữ hàng liên quan; hồ sơ ghi `CountShortageCases`, `CountShortageLines`, `CountShortageEvents`. [DDL hồ sơ thiếu](../database/029_CountShortageWorkflow.sql#L24) |
| Duyệt kiểm kê | 1. Kiểm đủ số đếm và lý do. 2. Xem có yêu cầu đếm lại hoặc cam kết bị thiếu. 3. Duyệt. Nếu tồn đã thay đổi từ lúc chụp, tạo ảnh chụp mới theo hướng dẫn | [Form Approve](../Views/Counts/Details.cshtml#L81) → [CountsController.Approve](../Controllers/CountsController.cs#L203) → [SnapshotMatchesAsync](../Controllers/CountRecounts.cs#L97) và EF → đọc `Stock`, `StockCheckDetails`; ghi `StockChecks` và phiếu điều chỉnh nếu có chênh |
| Chốt và đóng | 1. Duyệt xong, mở phần chênh lệch. 2. Xác nhận ghi sổ khi được phép. 3. Xem trạng thái đóng | [Form Post](../Views/Counts/Details.cshtml#L89) → [CountsController.Post](../Controllers/CountsController.cs#L270) → [StockPostingService.PostAsync](../Data/StockPostingService.cs#L8) → [PostStockDocument](../database/011_TransferTransit.sql#L193) với `ADJUST`; controller đóng phiên |

## Dữ liệu và điều kiện chuyển trạng thái

| Mốc | Bảng đọc | Bảng ghi hoặc điều kiện |
|---|---|---|
| `COUNTING` | `Stock`, vị trí, sản phẩm, ảnh chụp | `StockChecks`, `StockCheckDetails`. Chụp lượng hệ thống và phiên bản số dư; ghi lượng thực đếm có thể diễn ra sau. [Create](../Controllers/CountsController.cs#L67) · [Record](../Controllers/CountsController.cs#L164) |
| `COUNTING → CLOSED` | Kết quả đã đếm và số dư để kiểm tồn thay đổi | Đóng ngay nếu đủ dữ liệu và không chênh. [Approve](../Controllers/CountsController.cs#L213) · [Đóng trực tiếp](../Controllers/CountsController.cs#L240) |
| `COUNTING → APPROVED` | Kết quả đếm; điều kiện đếm lại, tách người đếm/người duyệt khi áp dụng; hồ sơ thiếu nếu có | Nếu có chênh và đủ điều kiện, lưu `StockAdjustments` và `StockAdjustmentDetails`. [Approve](../Controllers/CountsController.cs#L218) |
| `APPROVED → CLOSED` | Phiếu điều chỉnh còn hiệu lực và quyền chốt | SQL ghi `Stock` và `StockPostings`. Controller tiếp tục đóng kiểm kê, kể cả khi cần khôi phục bước đóng sau lần ghi sổ đã thành công. [Post](../Controllers/CountsController.cs#L270) |
| Đọc tồn và ngưỡng | `Stock`, `WarehouseSupplyRules`, `StockBands`, `SalesAvailability`, `StockHistory` theo từng màn hình | Các truy vấn báo cáo ở bảng trên đọc dữ liệu. Ngưỡng Min, Max và tồn an toàn hỗ trợ cảnh báo; xem biểu thức của từng view để biết cột đang hiển thị. [StockBands](../database/053_StockBands.sql#L27) · [SalesAvailability](../database/039_InternalExceptions.sql#L29) |

Chi tiết kiểm kê có nhánh hiển thị `CANCELLED`. Trong những action chính nêu trên, chưa tìm thấy nút hủy cho phiên kiểm kê thông thường. [Điều kiện hiển thị](../Views/Counts/Details.cshtml#L7) · [CountsController](../Controllers/CountsController.cs#L20)

## Đoạn mã cần hiểu

```csharp
QuantityChange = line.ActualQuantity!.Value - line.SystemQuantity
```

Phiếu điều chỉnh chỉ ghi phần chênh theo từng ô và sản phẩm. Chênh âm cần trừ, chênh dương cần cộng. Duyệt sinh phần chênh; chốt mới áp dụng nó vào số dư. [Tạo dòng điều chỉnh](../Controllers/CountsController.cs#L257) · [Chốt](../Controllers/CountsController.cs#L270)

## Lỗi đã biết và câu hỏi hội đồng

- **KK-01.** Form duyệt không ràng buộc phiên bản số đếm mà người duyệt đã xem. Có thể tạo điều chỉnh từ giá trị người khác vừa cập nhật. [Form Approve](../Views/Counts/Details.cshtml#L81) · [Approve](../Controllers/CountsController.cs#L203)
- **KK-02 và KK-03.** Lưu từ biểu mẫu đầy đủ đã cũ có thể làm mất dữ liệu người đếm khác. Action `Record` thiếu bước dừng khi biểu mẫu có lỗi binding. [Form Record](../Views/Counts/Details.cshtml#L18) · [Record](../Controllers/CountsController.cs#L164)
- **KK-04.** Hồ sơ thiếu chưa bao phủ đầy đủ trường hợp phát sinh ô tồn ngoài ảnh chụp; đường duyệt/chốt kiểm kê có các hàng rào bổ sung. [CountShortageWorkflow](../Data/CountShortageWorkflow.cs#L119) · [Kiểm ảnh chụp](../Controllers/CountRecounts.cs#L97) · [058_CountSnapshotCoverage.sql](../database/058_CountSnapshotCoverage.sql#L5)
- **Tại sao tồn thực tế và khả dụng có thể khác nhau?** Khả dụng xét lượng đủ điều kiện và các cam kết đang giữ. [SalesAvailability](../database/039_InternalExceptions.sql#L29)
- **Kiểm kê xong có được sửa thẳng số tồn?** Luồng được khảo sát sinh điều chỉnh sau khi duyệt. Chốt điều chỉnh tạo vết chứng từ và thay đổi tồn dưới quy tắc SQL. [Approve](../Controllers/CountsController.cs#L240) · [Post](../Controllers/CountsController.cs#L270)
- **Một giao dịch khác ghi sổ sau khi kiểm kê bắt đầu thì sao?** Ở bước duyệt, hệ thống so ảnh chụp với số dư hiện tại và yêu cầu lập phiên mới khi phát hiện thay đổi. [Kiểm trước khi duyệt](../Controllers/CountsController.cs#L218) · [Kiểm ảnh chụp](../Controllers/CountRecounts.cs#L97)

Xem phân tích mức độ và các tình huống kiểm tra tĩnh tại [KIEM_TRA.md](../KIEM_TRA.md).
