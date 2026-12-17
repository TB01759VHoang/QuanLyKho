SET XACT_ABORT ON;
IF DB_NAME()<>'QuanLyKho_Integration_Acceptance' THROW 52920,'Only the acceptance database.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.Users WHERE UserName='operator') THROW 52921,'Run the main acceptance fixture first.',1;
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM dbo.Roles WHERE RoleName='SupplierReaderTest') INSERT dbo.Roles(RoleName) VALUES('SupplierReaderTest');
DECLARE @role int=(SELECT RoleId FROM dbo.Roles WHERE RoleName='SupplierReaderTest');
INSERT dbo.RolePermissions(RoleId,PermissionId) SELECT @role,p.PermissionId FROM dbo.Permissions p WHERE p.PermissionCode IN('CATALOG_READ','PURCHASE_READ') AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions r WHERE r.RoleId=@role AND r.PermissionId=p.PermissionId);
DECLARE @emp int,@code varchar(20);
IF NOT EXISTS(SELECT 1 FROM dbo.Users WHERE UserName='supplier-reader')
BEGIN
 WHILE 1=1 BEGIN
  DECLARE @seq bigint=NEXT VALUE FOR dbo.Seq_Code_EMP;
  SET @code='NV-'+CONVERT(varchar(20),@seq);
  IF LEN(CONVERT(varchar(20),@seq))<6 SET @code='NV-'+RIGHT('000000'+CONVERT(varchar(20),@seq),6);
  IF NOT EXISTS(SELECT 1 FROM dbo.Employees WHERE EmployeeCode=@code) BREAK;
 END;
 INSERT dbo.Employees(EmployeeCode,FullName) VALUES(@code,N'Đọc hồ sơ NCC - kiểm thử');SET @emp=SCOPE_IDENTITY();
 INSERT dbo.WarehouseEmployees(EmployeeId,WarehouseId) SELECT @emp,WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A';
 INSERT dbo.Users(UserName,PasswordHash,EmployeeId,IsActive) SELECT 'supplier-reader',PasswordHash,@emp,1 FROM dbo.Users WHERE UserName='admin';
END;
DECLARE @user int=(SELECT UserId FROM dbo.Users WHERE UserName='supplier-reader');
UPDATE dbo.Users SET PasswordHash=(SELECT PasswordHash FROM dbo.Users WHERE UserName='admin') WHERE UserId=@user;
IF NOT EXISTS(SELECT 1 FROM dbo.UserRoles WHERE UserId=@user AND RoleId=@role) INSERT dbo.UserRoles VALUES(@user,@role);
COMMIT;
