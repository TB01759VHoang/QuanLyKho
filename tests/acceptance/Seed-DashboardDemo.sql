-- Optional role fixtures for the loopback preview. No access to operational data.
SET XACT_ABORT ON;
SET NOCOUNT ON;
IF NOT EXISTS(SELECT 1 FROM sys.extended_properties WHERE class=0 AND name=N'QLK.UpgradeRun'
 AND DB_NAME()=N'QuanLyKho_Integration_Upgrade_'+CONVERT(nvarchar(32),value)) THROW 55400,'Requires marked dashboard QA.',1;
BEGIN TRANSACTION;
DECLARE @fixture table(Code varchar(20),Account varchar(50),RoleName nvarchar(100),HasWarehouse bit);
INSERT @fixture VALUES ('QA-BUYER','demo.mua',N'Nhân viên mua hàng',1),
 ('QA-BOOKS','demo.doisoat',N'Kế toán đối soát',1),('QA-DRIVE','demo.taixe',N'Tài xế theo chuyến',0);
IF EXISTS(SELECT 1 FROM @fixture f LEFT JOIN dbo.Roles r ON f.RoleName=r.RoleName WHERE r.RoleId IS NULL)
    THROW 55401,'Missing roles.',1;
IF EXISTS(SELECT 1 FROM dbo.Users u JOIN @fixture f ON u.UserName=f.Account)
    THROW 55402,'Use a fresh preview. Existing accounts will not be changed.',1;
INSERT dbo.Employees(EmployeeCode,FullName,IsActive)
SELECT Code,N'Demo · '+RoleName,1 FROM @fixture;
-- Placeholder fails password verification. Only the isolated demo chooser can open these accounts.
INSERT dbo.Users(UserName,EmployeeId,PasswordHash,IsActive)
SELECT f.Account,e.EmployeeId,N'AA==',1 FROM @fixture f JOIN dbo.Employees e ON e.EmployeeCode=f.Code;
INSERT dbo.UserRoles(UserId,RoleId)
SELECT u.UserId,r.RoleId FROM @fixture f JOIN dbo.Users u ON u.UserName=f.Account JOIN dbo.Roles r ON r.RoleName=f.RoleName;
INSERT dbo.WarehouseEmployees(EmployeeId,WarehouseId)
SELECT u.EmployeeId,1 FROM @fixture f JOIN dbo.Users u ON u.UserName=f.Account WHERE f.HasWarehouse=1;
COMMIT;
PRINT 'Added three role fixtures on marked QA only.';
