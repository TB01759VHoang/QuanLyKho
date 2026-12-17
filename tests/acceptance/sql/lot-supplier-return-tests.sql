-- Dispatcher/helper/legacy-trigger checks, NOT full PostStockDocument or service/UI acceptance.
-- Receipt provenance is produced by the import helper. Every fixture and temporary activation rolls back.
SET NOCOUNT ON;SET XACT_ABORT ON;SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    OR OBJECT_ID('dbo.ApplyLotSupplierReturn','P') IS NULL OR OBJECT_ID('tempdb..#StockDelta') IS NOT NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    OR OBJECT_ID('dbo.TR_LotSupplierRollbackFault','TR') IS NOT NULL
    THROW 53001,'Fresh isolated copy through 020 with intact activation guard required.',1;
DECLARE @case int=1,@expected int,@actual int,@phase int,@lock int,@code varchar(30),@rejected bit,
    @w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @supplier int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='LOT-SUP'),
    @customer int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='LOT-CUST'),
    @unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),@g int,@q int,@product int,@a int,@b int,
    @po int,@poLine int,@import int,@importLine int,@check int,@origin bigint,@importDraft uniqueidentifier,
    @sales int,@salesLine int,@held decimal(18,2),@qty decimal(18,2),@good decimal(18,2),@bad decimal(18,2),
    @aGood decimal(18,2),@aBad decimal(18,2),@bGood decimal(18,2),@bBad decimal(18,2),
    @return int,@detail int,@posting bigint,@draft uniqueidentifier,@request uniqueidentifier,@policy binary(8),
    @returnA decimal(18,2),@returnB decimal(18,2),@location int,@priorReturn int,@priorDetail int,@priorPosting bigint,
    @today date=CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'SE Asia Standard Time');
SELECT @g=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1';
SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q';
IF @w IS NULL OR @e IS NULL OR @supplier IS NULL OR @customer IS NULL OR @unit IS NULL OR @g IS NULL OR @q IS NULL
    THROW 53002,'Synthetic R2 fixture required.',1;
CREATE TABLE #StockDelta(WarehouseId int NOT NULL,LocationId int NOT NULL,ProductId int NOT NULL,OutQty decimal(28,2) NOT NULL,InQty decimal(28,2) NOT NULL);
WHILE @case<=15
BEGIN
    SET @expected=CASE WHEN @case IN(1,8,10) THEN 0 WHEN @case=2 THEN 52008 WHEN @case IN(3,12) THEN 52007
        WHEN @case=4 THEN 52010 WHEN @case IN(5,14) THEN 52011 WHEN @case=6 THEN 53000 WHEN @case=7 THEN 52008
        WHEN @case=9 THEN 52012 WHEN @case=11 THEN 52005 WHEN @case=13 THEN 51121 WHEN @case=15 THEN 52013 END;
    SET @phase=0;SET @actual=0;SET @code='LS-'+LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12);
    SET @rejected=CASE WHEN @case IN(8,9,10,13) THEN 0 ELSE 1 END;
    SET @good=CASE WHEN @rejected=1 THEN 96 ELSE 10 END;SET @bad=CASE WHEN @rejected=1 THEN 4 ELSE 0 END;
    SET @qty=@good+@bad;SET @aGood=CASE WHEN @rejected=1 THEN 40 ELSE 6 END;SET @bGood=@good-@aGood;
    SET @aBad=CASE WHEN @rejected=1 THEN 1 ELSE 0 END;SET @bBad=@bad-@aBad;
    SET @held=CASE WHEN @rejected=1 THEN 96 WHEN @case=10 THEN 8 ELSE 9 END;
    SET @returnA=CASE WHEN @case=2 THEN 2 WHEN @rejected=1 THEN 1 ELSE 2 END;
    SET @returnB=CASE WHEN @case=2 THEN 2 WHEN @case=7 THEN 1 WHEN @rejected=1 THEN 3 ELSE 0 END;
    SET @location=CASE WHEN @rejected=1 AND @case<>3 THEN @q ELSE @g END;
    SET @importDraft=NEWID();SET @draft=NEWID();SET @request=NEWID();
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 53003,'Cannot lock supplier return fixture.',1;
        INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES((SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@unit,@code,N'Rollback-only supplier return fixture');SET @product=SCOPE_IDENTITY();
        INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired,TrackingEnabled) VALUES(@product,1,0);
        INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
            VALUES(NEWID(),@w,@product,1,@e,0,0,0,0);
        DELETE dbo.WarehouseLotPolicies WHERE WarehouseId=@w;
        INSERT dbo.WarehouseLotPolicies(WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,UpdatedBy)
            VALUES(@w,N'SE Asia Standard Time',1,1,1,N'SYNTHETIC TEST ONLY; not PO approval',@e);
        SELECT @policy=Version FROM dbo.WarehouseLotPolicies WHERE WarehouseId=@w;
        INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES(@code,@supplier,@w,'APPROVED');SET @po=SCOPE_IDENTITY();
        INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) VALUES(@po,@product,@qty,100);SET @poLine=SCOPE_IDENTITY();
        INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status) VALUES(@code,@po,@w,@supplier,@e,'CHECKING');SET @import=SCOPE_IDENTITY();
        INSERT dbo.ImportDetails(ImportId,PurchaseOrderId,OrderDetailId,ProductId,WarehouseId,LocationId,Quantity,UnitCost)
            VALUES(@import,@po,@poLine,@product,@w,@g,@qty,100);SET @importLine=SCOPE_IDENTITY();
        INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES(@import,@e,CASE WHEN @rejected=1 THEN 'PARTIAL' ELSE 'PASS' END);SET @check=SCOPE_IDENTITY();
        INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity,QuarantineLocationId)
            VALUES(@check,@import,@importLine,@good,@bad,CASE WHEN @rejected=1 THEN @q END);
        INSERT dbo.LotReceiptDrafts(RequestId,ImportId,WarehouseId,ImportCheckId,Revision,ExpectedRevision,EmployeeId,RequestHash,LineCount)
            VALUES(@importDraft,@import,@w,@check,1,0,@e,REPLICATE('A',64),2);
        INSERT dbo.LotReceiptDraftLines(RequestId,ImportId,WarehouseId,ImportDetailId,ProductId,LotCode,ExpiryDate,GoodLocationId,QuarantineLocationId,GoodQuantity,BadQuantity,UnitFactor,ApprovedUnitPrice)
            VALUES(@importDraft,@import,@w,@importLine,@product,N'A',DATEADD(day,30,@today),@g,CASE WHEN @rejected=1 THEN @q END,@aGood,@aBad,1,100),
                (@importDraft,@import,@w,@importLine,@product,N'B',DATEADD(day,60,@today),@g,CASE WHEN @rejected=1 THEN @q END,@bGood,@bBad,1,100);
        ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
        UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
        INSERT dbo.StockPostings(RequestId,PostedBy,ImportId,ImportCheckId) VALUES(NEWID(),@e,@import,@check);SET @origin=SCOPE_IDENTITY();
        INSERT #StockDelta(WarehouseId,LocationId,ProductId,OutQty,InQty)
            SELECT h.WarehouseId,h.LocationId,h.ProductId,0,CONVERT(decimal(28,2),SUM(h.QuantityChange))
            FROM dbo.StockHistory h WHERE PostingId=@origin GROUP BY h.WarehouseId,h.LocationId,h.ProductId;
        INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) SELECT WarehouseId,LocationId,ProductId,InQty FROM #StockDelta;
        EXEC dbo.ApplyLotStockPosting @origin,'IMPORT',@import,@check;
        DELETE FROM #StockDelta;
        UPDATE dbo.ImportReceipts SET Status='COMPLETED' WHERE ImportId=@import;
        SELECT @a=LotId FROM dbo.InventoryLots WHERE ProductId=@product AND LotCode=N'A';
        SELECT @b=LotId FROM dbo.InventoryLots WHERE ProductId=@product AND LotCode=N'B';
        INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,@customer,@w,'APPROVED');SET @sales=SCOPE_IDENTITY();
        INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@sales,@product,@held,100);SET @salesLine=SCOPE_IDENTITY();
        INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES(@salesLine,@held);
        IF @case=8 UPDATE dbo.InventoryLots SET ExpiryDate=DATEADD(day,-1,@today) WHERE LotId=@a; -- simulate expiry after holds existed
        IF @case=7
        BEGIN
            INSERT dbo.PurchaseReturns(ReturnCode,SupplierId,ImportId,WarehouseId,CreatedBy,Status) VALUES(@code+'-P',@supplier,@import,@w,@e,'APPROVED');SET @priorReturn=SCOPE_IDENTITY();
            INSERT dbo.PurchaseReturnDetails(PurchaseReturnId,ProductId,WarehouseId,LocationId,ImportId,ImportDetailId,Quantity)
                VALUES(@priorReturn,@product,@w,@q,@import,@importLine,1);SET @priorDetail=SCOPE_IDENTITY();
            INSERT dbo.StockPostings(RequestId,PostedBy,PurchaseReturnId) VALUES(NEWID(),@e,@priorReturn);SET @priorPosting=SCOPE_IDENTITY();
            UPDATE dbo.Stock SET Quantity=Quantity-1 WHERE ProductId=@product AND LocationId=@q;
            UPDATE dbo.StockLotBalances SET Quantity=Quantity-1 WHERE ProductId=@product AND LocationId=@q AND LotId=@b;
            UPDATE dbo.PurchaseReturns SET Status='COMPLETED' WHERE PurchaseReturnId=@priorReturn;
            -- Intentionally no frozen supplier return provenance for this legacy posting.
        END;
        INSERT dbo.PurchaseReturns(ReturnCode,SupplierId,ImportId,WarehouseId,CreatedBy,Status) VALUES(@code,@supplier,@import,@w,@e,'APPROVED');SET @return=SCOPE_IDENTITY();
        INSERT dbo.PurchaseReturnDetails(PurchaseReturnId,ProductId,WarehouseId,LocationId,ImportId,ImportDetailId,Quantity)
            VALUES(@return,@product,@w,@location,@import,@importLine,@returnA+@returnB);SET @detail=SCOPE_IDENTITY();
        INSERT dbo.PurchaseReturnLotDrafts(RequestId,PurchaseReturnId,WarehouseId,SourceImportId,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,PolicyVersion,PlannedWarehouseDate,LineCount)
            VALUES(@draft,@return,@w,@import,1,0,@e,REPLICATE('A',64),REPLICATE('B',64),@policy,@today,CASE WHEN @returnB>0 THEN 2 ELSE 1 END);
        INSERT dbo.PurchaseReturnLotDraftLines(RequestId,PurchaseReturnId,WarehouseId,SourceImportId,PurchaseReturnDetailId,ProductId,LotId,LocationId,SourcePostingId,SourceImportDetailId,Quantity,FromRejected,ExpectedBalanceVersion)
            SELECT @draft,@return,@w,@import,@detail,@product,b.LotId,@location,@origin,@importLine,CASE WHEN b.LotId=@a THEN @returnA ELSE @returnB END,@rejected,b.Version
            FROM dbo.StockLotBalances b WHERE b.ProductId=@product AND b.LocationId=@location AND (b.LotId=@a OR (b.LotId=@b AND @returnB>0));
        IF @case=4 UPDATE dbo.PurchaseReturnLotDraftLines SET ExpectedBalanceVersion=0x0000000000000001 WHERE RequestId=@draft;
        IF @case=5 UPDATE dbo.PurchaseReturnLotDrafts SET PlannedWarehouseDate=DATEADD(day,-1,@today) WHERE RequestId=@draft;
        IF @case=12 UPDATE dbo.PurchaseReturnLotDraftLines SET Quantity=Quantity+.01 WHERE RequestId=@draft AND LotId=@a;
        IF @case=14 UPDATE dbo.PurchaseReturnLotDrafts SET PolicyVersion=0x0000000000000001 WHERE RequestId=@draft;
        IF @case=13
        BEGIN
            UPDATE dbo.ProductLotSettings SET TrackingEnabled=0 WHERE ProductId=@product; -- legacy trigger branch, rollback-only
            SET @phase=1;
        END;
        INSERT dbo.StockPostings(RequestId,PostedBy,PurchaseReturnId) VALUES(@request,@e,@return);SET @posting=SCOPE_IDENTITY();
        INSERT #StockDelta(WarehouseId,LocationId,ProductId,OutQty,InQty)
            SELECT h.WarehouseId,h.LocationId,h.ProductId,CONVERT(decimal(28,2),SUM(-h.QuantityChange)),0
            FROM dbo.StockHistory h WHERE PostingId=@posting GROUP BY h.WarehouseId,h.LocationId,h.ProductId;
        IF @case=15 UPDATE #StockDelta SET OutQty=OutQty-1;
        UPDATE s SET Quantity=s.Quantity-d.OutQty FROM dbo.Stock s JOIN #StockDelta d ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId;
        IF @case=6 EXEC(N'CREATE TRIGGER dbo.TR_LotSupplierRollbackFault ON dbo.PurchaseReturnLotPostingLines AFTER INSERT AS THROW 53000,''Injected supplier return ledger failure.'',1;');
        SET @phase=1;
        EXEC dbo.ApplyLotStockPosting @posting,'PURCHASE_RETURN',@return,NULL;
        IF @case=11 EXEC dbo.ApplyLotStockPosting @posting,'PURCHASE_RETURN',@return,NULL;
        SET @phase=2;
        IF @expected<>0 THROW 53004,'Expected supplier return rejection did not occur.',1;
        IF (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product)<>@qty-@returnA-@returnB
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.Stock WHERE ProductId=@product)<>@qty-@returnA-@returnB
            OR (SELECT ISNULL(SUM(QuantityChange),0) FROM dbo.LotStockHistory WHERE PostingId=@posting)<>-@returnA-@returnB
            OR (SELECT Held FROM dbo.SalesReservations WHERE SalesOrderDetailId=@salesLine)<>@held
            OR (SELECT COUNT(*) FROM dbo.InventoryLots WHERE ProductId=@product)<>2
            OR EXISTS(SELECT 1 FROM dbo.StockLotBalances WHERE ProductId=@product AND Quantity<0)
            THROW 53005,'Supplier return changed holds/lot identity or balances/history do not reconcile.',1;
        ROLLBACK;
    END TRY
    BEGIN CATCH
        SET @actual=ERROR_NUMBER();IF XACT_STATE()<>0 ROLLBACK;
        IF @actual<>@expected OR @phase<>1 THROW;
    END CATCH;
    IF @@TRANCOUNT<>0 OR EXISTS(SELECT 1 FROM #StockDelta) OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode=@code)
        OR EXISTS(SELECT 1 FROM dbo.StockPostings WHERE RequestId=@request)
        OR EXISTS(SELECT 1 FROM dbo.PurchaseReturnLotDrafts WHERE RequestId=@draft)
        OR OBJECT_ID('dbo.TR_LotSupplierRollbackFault','TR') IS NOT NULL
        OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
        OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
        THROW 53006,'Supplier fixture or activation guard not fully rolled back.',1;
    PRINT CONCAT('PASS LOT-SUPPLIER-POST-SQL-',RIGHT('00'+CONVERT(varchar(2),@case),2),' expected=',@expected,' actual=',@actual,'; fixture rolled back');
    SET @case+=1;
END;
DROP TABLE #StockDelta;
PRINT 'LOT-SUPPLIER-POST-COMPLETE: all 15 dispatcher/helper/trigger checks and rollback verified';
