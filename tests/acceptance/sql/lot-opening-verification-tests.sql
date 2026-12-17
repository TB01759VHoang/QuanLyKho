SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52960,'Dedicated lot rehearsal database required.',1;
IF OBJECT_ID('dbo.VerifyLotOpening','P') IS NULL THROW 52961,'Apply migration 013 first.',1;
SELECT * INTO #VerifyStockBefore FROM dbo.Stock;
SELECT * INTO #VerifyHoldsBefore FROM dbo.SalesReservations;
SELECT * INTO #VerifyTransitBefore FROM dbo.TransferLineProgress;
DECLARE @a int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @p int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='QA-PROD'),
    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @l int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A1'),
    @q int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-A-Q'),
    @foreign int=(SELECT LocationId FROM dbo.WarehouseLocations WHERE LocationCode='QA-B1'),
    @migration uniqueidentifier,@request uniqueidentifier=NEWID(),@next uniqueidentifier,
    @version varbinary(8),@fresh varbinary(8),@source int,@target int;
SELECT @migration=RequestId FROM dbo.LotMigrationRuns WHERE WarehouseId=@a AND ProductId=@p;
SELECT @source=LotId FROM dbo.InventoryLots WHERE ProductId=@p AND IsVerified=0;
SELECT @version=Version FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@l AND ProductId=@p AND LotId=@source;
IF @migration IS NULL OR @version IS NULL THROW 52962,'Fresh foundation fixture required.',1;
EXEC dbo.VerifyLotOpening @request,@migration,@l,N'LOT-OPEN-001','20260101','20271130',10,@version,@e,N'Fixture: label and receipt checked';
EXEC dbo.VerifyLotOpening @request,@migration,@l,N'LOT-OPEN-001','20260101','20271130',10,@version,@e,N'Fixture: label and receipt checked';
SELECT @target=ToLotId FROM dbo.LotOpeningVerifications WHERE RequestId=@request;
IF @target IS NULL OR (SELECT COUNT(*) FROM dbo.LotOpeningVerifications WHERE RequestId=@request)<>1
    OR COALESCE((SELECT Quantity FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@l AND ProductId=@p AND LotId=@source),-1)<>16
    OR COALESCE((SELECT Quantity FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@l AND ProductId=@p AND LotId=@target),-1)<>10
    THROW 52963,'Partial verification or replay changed quantities twice.',1;
PRINT 'PASS LOT-VERIFY-01 partial verification and replay conserve 26=16+10';
BEGIN TRY
    EXEC dbo.VerifyLotOpening @request,@migration,@l,N'LOT-OPEN-001','20260101','20271130',11,@version,@e,N'Fixture: label and receipt checked';
    THROW 52964,'Changed replay payload accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51305 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-02 changed replay payload rejected';
BEGIN TRY
    SET @next=NEWID();
    EXEC dbo.VerifyLotOpening @next,@migration,@l,N'LOT-STALE',NULL,NULL,1,@version,@e,N'Fixture evidence';
    THROW 52965,'Stale source version accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51309 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-03 stale allocation rejected';
SELECT @fresh=Version FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@l AND ProductId=@p AND LotId=@source;
BEGIN TRY
    SET @next=NEWID();
    EXEC dbo.VerifyLotOpening @next,@migration,@l,N'LOT-EXCESS',NULL,NULL,16.01,@fresh,@e,N'Fixture evidence';
    THROW 52966,'Excess opening verification accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51310 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-04 cannot exceed unknown balance';
BEGIN TRY
    SET @next=NEWID();
    EXEC dbo.VerifyLotOpening @next,@migration,@l,N'LOT-OPEN-001','20260101','20271201',1,@fresh,@e,N'Fixture evidence';
    THROW 52967,'Existing lot metadata overwritten.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51311 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-05 lot metadata cannot be overwritten';
BEGIN TRY
    SET @next=NEWID();
    EXEC dbo.VerifyLotOpening @next,@migration,@foreign,N'LOT-WRONG-WH',NULL,NULL,1,@fresh,@e,N'Fixture evidence';
    THROW 52968,'Foreign warehouse allocation accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51306 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-06 foreign warehouse rejected';
BEGIN TRY
    SET @next=NEWID();
    EXEC dbo.VerifyLotOpening @next,@migration,@l,N'LOT-FRACTION',NULL,NULL,0.001,@fresh,@e,N'Fixture evidence';
    THROW 52969,'Quantity silently rounded to base-unit precision.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51303 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-07 excess base-unit precision rejected';
BEGIN TRY
    SET @next=NEWID();
    EXEC dbo.VerifyLotOpening @next,@migration,@l,N'LOT-NO-EVIDENCE',NULL,NULL,1,@fresh,@e,N'   ';
    THROW 52970,'Verification without evidence accepted.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51303 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-08 evidence required';
BEGIN TRY
    SET @next=NEWID();
    EXEC dbo.VerifyLotOpening @next,@migration,@l,N'__UNVERIFIED__',NULL,NULL,1,@fresh,@e,N'Fixture evidence';
    THROW 52971,'Reserved unknown label accepted as verified.',1;
END TRY BEGIN CATCH IF ERROR_NUMBER()<>51303 THROW; END CATCH;
PRINT 'PASS LOT-VERIFY-09 reserved label rejected';
SET @next=NEWID();
EXEC dbo.VerifyLotOpening @next,@migration,@l,N'LOT-OPEN-001','20260101','20271130',3,@fresh,@e,N'Fixture second package';
IF COALESCE((SELECT Quantity FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@l AND ProductId=@p AND LotId=@target),-1)<>13
    OR COALESCE((SELECT Quantity FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@l AND ProductId=@p AND LotId=@source),-1)<>13
    THROW 52972,'Second verification did not reuse product lot identity.',1;
PRINT 'PASS LOT-VERIFY-10 second partial allocation reuses same lot';
SELECT @fresh=Version FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@q AND ProductId=@p AND LotId=@source;
SET @next=NEWID();
EXEC dbo.VerifyLotOpening @next,@migration,@q,N'LOT-OPEN-001','20260101','20271130',3,@fresh,@e,N'Fixture quarantine label';
IF COALESCE((SELECT Quantity FROM dbo.StockLotBalances WHERE WarehouseId=@a AND LocationId=@q AND ProductId=@p AND LotId=@target),-1)<>3
    OR NOT EXISTS(SELECT 1 FROM dbo.WarehouseLocations WHERE LocationId=@q AND IsQuarantine=1)
    THROW 52973,'Verified quarantine allocation was released to saleable stock.',1;
PRINT 'PASS LOT-VERIFY-11 quarantine remains in original quarantine location';
IF EXISTS(SELECT * FROM dbo.Stock EXCEPT SELECT * FROM #VerifyStockBefore)
    OR EXISTS(SELECT * FROM #VerifyStockBefore EXCEPT SELECT * FROM dbo.Stock)
    OR EXISTS(SELECT * FROM dbo.SalesReservations EXCEPT SELECT * FROM #VerifyHoldsBefore)
    OR EXISTS(SELECT * FROM #VerifyHoldsBefore EXCEPT SELECT * FROM dbo.SalesReservations)
    OR EXISTS(SELECT * FROM dbo.TransferLineProgress EXCEPT SELECT * FROM #VerifyTransitBefore)
    OR EXISTS(SELECT * FROM #VerifyTransitBefore EXCEPT SELECT * FROM dbo.TransferLineProgress)
    OR EXISTS(SELECT 1 FROM dbo.LotFoundationReconciliation WHERE Difference<>0 OR StockChanged=1)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 52974,'Verification changed stock, reservations, transit or activation.',1;
IF EXISTS(SELECT 1 FROM dbo.InventoryLots WHERE ProductId=@p AND LotCode IN ('LOT-STALE','LOT-EXCESS','LOT-WRONG-WH','LOT-FRACTION','LOT-NO-EVIDENCE'))
    THROW 52975,'Rejected verification retained a lot.',1;
IF (SELECT COUNT(*) FROM dbo.LotOpeningVerifications WHERE MigrationRequestId=@migration)<>3
    THROW 52976,'Rejected verification retained an audit row.',1;
PRINT 'PASS LOT-VERIFY-12 audit trail, rollback and physical/held/transit conservation';
PRINT 'Opening verification checks passed; no operational lot tracking enabled.';
