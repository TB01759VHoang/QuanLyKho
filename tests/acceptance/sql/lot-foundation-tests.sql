SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52900,'Use a dedicated QuanLyKho_Integration_Lots_* database only.',1;
IF OBJECT_ID('dbo.LotFoundationReconciliation','V') IS NULL
    THROW 52901,'Lot foundation must be installed.',1;
DECLARE @warehouse int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @product int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='QA-PROD'),
    @employee int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @request uniqueidentifier='baf46d91-4249-42bf-96ad-b58c373f076c';
IF @warehouse IS NULL OR @product IS NULL OR @employee IS NULL OR NOT EXISTS(
    SELECT 1 FROM dbo.Stock WHERE WarehouseId=@warehouse AND ProductId=@product AND Quantity>0)
    THROW 52902,'Run the existing acceptance fixture and stock scenarios in this dedicated database first.',1;
SELECT * INTO #StockBefore FROM dbo.Stock;
SELECT * INTO #HoldsBefore FROM dbo.SalesReservations;
SELECT TransferDetailId,Pending INTO #TransitBefore FROM dbo.TransferLineProgress;
EXEC dbo.PrepareLotOpening @request,@warehouse,@product,@employee,0;
EXEC dbo.PrepareLotOpening @request,@warehouse,@product,@employee,0;
IF (SELECT COUNT(*) FROM dbo.LotMigrationRuns WHERE RequestId=@request)<>1
    THROW 52903,'Preparation is not idempotent.',1;
PRINT 'PASS LOT-DB-01 preparation replay';
IF EXISTS(SELECT * FROM dbo.Stock EXCEPT SELECT * FROM #StockBefore)
    OR EXISTS(SELECT * FROM #StockBefore EXCEPT SELECT * FROM dbo.Stock)
    THROW 52904,'Opening preparation changed physical stock.',1;
PRINT 'PASS LOT-DB-02 physical stock unchanged';
IF EXISTS(SELECT * FROM dbo.SalesReservations EXCEPT SELECT * FROM #HoldsBefore)
    OR EXISTS(SELECT * FROM #HoldsBefore EXCEPT SELECT * FROM dbo.SalesReservations)
    OR EXISTS(SELECT TransferDetailId,Pending FROM dbo.TransferLineProgress EXCEPT SELECT * FROM #TransitBefore)
    OR EXISTS(SELECT * FROM #TransitBefore EXCEPT SELECT TransferDetailId,Pending FROM dbo.TransferLineProgress)
    THROW 52905,'Preparation changed sales reservations or transit.',1;
PRINT 'PASS LOT-DB-03 reservations and transit unchanged';
IF EXISTS(SELECT 1 FROM dbo.LotFoundationReconciliation WHERE RequestId=@request AND (Difference<>0 OR StockChanged=1))
    THROW 52906,'Opening lots do not reconcile.',1;
IF EXISTS(SELECT 1 FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId
    WHERE b.WarehouseId=@warehouse AND b.ProductId=@product AND l.IsVerified=1)
    THROW 52907,'Legacy stock was falsely verified.',1;
PRINT 'PASS LOT-DB-04 unknown opening reconciles';
BEGIN TRY
    EXEC dbo.PrepareLotOpening @request,@warehouse,@product,@employee,1;
    THROW 52908,'Request mismatch accepted.',1;
END TRY BEGIN CATCH
    IF ERROR_NUMBER()<>51205 THROW;
END CATCH;
PRINT 'PASS LOT-DB-05 request mismatch rejected';
BEGIN TRY
    DECLARE @other uniqueidentifier=NEWID();
    EXEC dbo.PrepareLotOpening @other,@warehouse,@product,@employee,0;
    THROW 52909,'Opening scope was resnapshotted.',1;
END TRY BEGIN CATCH
    IF ERROR_NUMBER()<>51207 THROW;
END CATCH;
PRINT 'PASS LOT-DB-06 duplicate scope rejected';
BEGIN TRY
    DECLARE @bad uniqueidentifier=NEWID();
    EXEC dbo.PrepareLotOpening @bad,-1,@product,@employee,0;
    THROW 52910,'Unknown warehouse accepted.',1;
END TRY BEGIN CATCH
    IF ERROR_NUMBER()<>51206 THROW;
END CATCH;
PRINT 'PASS LOT-DB-07 invalid context rejected';
BEGIN TRY
    UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
    THROW 52911,'Incomplete lot posting was activated.',1;
END TRY BEGIN CATCH
    IF ERROR_NUMBER()<>547 THROW;
END CATCH;
PRINT 'PASS LOT-DB-08 activation guard';
IF NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns WHERE RequestId=@request
    AND PhysicalQuantity=31 AND HeldQuantity=7 AND OutboundTransit=4 AND InboundTransit=2)
    THROW 52912,'Snapshot lost physical, held or transit quantities from the rehearsal fixture.',1;
PRINT 'PASS LOT-DB-09 snapshot includes quarantine, holds and both transit directions';
DECLARE @warehouseB int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B');
DECLARE @emptyProduct int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='LOT-EMPTY'),
    @otherProduct int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='LOT-OTHER'),
    @inactiveProduct int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='LOT-INACTIVE'),
    @location int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@warehouse AND LocationCode='QA-A1'),
    @foreignLocation int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@warehouseB AND LocationCode='QA-B1'),
    @unknownLot int=(SELECT LotId FROM dbo.InventoryLots WHERE ProductId=@product AND IsVerified=0),
    @id uniqueidentifier=NEWID(),@otherLot int;
IF @warehouseB IS NULL OR @emptyProduct IS NULL OR @otherProduct IS NULL OR @inactiveProduct IS NULL
    THROW 52913,'Run lot-foundation-fixture.sql on a fresh dedicated rehearsal copy.',1;
EXEC dbo.PrepareLotOpening @id,@warehouseB,@product,@employee,0;
IF NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns WHERE RequestId=@id
    AND PhysicalQuantity=18 AND HeldQuantity=0 AND OutboundTransit=2 AND InboundTransit=4)
    OR (SELECT COUNT(*) FROM dbo.InventoryLots WHERE ProductId=@product AND IsVerified=0)<>1
    THROW 52914,'Second warehouse snapshot or shared unknown lot is incorrect.',1;
PRINT 'PASS LOT-DB-10 second warehouse and product-wide unknown identity';
SET @id=NEWID();
EXEC dbo.PrepareLotOpening @id,@warehouse,@emptyProduct,@employee,0;
IF NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns WHERE RequestId=@id AND PhysicalQuantity=0)
    OR EXISTS(SELECT 1 FROM dbo.StockLotBalances WHERE ProductId=@emptyProduct)
    THROW 52915,'Zero opening created phantom stock.',1;
PRINT 'PASS LOT-DB-11 zero opening creates no stock';
BEGIN TRY
    SET @id=NEWID();
    EXEC dbo.PrepareLotOpening @id,@warehouseB,@emptyProduct,@employee,1;
    THROW 52916,'Conflicting product-wide expiry policy accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51208 THROW; END CATCH;
IF EXISTS(SELECT 1 FROM dbo.LotMigrationRuns WHERE RequestId=@id)
    THROW 52917,'Failed preparation retained a run.',1;
PRINT 'PASS LOT-DB-12 product-wide policy conflict rolls back';
BEGIN TRY
    SET @id=NEWID();
    EXEC dbo.PrepareLotOpening @id,@warehouse,@inactiveProduct,@employee,0;
    THROW 52918,'Inactive product accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51206 THROW; END CATCH;
IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE ProductId=@inactiveProduct)
    OR EXISTS(SELECT 1 FROM dbo.InventoryLots WHERE ProductId=@inactiveProduct)
    THROW 52919,'Failed preparation retained policy or lot.',1;
PRINT 'PASS LOT-DB-13 inactive product leaves no artifacts';
BEGIN TRY
    EXEC dbo.PrepareLotOpening NULL,@warehouse,@product,@employee,0;
    THROW 52925,'Null request accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51203 THROW; END CATCH;
PRINT 'PASS LOT-DB-14 missing request rejected';
BEGIN TRY
    INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES(@otherProduct,N'__UNVERIFIED__',1);
    THROW 52926,'Reserved unknown label marked verified.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'PASS LOT-DB-15 reserved label cannot be falsely verified';
BEGIN TRY
    INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES(@otherProduct,N'OTHER-UNKNOWN',0);
    THROW 52927,'Arbitrary unverified label accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'PASS LOT-DB-16 unknown label contract';
BEGIN TRY
    INSERT dbo.InventoryLots(ProductId,LotCode,ManufactureDate,ExpiryDate,IsVerified)
    VALUES(@otherProduct,N'BAD-DATES','20261127','20261126',1);
    THROW 52928,'Expiry before manufacture accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'PASS LOT-DB-17 invalid manufacture and expiry dates rejected';
INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES(@otherProduct,N'FOREIGN-SKU',1);
SET @otherLot=SCOPE_IDENTITY();
BEGIN TRY
    INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
    VALUES(@warehouse,@location,@product,@otherLot,1);
    THROW 52929,'Lot from another SKU accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'PASS LOT-DB-18 lot and stock SKU composite foreign key';
BEGIN TRY
    INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
    VALUES(@warehouse,@foreignLocation,@product,@unknownLot,1);
    THROW 52930,'Stock location from another warehouse accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'PASS LOT-DB-19 warehouse and location composite foreign key';
BEGIN TRY
    UPDATE dbo.StockLotBalances SET Quantity=-0.01
    WHERE WarehouseId=@warehouse AND LocationId=@location AND ProductId=@product AND LotId=@unknownLot;
    THROW 52931,'Negative lot stock accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>547 THROW; END CATCH;
PRINT 'PASS LOT-DB-20 negative lot stock rejected';
BEGIN TRY
    INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES(@otherProduct,N'FOREIGN-SKU',1);
    THROW 52932,'Duplicate product lot code accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER() NOT IN (2601,2627) THROW; END CATCH;
PRINT 'PASS LOT-DB-21 duplicate product lot code rejected';
IF EXISTS(SELECT * FROM dbo.Stock EXCEPT SELECT * FROM #StockBefore)
    OR EXISTS(SELECT * FROM #StockBefore EXCEPT SELECT * FROM dbo.Stock)
    OR EXISTS(SELECT * FROM dbo.SalesReservations EXCEPT SELECT * FROM #HoldsBefore)
    OR EXISTS(SELECT * FROM #HoldsBefore EXCEPT SELECT * FROM dbo.SalesReservations)
    OR EXISTS(SELECT 1 FROM dbo.LotFoundationReconciliation WHERE Difference<>0 OR StockChanged=1)
    THROW 52933,'Negative tests left physical, held or shadow stock changed.',1;
PRINT 'PASS LOT-DB-22 all rejection paths preserve reconciliation';
PRINT 'Foundation database checks passed; these are not end-to-end lot acceptance tests.';
