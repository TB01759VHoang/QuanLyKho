-- Synthetic migration fixture, only in a fresh, dedicated lot rehearsal copy.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52920,'Dedicated lot rehearsal database required.',1;
IF EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseCode IN ('QA-A','QA-B'))
    THROW 52921,'Fixture already exists; do not replay a partial fixture.',1;
IF OBJECT_ID('dbo.TransferLineProgress','V') IS NULL OR OBJECT_ID('dbo.ReceiptAllocations','V') IS NULL
    THROW 52922,'Migrations through 011 required.',1;
DECLARE @a int,@b int,@area int,@shelf int,@la int,@lq int,@lb int,@employee int,
    @product int,@category int,@unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),
    @supplier int,@customer int,@receipt int,@line int,@check int,@transfer int,
    @order int,@orderLine int,@request uniqueidentifier;
IF @unit IS NULL THROW 52923,'Source copy must contain a base unit.',1;
INSERT dbo.Warehouses(WarehouseCode,WarehouseName) VALUES('QA-A',N'Lot rehearsal A');
SET @a=SCOPE_IDENTITY();
INSERT dbo.Warehouses(WarehouseCode,WarehouseName) VALUES('QA-B',N'Lot rehearsal B');
SET @b=SCOPE_IDENTITY();
INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES(@a,N'Lot rehearsal');
SET @area=SCOPE_IDENTITY();
INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES(@area,@a,'QA-A-RACK');
SET @shelf=SCOPE_IDENTITY();
INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode,IsQuarantine) VALUES(@shelf,@a,'QA-A1',0);
SET @la=SCOPE_IDENTITY();
INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode,IsQuarantine) VALUES(@shelf,@a,'QA-A-Q',1);
SET @lq=SCOPE_IDENTITY();
INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES(@b,N'Lot rehearsal B');
SET @area=SCOPE_IDENTITY();
INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES(@area,@b,'QA-B-RACK');
SET @shelf=SCOPE_IDENTITY();
INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode) VALUES(@shelf,@b,'QA-B1');
SET @lb=SCOPE_IDENTITY();
INSERT dbo.Employees(EmployeeCode,FullName) VALUES('QA-MANAGER',N'Lot rehearsal manager');
SET @employee=SCOPE_IDENTITY();
INSERT dbo.WarehouseEmployees(EmployeeId,WarehouseId) VALUES(@employee,@a),(@employee,@b);
INSERT dbo.Categories(CategoryName) VALUES(N'Lot rehearsal fixture');
SET @category=SCOPE_IDENTITY();
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES(@category,@unit,'QA-PROD',N'Lot opening fixture');
SET @product=SCOPE_IDENTITY();
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES
    (@category,@unit,'LOT-EXP',N'Expiry policy fixture'),(@category,@unit,'LOT-EMPTY',N'Zero opening fixture'),
    (@category,@unit,'LOT-OTHER',N'Wrong product fixture'),(@category,@unit,'LOT-INACTIVE',N'Inactive fixture');
UPDATE dbo.Products SET IsActive=0 WHERE ProductCode='LOT-INACTIVE';
INSERT dbo.Suppliers(SupplierCode,SupplierName) VALUES('LOT-SUP',N'Lot rehearsal supplier');
SET @supplier=SCOPE_IDENTITY();
INSERT dbo.Customers(CustomerCode,CustomerName) VALUES('LOT-CUST',N'Lot rehearsal customer');
SET @customer=SCOPE_IDENTITY();

-- Generate physical stock through the existing posting procedure, including quarantine.
INSERT dbo.ImportReceipts(ImportCode,WarehouseId,SupplierId,CreatedBy,Status)
VALUES('LOT-IN-A',@a,@supplier,@employee,'CHECKING');
SET @receipt=SCOPE_IDENTITY();
INSERT dbo.ImportDetails(ImportId,ProductId,LocationId,WarehouseId,Quantity,UnitCost)
VALUES(@receipt,@product,@la,@a,35,123.45);
SET @line=SCOPE_IDENTITY();
INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES(@receipt,@employee,'PARTIAL');
SET @check=SCOPE_IDENTITY();
INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity,QuarantineLocationId)
VALUES(@check,@receipt,@line,30,5,@lq);
SET @request=NEWID();
EXEC dbo.PostStockDocument @request,'IMPORT',@receipt,@employee;
EXEC dbo.PostStockDocument @request,'IMPORT',@receipt,@employee;
INSERT dbo.ImportReceipts(ImportCode,WarehouseId,SupplierId,CreatedBy,Status)
VALUES('LOT-IN-B',@b,@supplier,@employee,'CHECKING');
SET @receipt=SCOPE_IDENTITY();
INSERT dbo.ImportDetails(ImportId,ProductId,LocationId,WarehouseId,Quantity,UnitCost)
VALUES(@receipt,@product,@lb,@b,20,123.45);
SET @line=SCOPE_IDENTITY();
INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES(@receipt,@employee,'PASS');
SET @check=SCOPE_IDENTITY();
INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity)
VALUES(@check,@receipt,@line,20,0);
SET @request=NEWID();
EXEC dbo.PostStockDocument @request,'IMPORT',@receipt,@employee;

-- Two dispatched transfers leave real pending movement in both directions.
INSERT dbo.StockTransfers(TransferCode,FromWarehouseId,ToWarehouseId,CreatedBy,Status)
VALUES('LOT-TR-A-B',@a,@b,@employee,'APPROVED');
SET @transfer=SCOPE_IDENTITY();
INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
VALUES(@transfer,@a,@b,@product,@la,@lb,4);
SET @request=NEWID();
EXEC dbo.PostStockDocument @request,'TRANSFER_SHIP',@transfer,@employee,@MovementWarehouseId=@a;
INSERT dbo.StockTransfers(TransferCode,FromWarehouseId,ToWarehouseId,CreatedBy,Status)
VALUES('LOT-TR-B-A',@b,@a,@employee,'APPROVED');
SET @transfer=SCOPE_IDENTITY();
INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
VALUES(@transfer,@b,@a,@product,@lb,@la,2);
SET @request=NEWID();
EXEC dbo.PostStockDocument @request,'TRANSFER_SHIP',@transfer,@employee,@MovementWarehouseId=@b;
INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES('LOT-SO',@customer,@a,'APPROVED');
SET @order=SCOPE_IDENTITY();
INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@product,7,150.75);
SET @orderLine=SCOPE_IDENTITY();
INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES(@orderLine,7);
IF (SELECT SUM(Quantity) FROM dbo.Stock WHERE WarehouseId=@a AND ProductId=@product)<>31
    OR (SELECT SUM(Quantity) FROM dbo.Stock WHERE WarehouseId=@b AND ProductId=@product)<>18
    OR (SELECT Held FROM dbo.SalesAvailability WHERE WarehouseId=@a AND ProductId=@product)<>7
    THROW 52924,'Fixture balances do not match posted movements.',1;
PRINT 'PASS LOT-FIXTURE physical A=31 (quarantine=5), B=18; held A=7; transit A->B=4, B->A=2';
