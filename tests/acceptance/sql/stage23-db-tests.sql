
SET NOCOUNT ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]%' THROW 52300,'Wrong integration database.',1;
DECLARE @Tag varchar(12)=LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12),
    @A int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @B int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B'),
    @Employee int=(SELECT EmployeeId FROM dbo.Users WHERE UserName='admin'),
    @Supplier int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='QA-SUP'),
    @Product int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='QA-PROD'),
    @Location int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'),
    @OtherProduct int, @Order int, @OrderLine int, @Import int, @ImportLine int, @Check int,
    @Request uniqueidentifier=NEWID(), @Before decimal(18,2);

IF NOT EXISTS (SELECT 1 FROM dbo.WarehouseAreas WHERE WarehouseId=@B)
BEGIN
    DECLARE @Area int,@Shelf int;
    INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES (@B,N'QA B');
    SET @Area=SCOPE_IDENTITY();
    INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES (@Area,@B,'QA-B-RACK');
    SET @Shelf=SCOPE_IDENTITY();
    INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode) VALUES (@Shelf,@B,'QA-B1');
END;
SELECT @Before=Quantity FROM dbo.Stock WHERE WarehouseId=@A AND LocationId=@Location AND ProductId=@Product;
INSERT dbo.Products (CategoryId,UnitId,ProductCode,ProductName)
SELECT CategoryId,UnitId,'X-'+@Tag,N'Wrong SKU fixture' FROM dbo.Products WHERE ProductId=@Product;
SET @OtherProduct=SCOPE_IDENTITY();
INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES ('T-PO-'+@Tag,@Supplier,@A,'APPROVED');
SET @Order=SCOPE_IDENTITY();
INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) VALUES (@Order,@Product,12,100);
SET @OrderLine=SCOPE_IDENTITY();
INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status)
VALUES ('T-IN-'+@Tag,@Order,@A,@Supplier,@Employee,'CHECKING');
SET @Import=SCOPE_IDENTITY();

BEGIN TRY
    INSERT dbo.ImportDetails(ImportId,ProductId,PurchaseOrderId,OrderDetailId,LocationId,WarehouseId,Quantity,UnitCost)
    VALUES (@Import,@OtherProduct,@Order,@OrderLine,@Location,@A,1,100);
    THROW 52301,'Wrong order SKU accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() <> 547 THROW; END CATCH;
DECLARE @WrongLocation int=(SELECT TOP 1 LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@B);
BEGIN TRY
    INSERT dbo.ImportDetails(ImportId,ProductId,PurchaseOrderId,OrderDetailId,LocationId,WarehouseId,Quantity,UnitCost)
    VALUES (@Import,@Product,@Order,@OrderLine,@WrongLocation,@A,1,100);
    THROW 52302,'Wrong warehouse location accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() <> 547 THROW; END CATCH;

INSERT dbo.ImportDetails(ImportId,ProductId,PurchaseOrderId,OrderDetailId,LocationId,WarehouseId,Quantity,UnitCost)
VALUES (@Import,@Product,@Order,@OrderLine,@Location,@A,10,100);
SET @ImportLine=SCOPE_IDENTITY();
INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES (@Import,@Employee,'PASS');
SET @Check=SCOPE_IDENTITY();
INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity)
VALUES (@Check,@Import,@ImportLine,10,0);
EXEC dbo.PostStockDocument @Request,'IMPORT',@Import,@Employee;
EXEC dbo.PostStockDocument @Request,'IMPORT',@Import,@Employee;

DECLARE @FirstImport int=@Import;
INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status)
VALUES ('T-IN2-'+@Tag,@Order,@A,@Supplier,@Employee,'CHECKING');
SET @Import=SCOPE_IDENTITY();
INSERT dbo.ImportDetails(ImportId,ProductId,PurchaseOrderId,OrderDetailId,LocationId,WarehouseId,Quantity,UnitCost)
VALUES (@Import,@Product,@Order,@OrderLine,@Location,@A,3,100);
SET @ImportLine=SCOPE_IDENTITY();
INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES (@Import,@Employee,'PASS');
SET @Check=SCOPE_IDENTITY();
INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity)
VALUES (@Check,@Import,@ImportLine,3,0);
SET @Request=NEWID();
BEGIN TRY
    EXEC dbo.PostStockDocument @Request,'IMPORT',@Import,@Employee;
    THROW 52303,'Cumulative excess receipt accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() <> 51109 THROW; END CATCH;
IF EXISTS (SELECT 1 FROM dbo.StockPostings WHERE ImportId=@Import) THROW 52304,'Failed receipt retained posting.',1;
IF (SELECT Status FROM dbo.ImportReceipts WHERE ImportId=@Import)<>'CHECKING' THROW 52305,'Failed receipt retained status.',1;
IF (SELECT Quantity FROM dbo.Stock WHERE WarehouseId=@A AND LocationId=@Location AND ProductId=@Product) <> @Before+10
    THROW 52306,'Receipt retry or rollback changed balance.',1;
IF (SELECT COUNT(*) FROM dbo.StockPostings WHERE ImportId=@FirstImport)<>1
    THROW 52307,'Duplicate receipt posting.',1;
PRINT 'IN-02 wrong SKU, wrong warehouse, cumulative excess passed';
PRINT 'TX-01 receipt retry passed; TX-02 rollback of posting, status and balance passed';

DECLARE @BadDelivery int, @ExistingExport int=(SELECT TOP 1 ExportId FROM dbo.StockPostings WHERE ExportId IS NOT NULL),
 @ExistingLine int, @SecondExport int=(SELECT TOP 1 ExportId FROM dbo.StockPostings WHERE ExportId IS NOT NULL ORDER BY ExportId DESC);
SELECT TOP 1 @ExistingLine=ExportDetailId FROM dbo.ExportDetails WHERE ExportId=@ExistingExport;
IF @ExistingExport=@SecondExport THROW 52308,'Need two exported receipts for delivery test.',1;
INSERT dbo.Deliveries(ExportId,DeliveryCode,DeliveryAddress) VALUES (@SecondExport,'T-DEL-'+@Tag,N'Fixture');
SET @BadDelivery=SCOPE_IDENTITY();
BEGIN TRY
    INSERT dbo.DeliveryDetails(DeliveryId,ExportId,ExportDetailId,Quantity)
    VALUES (@BadDelivery,@SecondExport,@ExistingLine,1);
    THROW 52309,'Delivery accepted a line from another export.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'DELIVERY-01 wrong export line rejected by composite FK';
DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;


