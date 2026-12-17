-- Availability-only SQL tests. No export posting or real PO acceptance claims.
-- All test stock, holds, policies and temporary synthetic activation roll back.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52960,'Fresh session on isolated lot database required.',1;
IF OBJECT_ID('dbo.LotEligibleBalances','V') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 52961,'Migration 016 and intact activation guard required.',1;
SELECT WarehouseId,LocationId,ProductId,Quantity,UpdatedAt INTO #LotStockBefore FROM dbo.Stock;
SELECT WarehouseId,LocationId,ProductId,LotId,Quantity,CONVERT(binary(8),Version) AS Version INTO #LotShadowBefore FROM dbo.StockLotBalances;
DECLARE @w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @customer int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='LOT-CUST'),
    @unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),
    @category int=(SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@g int,@q int,@product int,
    @a int,@b int,@expired int,@quarantine int,@unknown int,@order int,@detail int,@lock int,
    @migration uniqueidentifier=NEWID(),@code varchar(30)='LA-'+LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12),
    @today date=CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'SE Asia Standard Time');
SELECT @g=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1';
SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q';
IF @w IS NULL OR @e IS NULL OR @customer IS NULL OR @unit IS NULL OR @category IS NULL OR @g IS NULL OR @q IS NULL
    THROW 52962,'Synthetic R2 fixture required.',1;
BEGIN TRY
    BEGIN TRANSACTION;
    EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
    IF @lock<0 THROW 52963,'Cannot lock availability fixture.',1;
    SELECT WarehouseId,ProductId,CONVERT(decimal(28,2),SUM(Eligible)) AS Eligible,
        CONVERT(decimal(28,2),SUM(Held)) AS Held,CONVERT(decimal(28,2),SUM(Eligible-Held)) AS Available INTO #LegacyExpected
    FROM(
        SELECT s.WarehouseId,s.ProductId,s.Quantity AS Eligible,CONVERT(decimal(18,2),0) AS Held
        FROM dbo.Stock s JOIN dbo.WarehouseLocations l ON l.LocationId=s.LocationId
        JOIN dbo.Products p ON p.ProductId=s.ProductId JOIN dbo.Warehouses w ON w.WarehouseId=s.WarehouseId
        WHERE l.IsActive=1 AND l.IsQuarantine=0 AND p.IsActive=1 AND w.IsActive=1
        UNION ALL
        SELECT o.WarehouseId,d.ProductId,0,r.Held FROM dbo.SalesReservations r
        JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId
        JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId WHERE r.Held>0
    ) x GROUP BY WarehouseId,ProductId;
    IF EXISTS(SELECT * FROM #LegacyExpected EXCEPT SELECT WarehouseId,ProductId,Eligible,Held,Available FROM dbo.SalesAvailability)
        OR EXISTS(SELECT WarehouseId,ProductId,Eligible,Held,Available FROM dbo.SalesAvailability EXCEPT SELECT * FROM #LegacyExpected)
        THROW 52964,'Inactive lot integration changed legacy availability.',1;
    PRINT 'PASS LOT-AVAIL-SQL-01 legacy availability unchanged';
    INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES(@category,@unit,@code,N'Rollback-only availability fixture'); SET @product=SCOPE_IDENTITY();
    INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired,TrackingEnabled) VALUES(@product,1,0);
    INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) VALUES(@w,@g,@product,24),(@w,@q,@product,4);
    INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
        VALUES(@migration,@w,@product,1,@e,28,0,0,0);
    INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES(@product,N'__UNVERIFIED__',0); SET @unknown=SCOPE_IDENTITY();
    INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'A',@today,1); SET @a=SCOPE_IDENTITY();
    INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'B',DATEADD(day,1,@today),1); SET @b=SCOPE_IDENTITY();
    INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'EXPIRED',DATEADD(day,-1,@today),1); SET @expired=SCOPE_IDENTITY();
    INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'QUARANTINE',DATEADD(day,2,@today),1); SET @quarantine=SCOPE_IDENTITY();
    INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
        VALUES(@w,@g,@product,@a,10),(@w,@g,@product,@b,8),(@w,@g,@product,@expired,4),(@w,@g,@product,@unknown,2),(@w,@q,@product,@quarantine,4);
    INSERT dbo.LotOpeningVerifications(RequestId,MigrationRequestId,WarehouseId,LocationId,ProductId,FromLotId,ToLotId,Quantity,LotCode,ExpiryDate,ExpectedSourceVersion,VerifiedBy,EvidenceNote)
    SELECT NEWID(),@migration,@w,v.LocationId,@product,@unknown,v.LotId,v.Quantity,l.LotCode,l.ExpiryDate,0x0000000000000001,@e,N'SYNTHETIC TEST ONLY; not real opening verification'
    FROM(VALUES(@g,@a,10),(@g,@b,8),(@g,@expired,4),(@q,@quarantine,4))v(LocationId,LotId,Quantity)
    JOIN dbo.InventoryLots l ON l.LotId=v.LotId;
    INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,@customer,@w,'APPROVED'); SET @order=SCOPE_IDENTITY();
    INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@product,7,100); SET @detail=SCOPE_IDENTITY();
    INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES(@detail,7);
    ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
    UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
    -- Ensure this warehouse has no policy for the synthetic product tests; restore via rollback.
    DELETE dbo.WarehouseLotPolicies WHERE WarehouseId=@w;
    IF ISNULL((SELECT Eligible FROM dbo.SalesAvailability WHERE WarehouseId=@w AND ProductId=@product),-1)<>0
        THROW 52965,'Missing policy must fail closed.',1;
    PRINT 'PASS LOT-AVAIL-SQL-02 missing warehouse policy unavailable';
    INSERT dbo.WarehouseLotPolicies(WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,UpdatedBy)
        VALUES(@w,N'SE Asia Standard Time',1,1,0,@e);
    IF EXISTS(SELECT 1 FROM dbo.LotEligibleBalances WHERE ProductId=@product) THROW 52965,'Unapproved policy exposed lots.',1;
    PRINT 'PASS LOT-AVAIL-SQL-03 unapproved policy unavailable';
    UPDATE dbo.WarehouseLotPolicies SET PolicyApproved=1,PolicyEvidence=N'SYNTHETIC TEST ONLY; not PO approval',WindowsTimeZoneId=N'Invalid synthetic zone 999' WHERE WarehouseId=@w;
    IF EXISTS(SELECT 1 FROM dbo.LotEligibleBalances WHERE ProductId=@product) THROW 52965,'Invalid zone exposed lots.',1;
    PRINT 'PASS LOT-AVAIL-SQL-04 invalid zone unavailable without timezone exception';
    UPDATE dbo.WarehouseLotPolicies SET WindowsTimeZoneId=N'SE Asia Standard Time' WHERE WarehouseId=@w;
    IF NOT EXISTS(SELECT 1 FROM dbo.SalesAvailability WHERE WarehouseId=@w AND ProductId=@product AND Eligible=18 AND Held=7 AND Available=11)
        OR (SELECT COUNT(*) FROM dbo.LotEligibleBalances WHERE ProductId=@product)<>2
        OR EXISTS(SELECT 1 FROM dbo.LotEligibleBalances WHERE ProductId=@product AND DATALENGTH(BalanceVersion)<>8)
        THROW 52966,'Inclusive expiry must expose 18 eligible, 7 held, 11 available.',1;
    PRINT 'PASS LOT-AVAIL-SQL-05 inclusive 18 eligible and reservations preserved';
    UPDATE dbo.WarehouseLotPolicies SET ExpiryDayInclusive=0 WHERE WarehouseId=@w;
    IF NOT EXISTS(SELECT 1 FROM dbo.SalesAvailability WHERE WarehouseId=@w AND ProductId=@product AND Eligible=8 AND Held=7 AND Available=1)
        THROW 52966,'Exclusive expiry day must expose only tomorrow lot.',1;
    PRINT 'PASS LOT-AVAIL-SQL-06 exclusive last day unavailable';
    UPDATE dbo.WarehouseLotPolicies SET ExpiryDayInclusive=1,OpeningCohortFifoAllowed=0 WHERE WarehouseId=@w;
    IF EXISTS(SELECT 1 FROM dbo.LotEligibleBalances WHERE ProductId=@product) THROW 52966,'Unapproved opening cohort exposed.',1;
    PRINT 'PASS LOT-AVAIL-SQL-07 opening FIFO cohort requires policy';
    UPDATE dbo.WarehouseLotPolicies SET OpeningCohortFifoAllowed=1 WHERE WarehouseId=@w;
    UPDATE dbo.Stock SET Quantity=25 WHERE WarehouseId=@w AND LocationId=@g AND ProductId=@product;
    IF EXISTS(SELECT 1 FROM dbo.LotEligibleBalances WHERE ProductId=@product) THROW 52966,'Drifted balance exposed lots.',1;
    PRINT 'PASS LOT-AVAIL-SQL-08 aggregate lot drift unavailable';
    UPDATE dbo.Stock SET Quantity=24 WHERE WarehouseId=@w AND LocationId=@g AND ProductId=@product;
    UPDATE dbo.InventoryLots SET ExpiryDate=NULL WHERE LotId=@a;
    IF NOT EXISTS(SELECT 1 FROM dbo.SalesAvailability WHERE WarehouseId=@w AND ProductId=@product AND Eligible=8)
        THROW 52966,'Required expiry missing should be unavailable.',1;
    PRINT 'PASS LOT-AVAIL-SQL-09 required missing expiry unavailable';
    UPDATE dbo.ProductLotSettings SET ExpiryRequired=0 WHERE ProductId=@product;
    IF NOT EXISTS(SELECT 1 FROM dbo.SalesAvailability WHERE WarehouseId=@w AND ProductId=@product AND Eligible=18 AND Held=7)
        THROW 52966,'Optional expiry should allow null but still exclude expired/quarantine/unverified.',1;
    PRINT 'PASS LOT-AVAIL-SQL-10 optional null expiry allowed with exclusions';
    IF CONVERT(date,CONVERT(datetime2,'2026-11-26T17:00:00') AT TIME ZONE 'UTC' AT TIME ZONE 'SE Asia Standard Time')<>CONVERT(date,'20261127')
        THROW 52966,'Warehouse local midnight conversion mismatch.',1;
    PRINT 'PASS LOT-AVAIL-SQL-11 UTC/local boundary';
    UPDATE dbo.StockLotBalances SET Quantity=Quantity/100 WHERE ProductId=@product;
    UPDATE dbo.Stock SET Quantity=Quantity/100 WHERE ProductId=@product;
    UPDATE dbo.SalesReservations SET Held=0.07 WHERE SalesOrderDetailId=@detail;
    IF NOT EXISTS(SELECT 1 FROM dbo.SalesAvailability WHERE WarehouseId=@w AND ProductId=@product AND Eligible=0.18 AND Held=0.07 AND Available=0.11)
        THROW 52966,'Fractional availability lost precision in Eligible-Held.',1;
    PRINT 'PASS LOT-AVAIL-SQL-12 fractional eligible minus held preserves hundredths';
    ROLLBACK;
END TRY
BEGIN CATCH
    IF XACT_STATE()<>0 ROLLBACK;
    THROW;
END CATCH;
IF @@TRANCOUNT<>0 OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode=@code)
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    OR EXISTS(SELECT * FROM #LotStockBefore EXCEPT SELECT WarehouseId,LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock)
    OR EXISTS(SELECT WarehouseId,LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock EXCEPT SELECT * FROM #LotStockBefore)
    OR EXISTS(SELECT * FROM #LotShadowBefore EXCEPT SELECT WarehouseId,LocationId,ProductId,LotId,Quantity,CONVERT(binary(8),Version) FROM dbo.StockLotBalances)
    OR EXISTS(SELECT WarehouseId,LocationId,ProductId,LotId,Quantity,CONVERT(binary(8),Version) FROM dbo.StockLotBalances EXCEPT SELECT * FROM #LotShadowBefore)
    THROW 52967,'Availability fixture/stock/activation rollback verification failed.',1;
PRINT 'LOT-AVAIL-SQL-COMPLETE: all 12 checks and fixture rollback verified';
