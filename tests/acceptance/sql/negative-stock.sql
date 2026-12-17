SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]%' THROW 52600,'Wrong database.',1;
DECLARE @A int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
 @B int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B'),
 @L int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'),
 @LB int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-B1'),
 @Q int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A-Q'),
 @E int=(SELECT EmployeeId FROM dbo.Users WHERE UserName='admin'),
 @P int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='QA-PROD'),
 @S int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='QA-SUP'),
 @S2 int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='QA-SUP-OTHER'),
 @C int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='QA-CUST'),
 @Tag varchar(12)=LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12),
 @T int,@I int,@IL int,@R int,@OtherP int,@Out int,@Request uniqueidentifier=NEWID(),@Before decimal(18,2),@Hist bigint;
SELECT @Before=COALESCE(SUM(Quantity),0) FROM dbo.Stock WHERE ProductId=@P;
SELECT @Hist=COUNT_BIG(*) FROM dbo.StockHistory WHERE ProductId=@P;
INSERT dbo.ExportReceipts(ExportCode,WarehouseId,CustomerId,CreatedBy,Status)
VALUES ('Q-OUT-'+@Tag,@A,@C,@E,'APPROVED');
SET @Out=SCOPE_IDENTITY();
INSERT dbo.ExportDetails(ExportId,ProductId,WarehouseId,LocationId,Quantity)
VALUES (@Out,@P,@A,@Q,1);
BEGIN TRY
 EXEC dbo.PostStockDocument @Request,'EXPORT',@Out,@E;
 THROW 52602,'Quarantine export accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51107 THROW; END CATCH;
IF EXISTS(SELECT 1 FROM dbo.StockPostings WHERE ExportId=@Out) THROW 52603,'Failed export left posting.',1;
IF (SELECT Status FROM dbo.ExportReceipts WHERE ExportId=@Out)<>'APPROVED' THROW 52604,'Failed export changed status.',1;
IF (SELECT COALESCE(SUM(Quantity),0) FROM dbo.Stock WHERE ProductId=@P)<>@Before OR
 (SELECT COUNT_BIG(*) FROM dbo.StockHistory WHERE ProductId=@P)<>@Hist THROW 52605,'Failed export changed stock/history.',1;
PRINT 'OUT-02 quarantine export rejected; TX-02 no posting, history, balance or completion left over.';

INSERT dbo.StockTransfers(TransferCode,FromWarehouseId,ToWarehouseId,CreatedBy,Status) VALUES ('BAD-MOVE-'+@Tag,@A,@B,@E,'APPROVED');
SET @T=SCOPE_IDENTITY();
BEGIN TRY
 INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
 VALUES (@T,@A,@B,@P,@LB,@LB,1);
 THROW 52606,'Wrong source location accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
BEGIN TRY
 INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
 VALUES (@T,@A,@B,@P,@L,@L,1);
 THROW 52607,'Wrong destination location accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'TRANSFER-01 wrong source and destination warehouse locations rejected.';
BEGIN TRY
 INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode)
 SELECT TOP 1 ShelfId,@B,'BAD-LOC-'+@Tag FROM dbo.WarehouseShelves WHERE WarehouseId=@A;
 THROW 52608,'Shelf assigned to wrong warehouse accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'MD-01 wrong shelf/warehouse rejected.';

SELECT TOP 1 @I=i.ImportId,@IL=d.ImportDetailId FROM dbo.ImportReceipts i JOIN dbo.ImportDetails d ON d.ImportId=i.ImportId WHERE i.Status='COMPLETED' AND d.ProductId=@P;
IF @I IS NULL THROW 52609,'Need posted receipt fixture.',1;
BEGIN TRY
 INSERT dbo.PurchaseReturns(ReturnCode,SupplierId,ImportId,WarehouseId,CreatedBy,Status)
 VALUES ('BAD-SUP-'+@Tag,@S2,@I,@A,@E,'APPROVED');
 THROW 52610,'Wrong supplier accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) SELECT CategoryId,UnitId,'BADSKU-'+@Tag,N'Wrong return SKU' FROM dbo.Products WHERE ProductId=@P;
SET @OtherP=SCOPE_IDENTITY();
INSERT dbo.PurchaseReturns(ReturnCode,SupplierId,ImportId,WarehouseId,CreatedBy,Status)
VALUES ('BAD-SKU-'+@Tag,@S,@I,@A,@E,'APPROVED');
SET @R=SCOPE_IDENTITY();
BEGIN TRY
 INSERT dbo.PurchaseReturnDetails(PurchaseReturnId,ProductId,WarehouseId,LocationId,ImportId,ImportDetailId,Quantity)
 VALUES (@R,@OtherP,@A,@L,@I,@IL,1);
 THROW 52611,'Wrong return SKU accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'RETURN-02 wrong supplier and SKU rejected by composite foreign keys.';

IF EXISTS(SELECT 1 FROM dbo.StockHistory h JOIN dbo.StockPostings p ON p.PostingId=h.PostingId WHERE p.TransferId IS NOT NULL GROUP BY p.TransferId,h.ProductId HAVING SUM(QuantityChange)<>0)
 THROW 52612,'Transfer does not net to zero.',1;
DECLARE @Count int,@CountLine int,@Adjustment int,@Current decimal(18,2)=
 (SELECT Quantity FROM dbo.Stock WHERE WarehouseId=@A AND LocationId=@L AND ProductId=@P);
INSERT dbo.StockChecks(CheckCode,WarehouseId,CreatedBy,Status) VALUES ('RECOVER-'+@Tag,@A,@E,'APPROVED');
SET @Count=SCOPE_IDENTITY();
INSERT dbo.StockCheckDetails(StockCheckId,ProductId,WarehouseId,LocationId,SystemQuantity,ActualQuantity)
 VALUES (@Count,@P,@A,@L,@Current,@Current+1);
SET @CountLine=SCOPE_IDENTITY();
INSERT dbo.StockAdjustments(AdjustmentCode,StockCheckId,WarehouseId,Reason,CreatedBy,Status)
 VALUES ('RECOVER-'+@Tag,@Count,@A,N'Recovery fixture',@E,'APPROVED');
SET @Adjustment=SCOPE_IDENTITY();
INSERT dbo.StockAdjustmentDetails(AdjustmentId,StockCheckId,StockCheckDetailId,ProductId,WarehouseId,LocationId,QuantityChange)
 VALUES (@Adjustment,@Count,@CountLine,@P,@A,@L,1);
SET @Request=NEWID();
EXEC dbo.PostStockDocument @Request,'ADJUST',@Adjustment,@E;
IF (SELECT Status FROM dbo.StockChecks WHERE StockCheckId=@Count)<>'APPROVED' THROW 52613,'Unexpected recovery fixture state.',1;
PRINT 'Prepared count recovery case (posting completed, count not closed).';
DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;
IF EXISTS(SELECT 1 FROM sys.foreign_keys WHERE is_disabled=1 OR is_not_trusted=1) THROW 52614,'Untrusted foreign keys.',1;


