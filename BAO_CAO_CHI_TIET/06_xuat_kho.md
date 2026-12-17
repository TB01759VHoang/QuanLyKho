# 06 · Xuất kho

## Chức năng và người dùng

Nhân viên bán lập đơn và người có quyền duyệt đơn giữ hàng cho khách. Nhân viên kho lấy hàng theo vị trí và chốt phiếu xuất bán. Với cấp nội bộ, kho có thể cấp từng phiếu hoặc gom các yêu cầu đã duyệt thành đợt. Sau khi ghi sổ, đơn bán có thể đi tiếp qua giao hàng; nội bộ có bước ký nhận hoặc đối soát. [Duyệt đơn giữ hàng](../Controllers/SalesReservations.cs#L30) · [Xuất bán](../Controllers/ExportsController.cs#L45) · [Cấp trực tiếp và theo đợt](../Controllers/DepartmentRequestsController.cs#L167) · [Soạn đợt](../Controllers/DepartmentBatchesController.cs#L13)

## Màn hình, thao tác và đường đi

| Màn hình | Các bước của người dùng | View → Controller → Service → SQL |
|---|---|---|
| Đơn bán và giữ hàng | 1. Lập hoặc mở đơn bán. 2. Kiểm lượng và kho. 3. Duyệt khi có quyền. 4. Kiểm số đã giữ và phần còn cần xuất | [Sales/Details.cshtml](../Views/Sales/Details.cshtml) → [SalesReservations.Availability / Approve](../Controllers/SalesReservations.cs#L15) → EF và giao dịch khóa tồn trong controller → `SalesOrders`, `SalesOrderDetails`, `SalesReservations`, `SalesAvailability` và [LockSalesStock](../database/004_SalesWorkspace.sql#L68) |
| Hàng đợi xuất bán | 1. Chọn kho. 2. Mở đơn cần xuất. 3. Xem phần được xuất | [Exports/Pending.cshtml](../Views/Exports/Pending.cshtml) → [ExportsController.Pending](../Controllers/ExportsController.cs#L14) → EF đọc tiến độ đơn; [SalesLineProgress](../database/004_SalesWorkspace.sql#L42) |
| Lập, sửa hoặc hủy phiếu xuất bán | 1. Mở form từ đơn được phép. 2. Chọn dòng, số lượng và ô. 3. Lưu. 4. Khi cần, sửa/hủy lúc phiếu còn đủ điều kiện | [Exports/Create.cshtml](../Views/Exports/Create.cshtml) · [Details.cshtml](../Views/Exports/Details.cshtml) → [ExportsController.Create](../Controllers/ExportsController.cs#L33) hoặc [ExportsDrafts.Edit / Cancel](../Controllers/ExportsDrafts.cs#L35) → EF trong controller, [ValidateLines](../Controllers/ExportsController.cs#L198) → `ExportReceipts`, `ExportDetails` |
| Chốt xuất bán | 1. Mở chi tiết. 2. Đối chiếu lượng và ô lấy hàng. 3. Bấm chốt. 4. Kiểm tra trạng thái và lịch sử | [Form chốt](../Views/Exports/Details.cshtml#L46) → [ExportsController.Post](../Controllers/ExportsController.cs#L99) → [StockPostingService.PostAsync](../Data/StockPostingService.cs#L8) → [PostStockDocument](../database/011_TransferTransit.sql#L193), nhánh `EXPORT` |
| Cấp nội bộ từng phiếu | 1. Mở yêu cầu đã duyệt. 2. Chọn ô, nhập lượng thực cấp. 3. Ghi sổ. 4. Nếu còn thiếu, phần còn lại tiếp tục chờ hoặc xử lý theo chính sách của phiếu | [Form cấp từng phiếu](../Views/DepartmentRequests/Details.cshtml#L87) → [DepartmentRequestsController.Issue](../Controllers/DepartmentRequestsController.cs#L167) → [DepartmentRequestService.IssueAsync](../Data/DepartmentRequestService.cs#L280) → [PostDepartmentIssue](../database/028_DepartmentRequests.sql#L78) |
| Soạn theo đợt | 1. Chọn kho và cách phân bổ. 2. Xem trước phiếu, lượng và ô. 3. Bắt đầu để giữ hàng theo kế hoạch vừa xem. 4. Lấy hàng, bàn giao ca nếu cần. 5. Kiểm lại rồi xác nhận ghi sổ; khi bỏ đợt thực hiện bước trả hàng tương ứng | [DepartmentBatches/Index.cshtml](../Views/DepartmentBatches/Index.cshtml) → [Index / Pick / HandOver / Finish](../Controllers/DepartmentBatchesController.cs#L13) → [ScreenAsync / StartBatchAsync / FinishBatchAsync](../Data/DepartmentBatches.cs#L104) và [HandOverAsync](../Data/DepartmentPickShifts.cs#L21) → `DepartmentBatches`, `DepartmentBatchPicks` và thủ tục `PostDepartmentBatchItem` trong [032_DepartmentBatches.sql](../database/032_DepartmentBatches.sql#L95) |
| Sau khi chốt | Với xuất bán, mở luồng giao hàng từ chứng từ đủ điều kiện. Với nội bộ, người nhận xác nhận lần cấp hoặc mở hồ sơ chênh lệch | [Giao hàng](../Controllers/DeliveriesController.cs#L39) · [Nhận/đối soát nội bộ](../Views/DepartmentRequests/_Handoff.cshtml#L45) → [Receive / Investigate](../Controllers/DepartmentRequestsController.cs#L159) → [AcknowledgeAsync](../Data/DepartmentFollowUp.cs#L59) hoặc [InvestigateAsync](../Data/DepartmentReviews.cs#L165) |

## Quy tắc soạn và thiếu hàng

- `fifo` xét thứ tự hàng đợi; `urgent` ưu tiên yêu cầu đang có lý do gấp trước khi dùng thứ tự tiếp theo; `whole` giữ phiếu lại nếu chưa đủ toàn phiếu; `ratio` chia lượng theo tỷ lệ nhu cầu trong nhánh phân bổ tương ứng. Kế hoạch xem trước chỉ đề xuất số lượng có thể cấp. [Nguồn hàng đợi](../Data/DepartmentBatches.cs#L36) · [Thuật toán phân bổ](../Data/DepartmentAllocator.cs#L45)
- Hệ thống đọc tồn khả dụng trước khi soạn. Bắt đầu đợt tính và đối chiếu kế hoạch lại dưới khóa, rồi giữ theo ô. Hoàn tất xác nhận và ghi các lần cấp trong giao dịch. Nếu chưa đủ, phần chưa cấp hiển thị để xử lý tiếp theo chính sách. [StartBatchAsync](../Data/DepartmentBatches.cs#L126) · [FinishBatchAsync](../Data/DepartmentBatches.cs#L157) · [Giữ theo ô](../database/059_ProtectStagedBatches.sql#L15)

## Bảng đọc, ghi và trạng thái

| Nghiệp vụ | Đọc | Ghi và điều kiện |
|---|---|---|
| Duyệt bán và lập phiếu xuất | `SalesOrders`, `SalesOrderDetails`, `SalesReservations`, `SalesAvailability`, `Stock`, vị trí | Duyệt ghi giữ hàng khi đủ điều kiện. Lập phiếu qua MVC ở `APPROVED`, chỉnh/hủy trong điều kiện trước chốt. [Approve](../Controllers/SalesReservations.cs#L30) · [Khởi tạo phiếu](../Models/SalesRecords.cs#L54) · [Cancel](../Controllers/ExportsDrafts.cs#L80) |
| Chốt xuất bán | Phiếu và dòng xuất, phần giữ theo đơn, `Stock` | Trừ `Stock`, lưu `StockPostings` và chuyển phiếu sang `COMPLETED`. Số đã xuất của đơn được đọc từ view tiến độ. [Cập nhật tồn](../database/011_TransferTransit.sql#L490) · [Trạng thái phiếu](../database/011_TransferTransit.sql#L512) · [SalesLineProgress](../database/004_SalesWorkspace.sql#L42) |
| Cấp nội bộ | `DepartmentRequests`, `DepartmentRequestLines`, lượng đã cấp, khả dụng | Ghi `DepartmentIssues`, `DepartmentIssueLines`, `Stock`, `StockPostings`. `APPROVED` hoặc `PARTIALLY_ISSUED` mới cấp tiếp khi hợp lệ; cấp đủ thì `COMPLETED`. [PostDepartmentIssue](../database/028_DepartmentRequests.sql#L94) |
| Chốt/hủy đợt soạn | `DepartmentBatches`, `DepartmentBatchPicks`, bản đối chiếu giữ chỗ | `PICKING → POSTED` hoặc `CANCELLED`. `RECONCILE` và `EXPIRED` là trạng thái hiển thị suy ra khi quá hạn, tùy đợt còn được bảo vệ. [Trạng thái lưu](../database/032_DepartmentBatches.sql#L11) · [Trạng thái hiển thị](../Data/DepartmentBatches.cs#L92) |

## Đoạn mã cần hiểu

```csharp
try { await posting.PostAsync("EXPORT", id, employeeId, requestId, ct); }
```

Action truyền phiếu, người ghi và mã thao tác xuống lớp gọi SQL. Thủ tục là chỗ kiểm và cập nhật số dư thực tế. Mã thao tác hỗ trợ chống ghi lặp; hiệu lực của bản phiếu người dùng đang xem là điều kiện khác. [ExportsController.Post](../Controllers/ExportsController.cs#L99) · [StockPostingService](../Data/StockPostingService.cs#L8) · [Ràng buộc mã thao tác](../database/WarehouseManagement_Detailed_Full.sql#L732)

## Lỗi đã biết và câu hỏi hội đồng

- **XK-01.** Form chốt xuất bán không gửi phiên bản người dùng đã xem. Người khác có thể sửa phiếu giữa thời điểm mở và chốt. [Form chốt](../Views/Exports/Details.cshtml#L46) · [Post](../Controllers/ExportsController.cs#L99) · [Edit](../Controllers/ExportsDrafts.cs#L35)
- **TK-01.** Ô xuất có thể hiển thị lượng tồn vật lý bao gồm phần đã được bảo vệ, khiến người dùng chọn số lượng không thực sự khả dụng. [PopulateAsync](../Controllers/ExportsController.cs#L128) · [Bảo vệ lượng giữ](../database/039_InternalExceptions.sql#L22)
- **YC-02 và YC-03.** Phiếu cần chia hơn 50 lượt lấy theo ô có thể chặn kế hoạch soạn. Form cấp trực tiếp cũ có thể không phát hiện một yêu cầu đã chỉnh và được duyệt lại. [Allocator](../Data/DepartmentAllocator.cs#L94) · [Form cấp](../Views/DepartmentRequests/Details.cshtml#L87) · [Báo cáo kiểm tra](../KIEM_TRA.md)
- **Chọn xuất hết có nghĩa ghi sổ ngay không?** Với soạn đợt, người dùng xem trước, bắt đầu giữ theo ô rồi xác nhận kết quả trước khi ghi. [StartBatchAsync](../Data/DepartmentBatches.cs#L126) · [FinishBatchAsync](../Data/DepartmentBatches.cs#L157)
- **Chặn tồn âm ở đâu khi hai người cùng xuất?** Thủ tục khóa và kiểm lại số dư trong giao dịch; bảng `Stock` còn có ràng buộc số lượng không âm. [Thủ tục xuất](../database/011_TransferTransit.sql#L490) · [Thủ tục cấp nội bộ](../database/028_DepartmentRequests.sql#L94) · [DDL](../database/WarehouseManagement_Detailed_Full.sql#L428)
