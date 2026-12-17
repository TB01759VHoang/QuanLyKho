# 05 · Yêu cầu xuất nội bộ và duyệt

## Chức năng và người dùng

Nhân viên đề nghị cấp vật tư cho phòng ban bằng một phiếu theo kho. Trưởng phòng xem nhu cầu, có thể yêu cầu sửa phiếu đang có, duyệt hoặc hủy theo điều kiện. Quản lý kho duyệt bước tiếp theo. Sau đó nhân viên kho cấp hàng, người nhận xác nhận từng lần bàn giao. [Form yêu cầu](../Views/DepartmentRequests/Create.cshtml#L7) · [Quy tắc chuyển bước](../Data/DepartmentRequestService.cs#L225) · [Nhận hàng](../Controllers/DepartmentRequestsController.cs#L159)

## Màn hình, thao tác và đường đi

| Màn hình | Các bước của người dùng | View → Controller → Service → SQL |
|---|---|---|
| Danh sách yêu cầu | 1. Chọn lọc theo mục công việc, kho hoặc trạng thái. 2. Mở chi tiết hoặc lập yêu cầu | [Index.cshtml](../Views/DepartmentRequests/Index.cshtml#L7) → [DepartmentRequestsController.Index](../Controllers/DepartmentRequestsController.cs#L14) → [VisibleAsync](../Data/DepartmentRequestService.cs#L26) và truy vấn công việc → EF đọc `DepartmentRequests` theo phạm vi |
| Lập, sửa hoặc sao chép | 1. Chọn kho, nhập mục đích và các dòng sản phẩm/số lượng. 2. Xem đơn vị và cảnh báo thiếu nếu có. 3. Lưu nháp hoặc gửi duyệt. Với phiếu bị trả sửa, mở lại chính phiếu, sửa dòng và giải thích theo yêu cầu | [Create.cshtml](../Views/DepartmentRequests/Create.cshtml#L7) → [Copy / Create / Edit](../Controllers/DepartmentRequestsController.cs#L37) → [CreateAsync](../Data/DepartmentRequestService.cs#L159) hoặc [EditAsync](../Data/DepartmentRequestService.cs#L102) → EF ghi đầu phiếu, dòng, sự kiện và đồng bộ hàng công việc |
| Cảnh báo thiếu | Thay sản phẩm, kho hoặc số lượng để xem những dòng không đủ. Phản hồi phía trình duyệt chứa danh sách mã định danh sản phẩm bị thiếu | [Form có URL kiểm tra](../Views/DepartmentRequests/Create.cshtml#L7) → [CheckShortages](../Controllers/DepartmentRequestsController.cs#L92) → [CheckShortagesAsync](../Data/DepartmentRequestService.cs#L68) → đọc `SalesAvailability`. Action trả `shortageProductIds`; không thấy trả số lượng tồn |
| Chi tiết và quyết định duyệt | 1. Đọc mục đích, đơn vị, lượng và lịch sử. 2. Chọn duyệt, yêu cầu sửa, từ chối hoặc hủy theo quyền. 3. Nhập lý do khi bắt buộc. 4. Sau khi nhận yêu cầu sửa, người lập sửa và gửi lại | [Details.cshtml](../Views/DepartmentRequests/Details.cshtml#L48) · [_Revision.cshtml](../Views/DepartmentRequests/_Revision.cshtml#L26) → [Details / Transition](../Controllers/DepartmentRequestsController.cs#L100) và [Transition POST](../Controllers/DepartmentRequestsController.cs#L141) → [DetailsAsync](../Data/DepartmentRequestService.cs#L316), [TransitionAsync](../Data/DepartmentRequestService.cs#L203) → EF ghi trạng thái/sự kiện và [dòng nhận xét](../Data/DepartmentReviews.cs#L128) |
| Duyệt nhiều phiếu | 1. Mở hàng chờ duyệt từ danh sách. 2. Chọn những phiếu cần xử lý. 3. Kiểm lại và xác nhận | [Review.cshtml](../Views/Work/Review.cshtml) → [WorkController.Review / Approve](../Controllers/WorkController.cs#L89) → [TransitionAsync](../Data/DepartmentRequestService.cs#L203) theo từng phiếu, cùng quy tắc nguồn và phân quyền |
| Cấp và bàn giao | Người kho mở form cấp từng lần hoặc trang Soạn theo đợt. Người nhận mở phiếu, kiểm hàng thực nhận và xác nhận. Nếu có chênh lệch, dùng form đối soát được cấp quyền | [Form cấp](../Views/DepartmentRequests/Details.cshtml#L87) · [_Handoff.cshtml](../Views/DepartmentRequests/_Handoff.cshtml#L45) → [Issue / Receive / Investigate](../Controllers/DepartmentRequestsController.cs#L159) và [Investigate](../Controllers/DepartmentRequestsController.cs#L208) → `IssueAsync` / `AcknowledgeAsync` / `InvestigateAsync` → thủ tục cấp, bản ghi bàn giao và hồ sơ đối soát tương ứng. [Cấp](../Data/DepartmentRequestService.cs#L280) · [Xác nhận](../Data/DepartmentFollowUp.cs#L59) · [Đối soát](../Data/DepartmentReviews.cs#L165) · [Chi tiết xuất](06_xuat_kho.md) |
| Biên nhận của tôi | Nhân viên kho lọc theo mã phiếu và mở biên nhận của những lần mình đã ghi sổ | [Receipts.cshtml](../Views/DepartmentRequests/Receipts.cshtml#L11) → [DepartmentRequestsController.Receipts / MyReceipts](../Controllers/IssueReceipts.cs#L34) → truy vấn đọc `DepartmentIssues`, `StockPostings`, `DepartmentRequests` và `Warehouses` |
| Hiệu quả cấp nội bộ | Quản lý kho có quyền chọn kho và kỳ để xem mức hoàn thành và thời gian xử lý | [Performance.cshtml](../Views/DepartmentRequests/Performance.cshtml) → [DepartmentRequestsController.Performance](../Controllers/RequestReports.cs#L20) → truy vấn đọc view `RequestPerformance` khi có |
| Phòng ban, phân công, xử lý thiếu | Quản trị mở danh mục phòng ban để thiết lập. Người có quyền dùng Phân công duyệt để giao hoặc thu hồi, hoặc mở trang hướng dẫn thiếu hàng để xem cách xử lý | [Màn hình phòng ban](../Views/DepartmentRequests/Departments.cshtml#L3) · [Hướng dẫn thiếu](../Views/DepartmentRequests/Shortages.cshtml#L4) → [Departments / Delegate / AddDepartment](../Controllers/DepartmentRequestsController.cs#L196) hoặc [Work.Assign](../Controllers/WorkController.cs#L141) → [DepartmentReviews](../Data/DepartmentReviews.cs#L51) và EF |

## Bảng đọc và ghi

| Giai đoạn | Đọc | Ghi |
|---|---|---|
| Tạo/sửa | Phòng ban, kho, sản phẩm, đơn vị, khả dụng và bản nháp | `DepartmentRequests`, `DepartmentRequestLines`, `DepartmentRequestEvents`; trigger chụp `DepartmentLineUnits`. [CreateAsync](../Data/DepartmentRequestService.cs#L159) · [Trigger](../database/030_DepartmentFollowUp.sql#L43) |
| Duyệt/trả sửa/hủy | Đầu phiếu, phiên bản, quyền phòng ban/kho, người duyệt độc lập | Đầu phiếu, sự kiện, `DepartmentRevisionLines` nếu ghi nhận yêu cầu sửa theo dòng. [TransitionAsync](../Data/DepartmentRequestService.cs#L203) · [DepartmentReviews](../Data/DepartmentReviews.cs#L128) |
| Cấp và xác nhận | Dòng đã duyệt, đợt cấp và số dư tại kho | Cấp ghi `DepartmentIssues`, `DepartmentIssueLines`, `Stock`, `StockPostings`. Xác nhận ghi `DepartmentHandoffs`. [Thủ tục cấp](../database/028_DepartmentRequests.sql#L78) · [Bàn giao](../database/030_DepartmentFollowUp.sql#L38) |

## Trạng thái và điều kiện

| Từ → đến | Điều kiện |
|---|---|
| `DRAFT → SUBMITTED` | Người lập đúng phạm vi gửi duyệt. Khi gửi lại theo yêu cầu sửa, hệ thống kiểm giải thích và yêu cầu rà soát tương ứng. [EditAsync](../Data/DepartmentRequestService.cs#L102) · [TransitionAsync](../Data/DepartmentRequestService.cs#L225) |
| `SUBMITTED → DEPARTMENT_APPROVED` | Trưởng phòng hoặc người được phân công phù hợp, đáp ứng kiểm tra độc lập của nghiệp vụ. [TransitionAsync](../Data/DepartmentRequestService.cs#L232) |
| `DEPARTMENT_APPROVED → APPROVED` | Quản lý kho đúng quyền/phạm vi duyệt. Kho có thể cấp từng phần kể từ bước này nếu chính sách phiếu cho phép. [TransitionAsync](../Data/DepartmentRequestService.cs#L245) |
| Chờ duyệt hoặc đủ điều kiện thu hồi → `DRAFT` | Người duyệt yêu cầu sửa có lý do. Phiếu giữ mã, xóa dấu duyệt cũ và lưu lịch sử. Sau khi đã tác động giữ/cấp, cần thỏa điều kiện bổ sung của action. `REVISION` là sự kiện/nhãn xử lý. [TransitionAsync](../Data/DepartmentRequestService.cs#L238) |
| Chờ duyệt → `REJECTED` hoặc `CANCELLED` | Từ chối theo vai trò duyệt và lý do. Hủy do người lập hoặc trưởng phòng theo nhánh trạng thái và kiểm tra chưa cấp/bảo vệ. [TransitionAsync](../Data/DepartmentRequestService.cs#L247) |
| `APPROVED → PARTIALLY_ISSUED / COMPLETED` | SQL ghi sổ theo lượng thực cấp. Hoàn thành khi đủ toàn bộ lượng yêu cầu. [PostDepartmentIssue](../database/028_DepartmentRequests.sql#L94) |
| `PARTIALLY_ISSUED → CLOSED` | Trưởng phòng đóng phần còn thiếu có lý do. Lịch sử lượng đã cấp vẫn còn. [TransitionAsync](../Data/DepartmentRequestService.cs#L252) |

## Đoạn mã cần hiểu

```csharp
r.Status="DRAFT";r.DepartmentApprovedByUserId=null;r.WarehouseApprovedByUserId=null;
```

Đây là phần cập nhật trong nhánh yêu cầu sửa. Người lập chỉnh lại phiếu đang có và gửi qua các bước duyệt lần nữa. [TransitionAsync](../Data/DepartmentRequestService.cs#L238)

## Lỗi đã biết và câu hỏi hội đồng

- **YC-01.** Trang chi tiết có thể lỗi nếu sự kiện yêu cầu sửa có nhiều dòng mục tiêu vì đoạn đọc dùng `SingleOrDefaultAsync`. [Đọc chi tiết](../Data/DepartmentRequestService.cs#L367) · [Ghi dòng sửa](../Data/DepartmentReviews.cs#L134)
- **Q-02.** Nút duyệt và điều kiện cặp duyệt độc lập ở action có thể lệch. [Tạo điều kiện nút](../Data/DepartmentRequestService.cs#L395) · [Kiểm khi duyệt](../Data/DepartmentRequestService.cs#L232)
- **Vì sao trưởng phòng nên yêu cầu sửa khi lượng đề nghị chưa phù hợp?** Cùng mã phiếu lưu lý do, từng dòng cần sửa và các lần duyệt; người lập có thể rà lại rồi gửi lần nữa. [Nhánh revision](../Data/DepartmentRequestService.cs#L238) · [Form sửa](../Views/DepartmentRequests/_Revision.cshtml#L26)
- **Nhân viên có xem được lượng tồn khi xin hàng?** Đường kiểm tra thiếu của form trả mã định danh sản phẩm bị thiếu. Nhân viên được cấp quyền tồn kho riêng có thể có thêm màn hình theo quyền đó. [CheckShortages](../Controllers/DepartmentRequestsController.cs#L92) · [Quyền truy cập tồn](../Controllers/InventoryController.cs#L14)

Chi tiết lỗi đồng thời trong bước cấp nằm ở [06 · Xuất kho](06_xuat_kho.md) và [KIEM_TRA.md](../KIEM_TRA.md).
