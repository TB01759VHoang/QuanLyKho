SET NOCOUNT ON;
IF DB_NAME()<>'QuanLyKho_Integration_Demo' THROW 52800,'Wrong demo database.',1;
IF EXISTS(SELECT 1 FROM dbo.Products) THROW 52801,'Demo already has products; refusing to overwrite.',1;
INSERT dbo.Permissions(PermissionCode,PermissionName) VALUES
('CATALOG_READ',N'Xem danh mục'),('CATALOG_MANAGE',N'Quản lý danh mục'),('WAREHOUSE_READ',N'Xem kho và tồn'),
('PURCHASE_READ',N'Xem mua nhập'),('PURCHASE_WRITE',N'Lập đơn mua'),('PURCHASE_APPROVE',N'Duyệt đơn mua'),
('PRICES_VIEW',N'Xem đơn giá'),('IMPORT_RECEIVE',N'Lập nhập'),('IMPORT_INSPECT',N'Kiểm hàng'),('IMPORT_POST',N'Ghi sổ nhập'),
('SALES_READ',N'Xem bán xuất'),('SALES_WRITE',N'Lập đơn bán'),('SALES_APPROVE',N'Duyệt đơn bán'),('EXPORT_WRITE',N'Lập xuất'),('EXPORT_POST',N'Ghi sổ xuất'),
('DELIVERY_WRITE',N'Giao hàng'),('TRANSFER_WRITE',N'Lập chuyển'),('TRANSFER_POST',N'Ghi sổ chuyển'),('RETURN_WRITE',N'Lập trả'),('RETURN_POST',N'Ghi sổ trả'),
('COUNT_WRITE',N'Đếm kiểm kê'),('COUNT_APPROVE',N'Duyệt kiểm kê'),('COUNT_POST',N'Ghi sổ kiểm kê');
INSERT dbo.RolePermissions(RoleId,PermissionId) SELECT r.RoleId,p.PermissionId FROM dbo.Roles r CROSS JOIN dbo.Permissions p
 WHERE r.RoleName='Manager' OR (r.RoleName='Warehouse Staff' AND p.PermissionCode IN
 ('CATALOG_READ','CATALOG_MANAGE','WAREHOUSE_READ','PURCHASE_READ','PURCHASE_WRITE','PRICES_VIEW','SALES_READ','IMPORT_RECEIVE','IMPORT_INSPECT','EXPORT_WRITE','DELIVERY_WRITE','TRANSFER_WRITE','RETURN_WRITE','COUNT_WRITE'));
INSERT dbo.Warehouses(WarehouseCode,WarehouseName,Address) VALUES
('KHO-000001',N'Kho trung tâm Hà Nội',N'Khu kho vận Long Biên, Hà Nội'),
('KHO-000002',N'Kho phân phối Đà Nẵng',N'Khu kho vận Liên Chiểu, Đà Nẵng');
INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES (1,N'Khu hàng văn phòng'),(1,N'Khu kiểm tra chất lượng'),(2,N'Khu hàng phân phối');
INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES (1,1,'KE-000001'),(2,1,'KE-000002'),(3,2,'KE-000003');
INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode,IsQuarantine) VALUES (1,1,'VT-000001',0),(1,1,'VT-000002',0),(2,1,'VT-000003',1),(3,2,'VT-000004',0);
INSERT dbo.WarehouseEmployees(EmployeeId,WarehouseId) VALUES (2,1),(2,2),(3,1),(4,2);
UPDATE dbo.Units SET UnitName=CASE UnitId WHEN 1 THEN N'Cái' WHEN 2 THEN N'Hộp' WHEN 3 THEN N'Thùng' ELSE N'Kg' END;
INSERT dbo.Units(UnitName) VALUES (N'Ram'),(N'Cuộn'),(N'Quyển'),(N'Tập');
INSERT dbo.Categories(CategoryName) VALUES (N'Giấy và sổ'),(N'Bút và mực'),(N'Dụng cụ văn phòng'),(N'Bao bì và lưu trữ');
INSERT dbo.Suppliers(SupplierCode,SupplierName,Email) VALUES
('NCC-000001',N'Công ty Văn phòng phẩm Minh An','minhan@example.test'),
('NCC-000002',N'Công ty Giấy Bình Minh','binhminh@example.test'),
('NCC-000003',N'Nhà phân phối Thiên Phúc','thienphuc@example.test');
INSERT dbo.Customers(CustomerCode,CustomerName,Email) VALUES
('KH-000001',N'Nhà sách Hương Việt','huongviet@example.test'),
('KH-000002',N'Công ty Thương mại An Phát','anphat@example.test'),
('KH-000003',N'Đại lý Văn phòng phẩm Hòa Bình','hoabinh@example.test'),
('KH-000004',N'Cửa hàng Sách & Bút Đà Nẵng','sachbut@example.test'),
('KH-000005',N'Công ty Dịch vụ Thành Công','thanhcong@example.test');
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (1,5,'SP-000001',N'Giấy in A4 80gsm',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (2,2,'SP-000002',N'Bút bi xanh 0,7mm hộp 20 cây',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (3,8,'SP-000003',N'Bìa hồ sơ A4',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (4,7,'SP-000004',N'Sổ tay bìa cứng A5',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (1,6,'SP-000005',N'Băng keo trong 48mm',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (2,1,'SP-000006',N'Mực máy in đen',20);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (3,1,'SP-000007',N'Kéo văn phòng 21cm',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (4,2,'SP-000008',N'Kẹp giấy 32mm',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (1,1,'SP-000009',N'Bút dạ quang vàng',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (2,8,'SP-000010',N'Phong bì thư A5',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (3,8,'SP-000011',N'Giấy ghi chú 76×76mm',30);
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName,MinStock) VALUES (4,1,'SP-000012',N'File còng A4 7cm',30);

UPDATE dbo.Products SET MinStock=CASE ProductId WHEN 1 THEN 50 WHEN 2 THEN 50 WHEN 4 THEN 10 WHEN 6 THEN 20 ELSE 0 END;
DECLARE @day char(8)=CONVERT(char(8),DATEADD(hour,7,SYSUTCDATETIME()),112),@po int,@il int,@check int,@receipt int,@so int,@ed int,@export int,@delivery int,@n int,@request uniqueidentifier,@code varchar(30);
-- Receive 12 real catalogue items via purchase -> inspection -> posting.
SET @n=NEXT VALUE FOR dbo.Seq_Code_PO;SET @code='DM-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES(@code,1,1,'APPROVED');SET @po=SCOPE_IDENTITY();
INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) SELECT @po,ProductId,CASE WHEN ProductId=6 THEN 12 ELSE 200 END,CASE ProductId WHEN 1 THEN 68000 WHEN 2 THEN 45000 WHEN 6 THEN 230000 ELSE 18000 END FROM dbo.Products;
SET @n=NEXT VALUE FOR dbo.Seq_Code_IN;SET @code='PN-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status) VALUES(@code,@po,1,1,3,'CHECKING');SET @receipt=SCOPE_IDENTITY();
INSERT dbo.ImportDetails(ImportId,ProductId,PurchaseOrderId,OrderDetailId,LocationId,WarehouseId,Quantity,UnitCost)
SELECT @receipt,ProductId,@po,OrderDetailId,1,1,Quantity,UnitPrice FROM dbo.PurchaseOrderDetails WHERE PurchaseOrderId=@po;
INSERT dbo.ImportChecks(ImportId,CheckedBy,Result,Note) VALUES(@receipt,3,'PASS',N'Đủ số lượng, bao bì nguyên vẹn.');SET @check=SCOPE_IDENTITY();
INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity) SELECT @check,@receipt,ImportDetailId,Quantity,0 FROM dbo.ImportDetails WHERE ImportId=@receipt;
SET @request=NEWID();EXEC dbo.PostStockDocument @request,'IMPORT',@receipt,3;
-- A partially shipped customer order.
SET @n=NEXT VALUE FOR dbo.Seq_Code_SO;SET @code='DB-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,1,1,'APPROVED');SET @so=SCOPE_IDENTITY();
INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@so,1,40,82000),(@so,2,20,60000);
SET @n=NEXT VALUE FOR dbo.Seq_Code_OUT;SET @code='PX-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.ExportReceipts(ExportCode,SalesOrderId,WarehouseId,CustomerId,CreatedBy,Status) VALUES(@code,@so,1,1,3,'APPROVED');SET @export=SCOPE_IDENTITY();
INSERT dbo.ExportDetails(ExportId,ProductId,SalesOrderId,SalesOrderDetailId,LocationId,WarehouseId,Quantity)
SELECT @export,ProductId,@so,SalesOrderDetailId,1,1,CASE ProductId WHEN 1 THEN 20 ELSE 10 END FROM dbo.SalesOrderDetails WHERE SalesOrderId=@so;
SET @request=NEWID();EXEC dbo.PostStockDocument @request,'EXPORT',@export,3;
SET @n=NEXT VALUE FOR dbo.Seq_Code_DEL;SET @code='GH-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.Deliveries(ExportId,DeliveryCode,DeliveryAddress,DeliveryStatus,DeliveryDate) VALUES(@export,@code,N'Điểm nhận hàng Nhà sách Hương Việt, Hà Nội','DELIVERED',CONVERT(date,SYSUTCDATETIME()));SET @delivery=SCOPE_IDENTITY();
INSERT dbo.DeliveryDetails(DeliveryId,ExportId,ExportDetailId,Quantity) SELECT @delivery,@export,ExportDetailId,Quantity FROM dbo.ExportDetails WHERE ExportId=@export;
-- Transfer stock to the distribution warehouse.
SET @n=NEXT VALUE FOR dbo.Seq_Code_TR;SET @code='CK-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.StockTransfers(TransferCode,FromWarehouseId,ToWarehouseId,CreatedBy,Status) VALUES(@code,1,2,2,'APPROVED');SET @il=SCOPE_IDENTITY();
INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity) VALUES(@il,1,2,1,1,4,30),(@il,1,2,2,1,4,30),(@il,1,2,4,1,4,25);
SET @request=NEWID();EXEC dbo.PostStockDocument @request,'TRANSFER',@il,2;
-- A receipt waiting for inspection.
SET @n=NEXT VALUE FOR dbo.Seq_Code_PO;SET @code='DM-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES(@code,2,1,'APPROVED');SET @po=SCOPE_IDENTITY();
INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) VALUES(@po,1,80,68000),(@po,6,30,230000);
SET @n=NEXT VALUE FOR dbo.Seq_Code_IN;SET @code='PN-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status) VALUES(@code,@po,1,2,3,'CHECKING');SET @receipt=SCOPE_IDENTITY();
INSERT dbo.ImportDetails(ImportId,ProductId,PurchaseOrderId,OrderDetailId,LocationId,WarehouseId,Quantity,UnitCost) SELECT @receipt,ProductId,@po,OrderDetailId,2,1,Quantity,UnitPrice FROM dbo.PurchaseOrderDetails WHERE PurchaseOrderId=@po;
-- Another order ready to pick and post, leaving work on the dashboard.
SET @n=NEXT VALUE FOR dbo.Seq_Code_SO;SET @code='DB-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,2,1,'APPROVED');SET @so=SCOPE_IDENTITY();
INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@so,3,15,28000);
SET @n=NEXT VALUE FOR dbo.Seq_Code_OUT;SET @code='PX-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.ExportReceipts(ExportCode,SalesOrderId,WarehouseId,CustomerId,CreatedBy,Status) VALUES(@code,@so,1,2,3,'APPROVED');SET @export=SCOPE_IDENTITY();
INSERT dbo.ExportDetails(ExportId,ProductId,SalesOrderId,SalesOrderDetailId,LocationId,WarehouseId,Quantity) SELECT @export,3,@so,SalesOrderDetailId,1,1,15 FROM dbo.SalesOrderDetails WHERE SalesOrderId=@so;
SET @n=NEXT VALUE FOR dbo.Seq_Code_SO;SET @code='DB-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,4,2,'NEW');SET @so=SCOPE_IDENTITY();
INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@so,4,10,42000);
IF EXISTS(SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId EXCEPT SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.Stock) THROW 52802,'Ledger mismatch.',1;
DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;
PRINT 'Commercial sample data ready.';



