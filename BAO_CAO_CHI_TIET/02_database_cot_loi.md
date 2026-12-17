# 02 · Database cốt lõi

Lược đồ dưới đây tổng hợp DDL SQL Server trong repo cho nhập kho, yêu cầu và cấp nội bộ, xuất theo đơn bán, tồn và kiểm kê. Chỉ liệt kê bảng trực tiếp phục vụ bốn nhóm và bảng danh mục cần để đọc quan hệ. Cột ghi theo vai trò trong nghiệp vụ, nên một số cột phụ không xuất hiện trong tài liệu. Tình trạng áp dụng script trên máy chủ chưa được xác minh. [Lược đồ nền](../database/WarehouseManagement_Detailed_Full.sql) · [Khai báo SQL Server](../Program.cs#L15)

## 1. Từ đơn nguồn đến phiếu và sổ tồn

```mermaid
erDiagram
    UNITS ||--o{ PRODUCTS : don_vi_co_so
    WAREHOUSES ||--o{ WAREHOUSE_AREAS : khu
    WAREHOUSE_AREAS ||--o{ WAREHOUSE_SHELVES : ke
    WAREHOUSE_SHELVES ||--o{ WAREHOUSE_LOCATIONS : o
    WAREHOUSES ||--o{ STOCK : so_du
    WAREHOUSE_LOCATIONS ||--o{ STOCK : o_ton
    PRODUCTS ||--o{ STOCK : mat_hang
    PURCHASE_ORDERS ||--o{ PURCHASE_ORDER_DETAILS : dat
    PURCHASE_ORDERS o|--o{ IMPORT_RECEIPTS : don_nguon
    IMPORT_RECEIPTS ||--o{ IMPORT_DETAILS : nhan
    PURCHASE_ORDER_DETAILS o|--o{ IMPORT_DETAILS : dong_dat
    IMPORT_RECEIPTS ||--o{ IMPORT_CHECKS : kiem
    IMPORT_CHECKS ||--o{ IMPORT_CHECK_DETAILS : ket_qua
    IMPORT_DETAILS ||--o{ IMPORT_CHECK_DETAILS : dong_nhan
    IMPORT_RECEIPTS ||--o{ RECEIVING_REVIEWS : soat
    SALES_ORDERS ||--o{ SALES_ORDER_DETAILS : dat
    SALES_ORDER_DETAILS ||--o| SALES_RESERVATIONS : giu
    SALES_ORDERS o|--o{ EXPORT_RECEIPTS : don_nguon
    EXPORT_RECEIPTS ||--o{ EXPORT_DETAILS : xuat
    SALES_ORDER_DETAILS o|--o{ EXPORT_DETAILS : dong_ban
    IMPORT_RECEIPTS o|--o| STOCK_POSTINGS : chot_nhap
    EXPORT_RECEIPTS o|--o| STOCK_POSTINGS : chot_xuat
    STOCK_CHECKS ||--o{ STOCK_CHECK_DETAILS : dem
    STOCK_CHECKS o|--o{ STOCK_ADJUSTMENTS : dieu_chinh
    STOCK_ADJUSTMENTS ||--o{ STOCK_ADJUSTMENT_DETAILS : lech
    STOCK_ADJUSTMENTS o|--o| STOCK_POSTINGS : chot_chenh_lech
```

Tên in hoa trong sơ đồ tương ứng tên bảng ở dưới. Một dòng `StockPostings` tham chiếu chứng từ theo loại. Liên kết tùy chọn trong sơ đồ phản ánh khả năng chưa phát sinh hoặc cột tham chiếu nguồn có thể trống trong DDL. Bảng dòng hàng còn có khóa theo sản phẩm, kho hoặc vị trí được lược bớt trên sơ đồ cho dễ đọc. [Ràng buộc theo ngữ cảnh kho/phiếu](../database/WarehouseManagement_Detailed_Full.sql#L635) · [StockPostings](../database/WarehouseManagement_Detailed_Full.sql#L732)

| Bảng | Khóa và cột chính |
|---|---|
| `Warehouses`, `WarehouseAreas`, `WarehouseShelves`, `WarehouseLocations` | PK lần lượt `WarehouseId`, `AreaId`, `ShelfId`, `LocationId`. Quan hệ kho → khu → kệ → ô. Ô có `WarehouseId`, `IsQuarantine`, `IsActive`. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L77) |
| `Units`, `Products` | PK `UnitId` và `ProductId`. Sản phẩm tham chiếu `UnitId`, có `ProductCode`, `MinStock`, `IsActive`. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L135) |
| `PurchaseOrders`, `PurchaseOrderDetails` | PK `PurchaseOrderId` và `OrderDetailId`. Dòng có FK đơn mua và sản phẩm. Số lượng, giá và trạng thái ở đơn/dòng tương ứng. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L264) · [Đơn vị giao dịch](../database/009_ProductUnits.sql) |
| `ImportReceipts`, `ImportDetails` | PK `ImportId` và `ImportDetailId`. Phiếu có kho, đơn mua nguồn và trạng thái. Dòng có `ImportId`, `OrderDetailId`, `ProductId`, `LocationId`, `Quantity`, `UnitCost`. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L287) |
| `ImportChecks`, `ImportCheckDetails` | PK `ImportCheckId` và `ImportCheckDetailId`; liên kết phiếu nhập, dòng nhập và biên bản. Ghi `Result`, `GoodQuantity`, `BadQuantity` và ô cách ly khi có. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L317) · [Chất lượng](../database/010_ReceiptQuality.sql) |
| `ReceiptAssignments` | PK `AssignmentId`, FK `ImportId`. Ghi phân công kiểm nhận. [DDL](../database/034_Procurement.sql#L12) |
| `ReceivingReviews` | PK `RequestId` theo lần gửi chốt. `ImportId` và `ImportCheckId` liên kết phiếu và biên bản dùng khi rà soát. [DDL](../database/037_Dock.sql#L6) |
| `SalesOrders`, `SalesOrderDetails`, `SalesReservations` | PK `SalesOrderId` và `SalesOrderDetailId`. Giữ hàng dùng `SalesOrderDetailId` làm PK/FK, có `Held` và `Cancelled`. [Đơn bán](../database/WarehouseManagement_Detailed_Full.sql#L341) · [Giữ hàng](../database/004_SalesWorkspace.sql) |
| `ExportReceipts`, `ExportDetails` | PK `ExportId` và `ExportDetailId`. Dòng lưu sản phẩm, kho, ô, lượng và dòng đơn bán nếu có nguồn tương ứng. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L363) |
| `Stock`, `StockPostings` | PK `StockId` và `PostingId`. `Stock` duy nhất theo `(WarehouseId, LocationId, ProductId)`, có `Quantity >= 0`. `StockPostings.RequestId` duy nhất, các cột tham chiếu chứng từ theo loại lưu dấu ghi sổ. [Stock](../database/WarehouseManagement_Detailed_Full.sql#L428) · [StockPostings](../database/WarehouseManagement_Detailed_Full.sql#L732) · [Liên kết cấp nội bộ](../database/028_DepartmentRequests.sql) |
| `StockChecks`, `StockCheckDetails` | PK `StockCheckId` và `StockCheckDetailId`. Một dòng cho mỗi cặp sản phẩm/ô trong phiếu. `SystemQuantity` là số chụp ban đầu, `ActualQuantity` có thể trống nếu chưa đếm. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L470) · [Khóa dòng](../database/WarehouseManagement_Detailed_Full.sql#L635) · [Phiên bản số dư](../database/008_WarehousePilot.sql) |
| `StockAdjustments`, `StockAdjustmentDetails` | PK `AdjustmentId` và `AdjustmentDetailId`. Phiếu liên kết kiểm kê khi sinh từ kết quả đếm; dòng có `QuantityChange`, tham chiếu dòng kiểm kê tương ứng khi áp dụng. [DDL](../database/WarehouseManagement_Detailed_Full.sql#L495) |
| `CountShortageScopes`, `CountShortageCases`, `CountShortageLines`, `CountShortageEvents` | PK theo `StockCheckId`, `CaseId`, `(CaseId, StockCheckDetailId)` và `EventId`. Theo dõi hồ sơ thiếu, số báo cáo/xác nhận theo dòng và lịch sử quyết định. [DDL](../database/029_CountShortageWorkflow.sql#L24) |
| `WarehouseSupplyRules` | PK ghép `(WarehouseId, ProductId)`. Ghi `Minimum`, `Target`, `Safety`, `Maximum` theo kho–sản phẩm và cờ `Enabled`. [Quy tắc cấp hàng](../database/031_SupplyPlanning.sql) · [Ngưỡng tồn](../database/053_StockBands.sql) |

## 2. Yêu cầu và cấp nội bộ

```mermaid
erDiagram
    WAREHOUSES ||--o{ DEPARTMENT_REQUESTS : kho_cap
    DEPARTMENT_REQUESTS ||--o{ DEPARTMENT_REQUEST_LINES : yeu_cau
    PRODUCTS ||--o{ DEPARTMENT_REQUEST_LINES : mat_hang
    DEPARTMENT_REQUEST_LINES ||--o| DEPARTMENT_LINE_UNITS : don_vi
    DEPARTMENT_REQUESTS ||--o{ DEPARTMENT_REQUEST_EVENTS : lich_su
    DEPARTMENT_REQUEST_EVENTS ||--o{ DEPARTMENT_REVISION_LINES : dong_can_sua
    DEPARTMENT_REQUESTS ||--o{ DEPARTMENT_ISSUES : lan_cap
    DEPARTMENT_ISSUES ||--o{ DEPARTMENT_ISSUE_LINES : dong_cap
    DEPARTMENT_REQUEST_LINES ||--o{ DEPARTMENT_ISSUE_LINES : doi_chieu
    WAREHOUSE_LOCATIONS ||--o{ DEPARTMENT_ISSUE_LINES : o_cap
    DEPARTMENT_ISSUES ||--o| DEPARTMENT_HANDOFFS : nhan_hang
    DEPARTMENT_ISSUES o|--o| STOCK_POSTINGS : ghi_so
    WAREHOUSES ||--o{ DEPARTMENT_BATCHES : dot_soan
    DEPARTMENT_BATCHES ||--o{ DEPARTMENT_BATCH_PICKS : giu_theo_o
    DEPARTMENT_REQUESTS ||--o{ DEPARTMENT_BATCH_PICKS : yeu_cau_duoc_phan
```

| Bảng | Khóa và cột chính |
|---|---|
| `DepartmentRequests` và `DepartmentRequestLines` | PK `RequestId`, `LineId`. Đầu phiếu có `DepartmentId`, `WarehouseId`, `Status`, người duyệt và `Version`. Dòng có FK phiếu/sản phẩm và `Quantity`. [DDL](../database/028_DepartmentRequests.sql#L17) |
| `DepartmentRequestEvents` và `DepartmentRevisionLines` | PK `EventId` và khóa ghép `(EventId, ProductId)`. Một sự kiện có thể chỉ ra nhiều sản phẩm cần sửa, kèm đề nghị hoặc hướng dẫn. [DDL yêu cầu](../database/028_DepartmentRequests.sql) · [Theo dõi sửa](../database/030_DepartmentFollowUp.sql) · [Dữ liệu rà soát](../database/033_DepartmentReviews.sql) |
| `DepartmentLineUnits` | PK/FK `LineId`. Trigger chụp `UnitName` theo dòng yêu cầu để đọc lại đơn vị. [Trigger](../database/030_DepartmentFollowUp.sql#L43) |
| `DepartmentIssues`, `DepartmentIssueLines`, `DepartmentHandoffs` | PK `IssueId`, `IssueLineId` và `IssueId` ở bàn giao. Lần cấp có `RequestId` riêng dùng chống gửi lặp, dòng cấp liên kết `RequestLineId`, kho, ô và lượng. Bàn giao lưu xác nhận của người nhận. [DDL cấp](../database/028_DepartmentRequests.sql) · [Bàn giao](../database/030_DepartmentFollowUp.sql#L51) |
| `DepartmentBatches` và `DepartmentBatchPicks` | PK `BatchId` và khóa ghép `(BatchId, LineId, LocationId)`. Đợt có `State`, hạn, bản kế hoạch và mã băm; dòng giữ chỗ có `Quantity` và `IssueKey`. [DDL đợt](../database/032_DepartmentBatches.sql) |

## 3. View, thủ tục và trigger cần biết

- `PurchaseProgress` tổng hợp tiến độ đơn mua. `SalesAvailability` tính tồn khả dụng ở cấp kho–sản phẩm và cân nhắc giữ chỗ. `StockBands` trình bày tồn theo ngưỡng quản lý. [PurchaseProgress](../database/037_Dock.sql#L30) · [SalesAvailability](../database/039_InternalExceptions.sql#L29) · [StockBands](../database/053_StockBands.sql#L27)
- `StockHistory` và dữ liệu giữ theo ô là nguồn truy vấn cho lịch sử/tồn khả dụng. `LockSalesStock` phối hợp các đường ghi liên quan đến bán và tồn. [DDL lịch sử](../database/WarehouseManagement_Detailed_Full.sql#L773) · [Giữ theo ô](../database/039_InternalExceptions.sql#L22) · [Khóa](../database/004_SalesWorkspace.sql#L68)
- `PostStockDocument` xử lý ghi sổ chứng từ kho; `PostDepartmentIssue` xử lý riêng cấp nội bộ. Trigger kiểm soát rà soát nhập, bảo vệ lượng đang giữ và bất biến lịch sử cấp. [Thủ tục ghi sổ](../database/011_TransferTransit.sql#L193) · [Thủ tục cấp](../database/028_DepartmentRequests.sql#L78) · [Trigger rà soát](../database/037_Dock.sql#L19) · [Bảo vệ đợt đang soạn](../database/059_ProtectStagedBatches.sql#L15)
