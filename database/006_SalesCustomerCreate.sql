SET NOCOUNT ON;
SET XACT_ABORT ON;
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM dbo.Roles WHERE RoleName=N'Nhân viên kinh doanh')
    THROW 51130,N'Cần chạy 004_SalesWorkspace.sql trước khi cấp quyền thêm khách hàng.',1;

IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE PermissionCode='SALES_CUSTOMER_CREATE')
BEGIN
    INSERT dbo.Permissions(PermissionCode, PermissionName)
    VALUES ('SALES_CUSTOMER_CREATE', N'Tạo khách hàng từ đơn bán');

    INSERT dbo.RolePermissions(RoleId,PermissionId)
    SELECT r.RoleId,p.PermissionId FROM dbo.Roles r CROSS JOIN dbo.Permissions p
    WHERE r.RoleName IN (N'Nhân viên kinh doanh',N'Manager') AND p.PermissionCode='SALES_CUSTOMER_CREATE';
END;
COMMIT;

