-- Dispatcher/helper tests, NOT full PostStockDocument/HTTP acceptance.
-- Synthetic fixture, policy, activation and fault trigger always roll back.
SET NOCOUNT ON;SET XACT_ABORT ON;SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    OR OBJECT_ID('dbo.ApplyLotExportPosting','P') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    OR OBJECT_ID('dbo.TR_LotExportRollbackFault','TR') IS NOT NULL
    THROW 52981,'Isolated copy through 018, intact activation guard and no conflicting fault trigger required.',1;
DECLARE @case int=1,@expected int,@actual int,@phase int,@code varchar(30),@request uniqueidentifier,@draft uniqueidentifier,
    @migration uniqueidentifier,@w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @customer int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='LOT-CUST'),
    @unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),@g int,@q int,@product int,@a int,@b int,@bad int,@expired int,@unknown int,
    @order int,@source int,@receipt int,@detail int,@posting bigint,@lock int,@policyVersion binary(8),
    @today date=CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'SE Asia Standard Time');
SELECT @g=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1';
SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q';
IF @w IS NULL OR @e IS NULL OR @customer IS NULL OR @unit IS NULL OR @g IS NULL OR @q IS NULL
    THROW 52982,'Synthetic R2 fixture required.',1;
WHILE @case<=9
BEGIN
    SET @expected=CASE @case WHEN 1 THEN 0 WHEN 2 THEN 51808 WHEN 3 THEN 51806 WHEN 4 THEN 51810
        WHEN 5 THEN 51811 WHEN 6 THEN 51807 WHEN 7 THEN 51808 WHEN 8 THEN 52980 WHEN 9 THEN 51806 END;
    SET @phase=0;SET @actual=0;SET @request=NEWID();SET @draft=NEWID();SET @migration=NEWID();
    SET @code='LX-'+LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12);
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52983,'Cannot lock export fixture.',1;
        INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES((SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@unit,@code,N'Rollback-only export posting fixture');SET @product=SCOPE_IDENTITY();
        INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired,TrackingEnabled) VALUES(@product,1,0);
        INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) VALUES(@w,@g,@product,24),(@w,@q,@product,4);
        INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
            VALUES(@migration,@w,@product,1,@e,28,18,0,0);
        INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES(@product,N'__UNVERIFIED__',0);SET @unknown=SCOPE_IDENTITY();
        INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'A',@today,1);SET @a=SCOPE_IDENTITY();
        INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'B',DATEADD(day,1,@today),1);SET @b=SCOPE_IDENTITY();
        INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'EXPIRED',DATEADD(day,-1,@today),1);SET @expired=SCOPE_IDENTITY();
        INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'BAD',DATEADD(day,2,@today),1);SET @bad=SCOPE_IDENTITY();
        INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
            VALUES(@w,@g,@product,@a,10),(@w,@g,@product,@b,8),(@w,@g,@product,@expired,4),(@w,@g,@product,@unknown,2),(@w,@q,@product,@bad,4);
        INSERT dbo.LotOpeningVerifications(RequestId,MigrationRequestId,WarehouseId,LocationId,ProductId,FromLotId,ToLotId,Quantity,LotCode,ExpiryDate,ExpectedSourceVersion,VerifiedBy,EvidenceNote)
        SELECT NEWID(),@migration,@w,v.LocationId,@product,@unknown,v.LotId,v.Quantity,l.LotCode,l.ExpiryDate,0x0000000000000001,@e,N'SYNTHETIC TEST ONLY; not real opening verification'
        FROM(VALUES(@g,@a,10),(@g,@b,8),(@g,@expired,4),(@q,@bad,4))v(LocationId,LotId,Quantity)JOIN dbo.InventoryLots l ON l.LotId=v.LotId;
        DELETE dbo.WarehouseLotPolicies WHERE WarehouseId=@w;
        INSERT dbo.WarehouseLotPolicies(WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,UpdatedBy)
            VALUES(@w,N'SE Asia Standard Time',1,1,1,N'SYNTHETIC TEST ONLY; not PO approval',@e);
        SELECT @policyVersion=Version FROM dbo.WarehouseLotPolicies WHERE WarehouseId=@w;
        INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,@customer,@w,'APPROVED');SET @order=SCOPE_IDENTITY();
        INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@product,18,100);SET @source=SCOPE_IDENTITY();
        INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES(@source,18);
        INSERT dbo.ExportReceipts(ExportCode,SalesOrderId,WarehouseId,CustomerId,CreatedBy,Status) VALUES(@code,@order,@w,@customer,@e,'APPROVED');SET @receipt=SCOPE_IDENTITY();
        INSERT dbo.ExportDetails(ExportId,SalesOrderId,SalesOrderDetailId,WarehouseId,LocationId,ProductId,Quantity) VALUES(@receipt,@order,@source,@w,@g,@product,12);SET @detail=SCOPE_IDENTITY();
        INSERT dbo.LotExportDrafts(RequestId,ExportId,WarehouseId,SalesOrderId,Revision,ExpectedRevision,EmployeeId,SourceVersion,PolicyVersion,PlannedWarehouseDate,RequestHash,LineCount)
            VALUES(@draft,@receipt,@w,@order,1,0,@e,REPLICATE('A',64),@policyVersion,@today,REPLICATE('B',64),2);
        INSERT dbo.LotExportDraftLines(RequestId,ExportId,WarehouseId,ExportDetailId,SalesOrderDetailId,ProductId,LotId,LocationId,Quantity,ExpectedBalanceVersion,UnitFactor,ApprovedUnitPrice)
        SELECT @draft,@receipt,@w,@detail,@source,@product,b.LotId,@g,CASE WHEN b.LotId=@a THEN 10 ELSE 2 END,b.Version,1,100
        FROM dbo.StockLotBalances b WHERE b.ProductId=@product AND b.LocationId=@g AND b.LotId IN(@a,@b);
        IF @case=2 UPDATE dbo.LotExportDraftLines SET ExpectedBalanceVersion=0x0000000000000001 WHERE RequestId=@draft;
        IF @case=3 UPDATE dbo.LotExportDrafts SET PlannedWarehouseDate=DATEADD(day,-1,@today) WHERE RequestId=@draft;
        IF @case=5 UPDATE dbo.LotExportDraftLines SET Quantity=CASE WHEN LotId=@a THEN 9 ELSE 3 END WHERE RequestId=@draft;
        IF @case=6 UPDATE dbo.LotExportDraftLines SET ApprovedUnitPrice=101 WHERE RequestId=@draft;
        IF @case=9 UPDATE dbo.LotExportDrafts SET PolicyVersion=0x0000000000000001 WHERE RequestId=@draft;
        ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
        UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
        INSERT dbo.StockPostings(RequestId,PostedBy,ExportId) VALUES(@request,@e,@receipt);SET @posting=SCOPE_IDENTITY();
        IF ISNULL((SELECT Held FROM dbo.SalesReservations WHERE SalesOrderDetailId=@source),-1)<>6
            THROW 52984,'Existing reservation trigger did not consume exactly 12.',1;
        SELECT h.WarehouseId,h.LocationId,h.ProductId,
            CONVERT(decimal(28,2),SUM(CASE WHEN h.QuantityChange<0 THEN -h.QuantityChange ELSE 0 END)) AS OutQty,
            CONVERT(decimal(28,2),SUM(CASE WHEN h.QuantityChange>0 THEN h.QuantityChange ELSE 0 END)) AS InQty
        INTO #StockDelta FROM dbo.StockHistory h WHERE PostingId=@posting GROUP BY h.WarehouseId,h.LocationId,h.ProductId;
        UPDATE s SET Quantity=s.Quantity-d.OutQty+d.InQty FROM dbo.Stock s JOIN #StockDelta d
            ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId;
        IF @case=4 UPDATE dbo.SalesReservations SET Held=7 WHERE SalesOrderDetailId=@source; -- fault: remaining commitment changed
        IF @case=7 UPDATE dbo.InventoryLots SET ExpiryDate=DATEADD(day,-1,@today) WHERE LotId=@b; -- eligibility changed after initial trigger
        IF @case=8 EXEC(N'CREATE TRIGGER dbo.TR_LotExportRollbackFault ON dbo.ExportLotPostingLines AFTER INSERT AS THROW 52980,''Injected failure after export header/lines insert.'',1;');
        SET @phase=1;
        EXEC dbo.ApplyLotStockPosting @posting,'EXPORT',@receipt,NULL;
        SET @phase=2;
        IF @expected<>0 THROW 52985,'Expected export rejection did not occur.',1;
        IF (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product)<>16
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.Stock WHERE ProductId=@product)<>16
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product AND LotId=@a)<>0
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product AND LotId=@b)<>6
            OR (SELECT ISNULL(SUM(QuantityChange),1) FROM dbo.LotStockHistory WHERE PostingId=@posting)<>-12
            OR (SELECT COUNT(*) FROM dbo.ExportLotPostingLines WHERE PostingId=@posting)<>2
            THROW 52986,'Export balances or frozen history do not match 10+2.',1;
        ROLLBACK;
    END TRY
    BEGIN CATCH
        SET @actual=ERROR_NUMBER();IF XACT_STATE()<>0 ROLLBACK;
        IF @actual<>@expected OR @phase<>1 THROW;
    END CATCH;
    IF @@TRANCOUNT<>0 OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode=@code)
        OR EXISTS(SELECT 1 FROM dbo.StockPostings WHERE RequestId=@request)
        OR EXISTS(SELECT 1 FROM dbo.LotExportDrafts WHERE RequestId=@draft)
        OR OBJECT_ID('dbo.TR_LotExportRollbackFault','TR') IS NOT NULL
        OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
        OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
        THROW 52987,'Export fixture, trigger or activation CHECK not fully rolled back.',1;
    PRINT CONCAT('PASS LOT-EXPORT-POST-SQL-0',@case,' expected=',@expected,' actual=',@actual,'; fixture rolled back');
    SET @case+=1;
END;
PRINT 'LOT-EXPORT-POST-COMPLETE: all 9 dispatcher/helper checks and rollback verified';
