# 03 · Tài khoản và phân quyền

## Chức năng và người dùng

- Người dùng đăng nhập bằng tài khoản nội bộ. Tài khoản phải hợp lệ và đáp ứng điều kiện của hồ sơ liên kết nếu có. Khi cấp phiên, hệ thống đọc vai trò, quyền chức năng và phạm vi kho. [Đăng nhập](../Controllers/AccountController.cs#L23) · [Tạo phiên](../Data/AccountAccess.cs#L12)
- Quản trị hệ thống mở danh sách tài khoản và vai trò để quản lý quyền. Các ô chọn trên trang tài khoản xác định vai trò, kho hoặc hồ sơ liên kết mà controller lưu. [Điểm vào quản trị](../Controllers/AdministrationController.cs#L18) · [Biểu mẫu tài khoản](../Views/Administration/Account.cshtml#L7) · [Biểu mẫu vai trò](../Views/Administration/Role.cshtml#L4)
- Người phụ trách phòng ban xử lý yêu cầu nội bộ trong phạm vi được phân. Quyền duyệt còn phụ thuộc người tạo phiếu, phòng ban, kho và cặp duyệt khi áp dụng. [Quy tắc duyệt](../Data/DepartmentRequestService.cs#L203) · [Cặp duyệt](../database/056_RoleWork.sql#L67)
- Nhân viên kho, bộ phận mua/bán, người kiểm kê và người chỉ tra cứu thấy các màn hình theo quyền được cấp. Quyền có tác dụng tại từng action và trên dữ liệu cụ thể. [Đăng ký policy](../Program.cs#L53) · [Kiểm quyền và phạm vi](../Data/Access.cs#L52) · [Menu công việc](../Views/Shared/_WorkNavigation.cshtml)

## Màn hình, thao tác và đường đi

| Màn hình hoặc hành động | Các bước của người dùng | View → Controller → Service → SQL |
|---|---|---|
| Đăng nhập | 1. Mở trang đăng nhập. 2. Nhập tên tài khoản và mật khẩu `***`. 3. Gửi form. 4. Nếu hợp lệ, trình duyệt nhận cookie và tới trang được phép | [Login.cshtml, form](../Views/Account/Login.cshtml#L14) → [AccountController.Login GET/POST](../Controllers/AccountController.cs#L17) → [AccountAccess.PrincipalAsync](../Data/AccountAccess.cs#L12) → EF đọc người dùng, nhân viên, vai trò, quyền và kho qua [WarehouseDbContext](../Data/WarehouseDbContext.cs#L8) |
| Đăng xuất hoặc bị từ chối | Đăng xuất qua menu tài khoản. Nếu thiếu quyền, điều hướng đến trang từ chối | [Menu chung](../Views/Shared/_Layout.cshtml) → [AccountController.Logout / Denied](../Controllers/AccountController.cs#L46) → middleware cookie; không thấy câu lệnh ghi bảng trong hai action |
| Tài khoản | 1. Quản trị chọn tài khoản từ danh sách. 2. Xem hoặc đổi trạng thái, liên kết và phạm vi được phép. 3. Lưu | [Account.cshtml](../Views/Administration/Account.cshtml#L7) → [AdministrationController.Account GET/POST](../Controllers/AdministrationController.cs#L30) → EF trong controller ghi thiết lập quyền và tài khoản; xem phần cập nhật tại [Account POST](../Controllers/AdministrationController.cs#L48) |
| Vai trò | 1. Mở danh sách vai trò. 2. Mở chi tiết. 3. Chọn quyền và lưu | [Role.cshtml](../Views/Administration/Role.cshtml#L4) → [AdministrationController.Roles / Role](../Controllers/AdministrationController.cs#L153) → EF đọc hoặc ghi ánh xạ `Roles`–`Permissions` qua `RolePermissions` tại [Role POST](../Controllers/AdministrationController.cs#L171) |
| Phân công duyệt | Mở Phân công, chọn người và thời hạn theo biểu mẫu. Xem lại hoặc thu hồi khi được phép | [Delegations.cshtml](../Views/Work/Delegations.cshtml) → [WorkController.Delegations / Assign](../Controllers/WorkController.cs#L117) → thao tác theo [Assign](../Controllers/WorkController.cs#L141) và cấu trúc phân quyền công việc trong [056_RoleWork.sql](../database/056_RoleWork.sql) |
| Tài khoản demo | Chỉ xuất hiện khi đáp ứng điều kiện cấu hình, Development và loopback. Chọn tài khoản trên danh sách demo đã cho phép | [DemoAccountsController.Index / Login](../Controllers/DemoAccountsController.cs#L18) → [DemoQuickLoginGate](../Data/DemoQuickLoginGate.cs#L13) → cơ chế tạo cookie và hồ sơ quyền nội bộ |

## Dữ liệu và lúc quyền thay đổi

| Nghiệp vụ | Bảng đọc | Bảng ghi |
|---|---|---|
| Đăng nhập và kiểm lại cookie | `Users`, `Employees`, `UserRoles`, `Roles`, `RolePermissions`, `Permissions`, `WarehouseEmployees` theo nhánh cần thiết | Việc cấp cookie nằm ở HTTP. Xem [AccountController](../Controllers/AccountController.cs#L23) và [AccountAccess](../Data/AccountAccess.cs#L12) |
| Chỉnh tài khoản | Hồ sơ và liên kết của tài khoản đang mở | `Employees`, `Users`, `UserRoles` và `WarehouseEmployees`. Tùy thay đổi phòng ban hoặc trạng thái, có thể cần bàn giao yêu cầu nội bộ đang dở. [Bàn giao](../Controllers/AdministrationController.cs#L88) · [Ghi tài khoản](../Controllers/AdministrationController.cs#L104) |
| Chỉnh vai trò | `Roles`, `Permissions`, `RolePermissions` | `RolePermissions` theo quyền được chọn. [Role POST](../Controllers/AdministrationController.cs#L171) |

Tài khoản hoạt động và hồ sơ liên kết đủ điều kiện mới sinh phiên hợp lệ. Tài khoản bị vô hiệu hoặc thông tin xác thực đổi có thể khiến phiên hiện có bị từ chối. Khi phiên tiếp tục hợp lệ, quyền được đọc lại để phản ánh thay đổi. Phiên HTTP hết hạn theo cấu hình cookie. Không có máy trạng thái phiếu trong phân hệ tài khoản. [Tạo và kiểm lại principal](../Data/AccountAccess.cs#L12) · [ValidatePrincipal](../Data/AccountAccess.cs#L62) · [Cấu hình cookie](../Program.cs#L43)

Không tìm thấy đường đăng nhập SSO hoặc MFA tại controller đăng nhập và cấu hình xác thực được khảo sát. [AccountController](../Controllers/AccountController.cs#L17) · [Program.cs](../Program.cs#L43)

## Đoạn mã cần hiểu

```csharp
public static bool Can(ClaimsPrincipal user, string permission) =>
    user.IsInRole(Admin) || user.HasClaim(PermissionClaim, permission);
```

`Can` xét vai trò quản trị hoặc quyền đã cấp. `CanAccess` ở ngay sau đó kiểm phạm vi kho riêng. Controller xử lý yêu cầu thực tế còn có thể kiểm thêm điều kiện nghiệp vụ như cặp duyệt. [Access.cs](../Data/Access.cs#L52) · [TransitionAsync](../Data/DepartmentRequestService.cs#L225)

## Lỗi đã biết và câu hỏi hội đồng

- **Q-01.** Màn hình đối soát có nhánh phản hồi theo trạng thái trước khi hoàn tất kiểm tra phạm vi thao tác. Chưa thấy nhánh đó ghi dữ liệu ngoài phạm vi. [DepartmentReviews.cs](../Data/DepartmentReviews.cs#L165) · [Báo cáo kiểm tra](../KIEM_TRA.md)
- **Q-02.** Nút duyệt có thể hiện với người thiếu cặp duyệt độc lập, trong khi action vẫn từ chối. [Quyền hiển thị](../Data/DepartmentRequestService.cs#L395) · [Quyền khi gửi](../Data/DepartmentRequestService.cs#L232)
- **Vì sao có quyền chức năng vẫn chưa duyệt được?** Phải đồng thời qua phạm vi đối tượng và các điều kiện độc lập của bước duyệt. [TransitionAsync](../Data/DepartmentRequestService.cs#L225)
- **Thu hồi quyền có cần chờ hết thời hạn cookie?** Handler đọc lại danh tính và quyền trong quá trình kiểm cookie, nên cần theo dõi lần xác thực tiếp theo. [ValidatePrincipal](../Data/AccountAccess.cs#L62)
