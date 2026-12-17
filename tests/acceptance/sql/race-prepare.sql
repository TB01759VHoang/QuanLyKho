
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]%' THROW 52500,'Wrong integration database.',1;
DECLARE @A int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
 @Location int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'),
 @Employee int=(SELECT EmployeeId FROM dbo.Users WHERE UserName='admin'),
 @Supplier int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='QA-SUP'),
 @Customer int=(SELECT TOP 1 CustomerId FROM dbo.Customers ORDER BY CustomerId),
 @Product int,@Import int,@Line int,@Check int,@Order int,@OrderLine int,@Export int,@Request uniqueidentifier=NEWID();
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName)
SELECT TOP 1 CategoryId,UnitId,'RACE-$(Tag)',N'Concurrent stock fixture' FROM dbo.Products WHERE ProductCode='QA-PROD';
SET @Product=SCOPE_IDENTITY();
INSERT dbo.ImportReceipts(ImportCode,WarehouseId,SupplierId,CreatedBy,Status)
VALUES ('RI-$(Tag)',@A,@Supplier,@Employee,'CHECKING');
SET @Import=SCOPE_IDENTITY();
INSERT dbo.ImportDetails(ImportId,ProductId,LocationId,WarehouseId,Quantity,UnitCost)
VALUES (@Import,@Product,@Location,@A,10,100);
SET @Line=SCOPE_IDENTITY();
INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES (@Import,@Employee,'PASS');
SET @Check=SCOPE_IDENTITY();
INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity)
VALUES (@Check,@Import,@Line,10,0);
EXEC dbo.PostStockDocument @Request,'IMPORT',@Import,@Employee;
INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES ('RO-$(Tag)',@Customer,@A,'APPROVED');
SET @Order=SCOPE_IDENTITY();
INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES (@Order,@Product,40,150);
SET @OrderLine=SCOPE_IDENTITY();
DECLARE @Index int=1;
WHILE @Index<=3
BEGIN
    INSERT dbo.ExportReceipts(ExportCode,SalesOrderId,WarehouseId,CustomerId,CreatedBy,Status)
    VALUES ('RE-$(Tag)-'+CONVERT(varchar(1),@Index),@Order,@A,@Customer,@Employee,'APPROVED');
    SET @Export=SCOPE_IDENTITY();
    INSERT dbo.ExportDetails(ExportId,ProductId,SalesOrderId,SalesOrderDetailId,LocationId,WarehouseId,Quantity)
    VALUES (@Export,@Product,@Order,@OrderLine,@Location,@A,CASE WHEN @Index=3 THEN 11 ELSE 8 END);
    SET @Index+=1;
END;
-- Excess export fails without changing source stock or status.
SET @Request=NEWID();
BEGIN TRY
 EXEC dbo.PostStockDocument @Request,'EXPORT',@Export,@Employee;
 THROW 52501,'Export over stock succeeded.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51118 THROW; END CATCH;
IF EXISTS(SELECT 1 FROM dbo.StockPostings WHERE ExportId=@Export) THROW 52502,'Failed export left a posting.',1;
IF (SELECT Status FROM dbo.ExportReceipts WHERE ExportId=@Export)<>'APPROVED' THROW 52503,'Failed export changed status.',1;
PRINT 'OUT-02 insufficient stock rejected; TX-02 stock posting rollback passed';


