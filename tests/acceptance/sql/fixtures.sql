SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]%' THROW 52600,'Requires isolated integration database.',1;
IF EXISTS(SELECT 1 FROM dbo.Users WHERE UserName='operator') RETURN;
BEGIN TRANSACTION;
DECLARE @Role int=(SELECT RoleId FROM dbo.Roles WHERE RoleName=N'Warehouse Staff'),
 @Manager int=(SELECT RoleId FROM dbo.Roles WHERE RoleName=N'Manager'), @Employee int, @A int,@B int,@Area int,@Shelf int,@Category int,@Unit int;
DECLARE @Codes table(Code varchar(50));
INSERT @Codes VALUES ('CATALOG_READ'),('WAREHOUSE_READ'),('CATALOG_MANAGE'),('PURCHASE_READ'),('PURCHASE_WRITE'),('PRICES_VIEW'),
 ('PURCHASE_APPROVE'),('IMPORT_RECEIVE'),('IMPORT_INSPECT'),('IMPORT_POST'),('SALES_READ'),('SALES_WRITE'),('SALES_APPROVE'),
 ('EXPORT_WRITE'),('EXPORT_POST'),('DELIVERY_WRITE'),('TRANSFER_WRITE'),('TRANSFER_POST'),('RETURN_WRITE'),('RETURN_POST'),
 ('COUNT_WRITE'),('COUNT_APPROVE'),('COUNT_POST');
INSERT dbo.Permissions(PermissionCode,PermissionName)
SELECT Code,Code FROM @Codes c WHERE NOT EXISTS(SELECT 1 FROM dbo.Permissions p WHERE p.PermissionCode=c.Code);
INSERT dbo.RolePermissions(RoleId,PermissionId) SELECT @Manager,PermissionId FROM dbo.Permissions;
INSERT dbo.RolePermissions(RoleId,PermissionId) SELECT @Role,PermissionId FROM dbo.Permissions WHERE PermissionCode IN
 ('CATALOG_READ','WAREHOUSE_READ','CATALOG_MANAGE','PURCHASE_READ','PURCHASE_WRITE','PRICES_VIEW','SALES_READ',
  'IMPORT_RECEIVE','IMPORT_INSPECT','EXPORT_WRITE','DELIVERY_WRITE','TRANSFER_WRITE','RETURN_WRITE','COUNT_WRITE');
INSERT dbo.Warehouses(WarehouseCode,WarehouseName) VALUES ('QA-A',N'Kho thử A');
SET @A=SCOPE_IDENTITY();
INSERT dbo.Warehouses(WarehouseCode,WarehouseName) VALUES ('QA-B',N'Kho thử B');
SET @B=SCOPE_IDENTITY();
INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES (@A,N'QA');
SET @Area=SCOPE_IDENTITY();
INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES (@Area,@A,'QA-RACK');
SET @Shelf=SCOPE_IDENTITY();
INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode,IsQuarantine) VALUES (@Shelf,@A,'QA-A1',0),(@Shelf,@A,'QA-A-Q',1);
INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES (@B,N'QA B');
SET @Area=SCOPE_IDENTITY();
INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES (@Area,@B,'QA-B-RACK');
SET @Shelf=SCOPE_IDENTITY();
INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode) VALUES (@Shelf,@B,'QA-B1');
INSERT dbo.Suppliers(SupplierCode,SupplierName) VALUES ('QA-SUP',N'QA Supplier'),('QA-SUP-OTHER',N'Other supplier');
INSERT dbo.Customers(CustomerCode,CustomerName) VALUES ('QA-CUST',N'QA Customer');
INSERT dbo.Categories(CategoryName) VALUES (N'Kiểm thử');
SET @Category=SCOPE_IDENTITY();
SELECT @Unit=UnitId FROM dbo.Units WHERE UnitName=N'Piece';
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES (@Category,@Unit,'QA-PROD',N'Hàng kiểm thử');
INSERT dbo.Employees(EmployeeCode,FullName) VALUES ('QA-OP',N'Nhân viên kho A');
SET @Employee=SCOPE_IDENTITY();
INSERT dbo.WarehouseEmployees(EmployeeId,WarehouseId) VALUES (@Employee,@A);
INSERT dbo.Users(EmployeeId,UserName,PasswordHash) SELECT @Employee,'operator',PasswordHash FROM dbo.Users WHERE UserName='admin';
IF @@ROWCOUNT<>1 THROW 52601,'Missing bootstrap admin.',1;
INSERT dbo.UserRoles(UserId,RoleId) VALUES (SCOPE_IDENTITY(),@Role);
INSERT dbo.Employees(EmployeeCode,FullName) VALUES ('QA-OP-B',N'Nhân viên kho B');
SET @Employee=SCOPE_IDENTITY();
INSERT dbo.WarehouseEmployees(EmployeeId,WarehouseId) VALUES (@Employee,@B);
INSERT dbo.Users(EmployeeId,UserName,PasswordHash) SELECT @Employee,'operator-b',PasswordHash FROM dbo.Users WHERE UserName='admin';
INSERT dbo.UserRoles(UserId,RoleId) VALUES (SCOPE_IDENTITY(),@Role);
INSERT dbo.Employees(EmployeeCode,FullName) VALUES ('QA-MANAGER',N'Quản lý hai kho');
SET @Employee=SCOPE_IDENTITY();
INSERT dbo.WarehouseEmployees(EmployeeId,WarehouseId) VALUES (@Employee,@A),(@Employee,@B);
INSERT dbo.Users(EmployeeId,UserName,PasswordHash) SELECT @Employee,'manager',PasswordHash FROM dbo.Users WHERE UserName='admin';
INSERT dbo.UserRoles(UserId,RoleId) VALUES (SCOPE_IDENTITY(),@Manager);
COMMIT;
PRINT 'Demo roles ready: admin / manager / operator (A) / operator-b (B). Password supplied at runtime.';

