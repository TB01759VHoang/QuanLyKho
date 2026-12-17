-- Helper-level transaction tests only, NOT full PostStockDocument/HTTP acceptance.
-- All fixture writes, temporary test activation and fault injection are rolled back.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52950,'Fresh session on an isolated lot integration copy required.',1;
IF OBJECT_ID('dbo.ApplyLotStockPosting','P') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    THROW 52951,'Migration 015 and intact trusted activation guard required.',1;
DECLARE @case int=1,@expected int,@actual int,@phase int,@code varchar(30),@request uniqueidentifier,@draft uniqueidentifier,
    @w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @supplier int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='LOT-SUP'),@unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),
    @category int=(SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),
    @g int,@q int,@product int,@order int,@ol int,@receipt int,@detail int,@check int,@posting bigint,@lock int,
    @qty decimal(18,2),@good decimal(18,2),@bad decimal(18,2),@aGood decimal(18,2),@bGood decimal(18,2),@opening decimal(18,2),@existingLot int;
SELECT @g=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1';
SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q';
IF @w IS NULL OR @e IS NULL OR @supplier IS NULL OR @unit IS NULL OR @category IS NULL OR @g IS NULL OR @q IS NULL
    THROW 52952,'Synthetic R2 fixture required.',1;
WHILE @case<=9
BEGIN
    SET @expected=CASE @case WHEN 1 THEN 0 WHEN 2 THEN 51508 WHEN 3 THEN 51508
        WHEN 4 THEN 51510 WHEN 5 THEN 51511 WHEN 6 THEN 51505 WHEN 7 THEN 51507 ELSE 0 END;
    SET @actual=0; SET @phase=0; SET @request=NEWID(); SET @draft=NEWID();
    SET @code='LP-'+LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12);
    SET @qty=CASE WHEN @case>=8 THEN .04 ELSE 10 END;SET @good=CASE WHEN @case>=8 THEN .03 ELSE 9 END;
    SET @bad=CASE WHEN @case>=8 THEN .01 ELSE 1 END;SET @aGood=CASE WHEN @case>=8 THEN .02 ELSE 6 END;
    SET @bGood=CASE WHEN @case>=8 THEN .01 ELSE 3 END;SET @opening=CASE WHEN @case=9 THEN .01 ELSE 0 END;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52953,'Cannot acquire fixture lock.',1;
        INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES(@category,@unit,@code,N'Rollback-only lot posting fixture');
        SET @product=SCOPE_IDENTITY();
        INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired,TrackingEnabled) VALUES(@product,1,0);
        INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
            VALUES(NEWID(),@w,@product,1,@e,@opening,0,0,0);
        INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES(@code,@supplier,@w,'APPROVED');
        SET @order=SCOPE_IDENTITY();
        INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@product,@qty,100);
        SET @ol=SCOPE_IDENTITY();
        INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status)
            VALUES(@code,@order,@w,@supplier,@e,'CHECKING');
        SET @receipt=SCOPE_IDENTITY();
        INSERT dbo.ImportDetails(ImportId,PurchaseOrderId,OrderDetailId,ProductId,WarehouseId,LocationId,Quantity,UnitCost)
            VALUES(@receipt,@order,@ol,@product,@w,@g,@qty,100);
        SET @detail=SCOPE_IDENTITY();
        INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES(@receipt,@e,'PARTIAL'); SET @check=SCOPE_IDENTITY();
        INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity,QuarantineLocationId)
            VALUES(@check,@receipt,@detail,@good,@bad,@q);
        IF @case<>7
        BEGIN
            INSERT dbo.LotReceiptDrafts(RequestId,ImportId,WarehouseId,ImportCheckId,Revision,ExpectedRevision,EmployeeId,RequestHash,LineCount)
                VALUES(@draft,@receipt,@w,@check,1,0,@e,REPLICATE('A',64),2);
            INSERT dbo.LotReceiptDraftLines(RequestId,ImportId,WarehouseId,ImportDetailId,ProductId,LotCode,ManufactureDate,ExpiryDate,
                GoodLocationId,QuarantineLocationId,GoodQuantity,BadQuantity,UnitFactor,ApprovedUnitPrice)
            VALUES(@draft,@receipt,@w,@detail,@product,N'A','20260101','20271130',@g,NULL,@aGood,0,1,100),
                (@draft,@receipt,@w,@detail,@product,N'B','20260101','20271231',@g,@q,@bGood,@bad,1,100);
        END;
        IF @case=2 UPDATE dbo.LotReceiptDraftLines SET GoodQuantity=5 WHERE RequestId=@draft AND LotCode=N'A';
        IF @case=3 UPDATE dbo.LotReceiptDraftLines SET UnitFactor=2 WHERE RequestId=@draft;
        IF @case=4 INSERT dbo.InventoryLots(ProductId,LotCode,ManufactureDate,ExpiryDate,IsVerified)
            VALUES(@product,N'A','20260101','20281130',1);
        IF @case=9
        BEGIN
            INSERT dbo.InventoryLots(ProductId,LotCode,ManufactureDate,ExpiryDate,IsVerified) VALUES(@product,N'A','20260101','20271130',1);SET @existingLot=SCOPE_IDENTITY();
            INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) VALUES(@w,@g,@product,@opening);
            INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity) VALUES(@w,@g,@product,@existingLot,@opening);
        END;

        -- Deliberate TEST-ONLY activation inside this uncommitted, rollback-only fixture.
        -- No test commits; DDL rollback restores the CHECK even when the helper throws.
        ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
        UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
        INSERT dbo.StockPostings(RequestId,PostedBy,ImportId,ImportCheckId) VALUES(@request,@e,@receipt,@check);
        SET @posting=SCOPE_IDENTITY();
        SELECT h.WarehouseId,h.LocationId,h.ProductId,
            CONVERT(decimal(28,2),SUM(CASE WHEN h.QuantityChange<0 THEN -h.QuantityChange ELSE 0 END)) AS OutQty,
            CONVERT(decimal(28,2),SUM(CASE WHEN h.QuantityChange>0 THEN h.QuantityChange ELSE 0 END)) AS InQty
        INTO #StockDelta FROM dbo.StockHistory h WHERE PostingId=@posting GROUP BY h.WarehouseId,h.LocationId,h.ProductId;
        IF @case=5 UPDATE #StockDelta SET InQty=8 WHERE LocationId=@g; -- inject bad aggregate after valid draft
        UPDATE s SET Quantity=s.Quantity+d.InQty FROM dbo.Stock s JOIN #StockDelta d
            ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId;
        INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity)
            SELECT d.WarehouseId,d.LocationId,d.ProductId,d.InQty FROM #StockDelta d WHERE NOT EXISTS(
                SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId=d.WarehouseId AND s.LocationId=d.LocationId AND s.ProductId=d.ProductId);
        DECLARE @type varchar(20)=CASE WHEN @case=6 THEN 'UNSUPPORTED_TEST' ELSE 'IMPORT' END;
        SET @phase=1;
        EXEC dbo.ApplyLotStockPosting @posting,@type,@receipt,@check;
        SET @phase=2;
        IF @expected<>0 THROW 52954,'Expected helper rejection did not occur.',1;
        IF (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product)<>@qty+@opening
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId WHERE b.ProductId=@product AND l.LotCode=N'A')<>@aGood+@opening
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId WHERE b.ProductId=@product AND l.LotCode=N'B')<>@bGood+@bad
            OR (SELECT ISNULL(SUM(QuantityChange),-1) FROM dbo.LotStockHistory WHERE PostingId=@posting)<>@qty
            OR (SELECT COUNT(*) FROM dbo.LotStockHistory WHERE PostingId=@posting)<>3
            OR (SELECT COUNT(*) FROM dbo.ImportLotPostingLines WHERE PostingId=@posting)<>2
            THROW 52955,'Lot balances or frozen history do not match 6+4 / 9 good + 1 bad.',1;
        IF (SELECT ISNULL(SUM(b.Quantity),-1) FROM dbo.StockLotBalances b JOIN dbo.WarehouseLocations l ON l.LocationId=b.LocationId AND l.WarehouseId=b.WarehouseId
            WHERE b.ProductId=@product AND l.IsQuarantine=1)<>@bad
            THROW 52956,'Rejected quantity did not remain in quarantine.',1;
        ROLLBACK;
    END TRY
    BEGIN CATCH
        SET @actual=ERROR_NUMBER();
        IF XACT_STATE()<>0 ROLLBACK;
        IF @actual<>@expected OR @phase<>1 THROW;
    END CATCH;
    IF @@TRANCOUNT<>0 OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode=@code)
        OR EXISTS(SELECT 1 FROM dbo.StockPostings WHERE RequestId=@request)
        OR EXISTS(SELECT 1 FROM dbo.LotReceiptDrafts WHERE RequestId=@draft)
        OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
        OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
        THROW 52957,'Fixture or activation guard was not fully restored.',1;
    PRINT CONCAT('PASS LOT-IMPORT-SQL-0',@case,' expected=',@expected,' actual=',@actual,'; fixture and activation rolled back');
    SET @case+=1;
END;
PRINT 'LOT-IMPORT-POST-COMPLETE: all 9 helper checks and rollback verified';
