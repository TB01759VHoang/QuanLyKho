-- Inactive preparation only: immutable count snapshots and per-cell rounds.
-- Does not change native count documents, posting modules, stock or the activation guard.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52100,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.ApplyLotSupplierReturn','P') IS NULL OR OBJECT_ID('dbo.LotWarehouseAges','V') IS NULL
    OR OBJECT_ID('dbo.WarehouseOperations','U') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 52101,'Migrations through 020 with intact activation guard required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52102,'Cannot lock count draft installation.',1;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 52101,'Activation state changed while waiting for the installation lock.',1;
IF OBJECT_ID('dbo.LotCountCommands','U') IS NULL
BEGIN
    CREATE TABLE dbo.LotCountCommands(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY CHECK(RequestId<>'00000000-0000-0000-0000-000000000000'),
        StockCheckId int NOT NULL,WarehouseId int NOT NULL,Action char(1) NOT NULL CHECK(Action IN('C','F','S')),
        StockCheckDetailId int NULL,LocationId int NULL,ProductId int NULL,
        EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        ExpectedRevision int NOT NULL CHECK(ExpectedRevision>=0 AND ExpectedRevision<2147483647),Revision int NOT NULL CHECK(Revision>=0),
        SourceVersion char(64) NOT NULL CHECK(SourceVersion COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'),
        PolicyVersion binary(8) NOT NULL,WarehouseDate date NOT NULL,
        RequestHash char(64) NOT NULL CHECK(RequestHash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'),
        RecordedAt datetime2 NOT NULL,ObservationCount int NOT NULL,
        FirstRequestId uniqueidentifier NULL,FirstAction char(1) NULL,
        CONSTRAINT UQ_LotCountCommands_Revision UNIQUE(StockCheckId,Revision),
        CONSTRAINT UQ_LotCountCommands_Context UNIQUE(RequestId,StockCheckId,WarehouseId),
        CONSTRAINT UQ_LotCountCommands_ActionContext UNIQUE(RequestId,StockCheckId,WarehouseId,Action),
        CONSTRAINT UQ_LotCountCommands_Cell UNIQUE(RequestId,StockCheckId,StockCheckDetailId),
        CONSTRAINT UQ_LotCountCommands_Round UNIQUE(RequestId,StockCheckId,StockCheckDetailId,Action),
        CONSTRAINT FK_LotCountCommands_Count FOREIGN KEY(StockCheckId,WarehouseId) REFERENCES dbo.StockChecks(StockCheckId,WarehouseId),
        CONSTRAINT FK_LotCountCommands_NativeCell FOREIGN KEY(StockCheckDetailId,StockCheckId,LocationId,ProductId)
            REFERENCES dbo.StockCheckDetails(StockCheckDetailId,StockCheckId,LocationId,ProductId),
        CONSTRAINT FK_LotCountCommands_First FOREIGN KEY(FirstRequestId,StockCheckId,StockCheckDetailId,FirstAction)
            REFERENCES dbo.LotCountCommands(RequestId,StockCheckId,StockCheckDetailId,Action),
        CONSTRAINT CK_LotCountCommands_Shape CHECK(
            (Action='C' AND ExpectedRevision=0 AND Revision=0 AND StockCheckDetailId IS NULL AND LocationId IS NULL AND ProductId IS NULL AND ObservationCount=0)
            OR(Action IN('F','S') AND Revision>0 AND Revision-1=ExpectedRevision AND StockCheckDetailId IS NOT NULL AND LocationId IS NOT NULL AND ProductId IS NOT NULL AND ObservationCount>0)),
        CONSTRAINT CK_LotCountCommands_First CHECK((Action='S' AND FirstRequestId IS NOT NULL AND FirstAction IS NOT NULL AND FirstAction='F')
            OR(Action IN('C','F') AND FirstRequestId IS NULL AND FirstAction IS NULL))
    );
    CREATE UNIQUE INDEX UX_LotCountCommands_Second ON dbo.LotCountCommands(StockCheckId,StockCheckDetailId) WHERE Action='S';
    CREATE TABLE dbo.LotCountSnapshots(
        StockCheckId int NOT NULL PRIMARY KEY,WarehouseId int NOT NULL,CaptureRequestId uniqueidentifier NOT NULL UNIQUE,
        CaptureAction char(1) NOT NULL DEFAULT('C') CHECK(CaptureAction='C'),
        CreatedByEmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),CapturedAt datetime2 NOT NULL,
        SourceVersion char(64) NOT NULL,CheckDate date NOT NULL,RecountPolicyUpdatedAt datetime2 NOT NULL,
        CellCount int NOT NULL CHECK(CellCount>0),ItemCount int NOT NULL,CHECK(ItemCount>=CellCount),
        CONSTRAINT UQ_LotCountSnapshots_Context UNIQUE(StockCheckId,WarehouseId),
        CONSTRAINT FK_LotCountSnapshots_Command FOREIGN KEY(CaptureRequestId,StockCheckId,WarehouseId,CaptureAction)
            REFERENCES dbo.LotCountCommands(RequestId,StockCheckId,WarehouseId,Action)
    );
    CREATE TABLE dbo.LotCountCells(
        StockCheckId int NOT NULL,WarehouseId int NOT NULL,StockCheckDetailId int NOT NULL,LocationId int NOT NULL,ProductId int NOT NULL,
        SystemQuantity decimal(18,2) NOT NULL CHECK(SystemQuantity>=0),StockVersion datetime2 NOT NULL,
        CONSTRAINT PK_LotCountCells PRIMARY KEY(StockCheckId,StockCheckDetailId),
        CONSTRAINT UQ_LotCountCells_Context UNIQUE(StockCheckId,StockCheckDetailId,LocationId,ProductId),
        CONSTRAINT UQ_LotCountCells_Stock UNIQUE(StockCheckId,LocationId,ProductId),
        CONSTRAINT FK_LotCountCells_Snapshot FOREIGN KEY(StockCheckId,WarehouseId) REFERENCES dbo.LotCountSnapshots(StockCheckId,WarehouseId),
        CONSTRAINT FK_LotCountCells_Native FOREIGN KEY(StockCheckDetailId,StockCheckId,LocationId,ProductId)
            REFERENCES dbo.StockCheckDetails(StockCheckDetailId,StockCheckId,LocationId,ProductId)
    );
    ALTER TABLE dbo.LotCountCommands ADD CONSTRAINT FK_LotCountCommands_SnapshotCell FOREIGN KEY(StockCheckId,StockCheckDetailId)
        REFERENCES dbo.LotCountCells(StockCheckId,StockCheckDetailId);
    CREATE TABLE dbo.LotCountItems(
        ItemId int IDENTITY NOT NULL PRIMARY KEY,StockCheckId int NOT NULL,StockCheckDetailId int NOT NULL,LocationId int NOT NULL,ProductId int NOT NULL,
        LotId int NULL,Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),BalanceVersion binary(8) NULL,
        IsVerified bit NULL,IsUnknown bit NULL,IsQuarantine bit NULL,IsActive bit NULL,ExpiryDate date NULL,ReceivedAt datetime2 NULL,IsOpeningCohort bit NULL,
        LotCode nvarchar(80) NULL,ManufactureDate date NULL,
        CONSTRAINT UQ_LotCountItems_Identity UNIQUE(StockCheckId,StockCheckDetailId,LotId),
        CONSTRAINT UQ_LotCountItems_Context UNIQUE(ItemId,StockCheckId,StockCheckDetailId),
        CONSTRAINT FK_LotCountItems_Cell FOREIGN KEY(StockCheckId,StockCheckDetailId,LocationId,ProductId)
            REFERENCES dbo.LotCountCells(StockCheckId,StockCheckDetailId,LocationId,ProductId),
        CONSTRAINT FK_LotCountItems_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT CK_LotCountItems_Empty CHECK(
            (LotId IS NULL AND Quantity=0 AND BalanceVersion IS NULL AND IsVerified IS NULL AND IsUnknown IS NULL AND IsQuarantine IS NULL AND IsActive IS NULL
                AND ExpiryDate IS NULL AND ReceivedAt IS NULL AND IsOpeningCohort IS NULL AND LotCode IS NULL AND ManufactureDate IS NULL)
            OR(LotId IS NOT NULL AND BalanceVersion IS NOT NULL AND IsVerified IS NOT NULL AND IsUnknown IS NOT NULL AND IsQuarantine IS NOT NULL
                AND IsActive IS NOT NULL AND IsOpeningCohort IS NOT NULL AND NOT(IsUnknown=1 AND IsVerified=1)
                AND LotCode IS NOT NULL AND LEN(LTRIM(RTRIM(LotCode)))>0 AND (ManufactureDate IS NULL OR ExpiryDate IS NULL OR ManufactureDate<=ExpiryDate)))
    );
    CREATE TABLE dbo.LotCountObservations(
        RequestId uniqueidentifier NOT NULL,StockCheckId int NOT NULL,StockCheckDetailId int NOT NULL,ItemId int NOT NULL,
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),
        CONSTRAINT PK_LotCountObservations PRIMARY KEY(RequestId,ItemId),
        CONSTRAINT FK_LotCountObservations_Command FOREIGN KEY(RequestId,StockCheckId,StockCheckDetailId)
            REFERENCES dbo.LotCountCommands(RequestId,StockCheckId,StockCheckDetailId),
        CONSTRAINT FK_LotCountObservations_Item FOREIGN KEY(ItemId,StockCheckId,StockCheckDetailId)
            REFERENCES dbo.LotCountItems(ItemId,StockCheckId,StockCheckDetailId)
    );
END;
IF OBJECT_ID('dbo.LotCountSnapshots','U') IS NULL OR OBJECT_ID('dbo.LotCountCells','U') IS NULL
    OR OBJECT_ID('dbo.LotCountItems','U') IS NULL OR OBJECT_ID('dbo.LotCountObservations','U') IS NULL
    OR COL_LENGTH('dbo.LotCountSnapshots','CellCount') IS NULL OR COL_LENGTH('dbo.LotCountSnapshots','ItemCount') IS NULL
    OR COL_LENGTH('dbo.LotCountItems','LotCode') IS NULL OR COL_LENGTH('dbo.LotCountItems','ManufactureDate') IS NULL
    THROW 52103,'Incomplete count draft installation; inspect before retrying.',1;
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_LotCountCommands_Phase ON dbo.LotCountCommands AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.LotCountCommands s ON s.StockCheckId=i.StockCheckId AND s.Action=''S'' WHERE i.Action=''F'')
  THROW 52111,''First round is frozen after recount begins.'',1;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.LotCountCommands f ON f.RequestId=i.FirstRequestId
  WHERE i.Action=''S'' AND (f.EmployeeId=i.EmployeeId OR i.RecordedAt<f.RecordedAt
   OR EXISTS(SELECT 1 FROM dbo.LotCountCommands newer WHERE newer.StockCheckId=i.StockCheckId AND newer.StockCheckDetailId=i.StockCheckDetailId AND newer.Action=''F'' AND newer.Revision>f.Revision)
   OR EXISTS(SELECT 1 FROM dbo.LotCountCells c WHERE c.StockCheckId=i.StockCheckId AND NOT EXISTS(SELECT 1 FROM dbo.LotCountCommands firstRound
      WHERE firstRound.StockCheckId=c.StockCheckId AND firstRound.StockCheckDetailId=c.StockCheckDetailId AND firstRound.Action=''F''))))
  THROW 52111,''Recount needs complete first round, its latest cell revision and another counter.'',1;
END;');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_LotCountObservations_Complete ON dbo.LotCountObservations AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.LotCountItems item ON item.ItemId=i.ItemId WHERE item.LotId IS NULL AND i.Quantity<>0)
  THROW 52112,''An empty cell cannot manufacture a lot identity.'',1;
 IF EXISTS(SELECT 1 FROM(SELECT DISTINCT RequestId FROM inserted)i JOIN dbo.LotCountCommands cmd ON cmd.RequestId=i.RequestId
  WHERE cmd.ObservationCount<>(SELECT COUNT(*) FROM dbo.LotCountItems item WHERE item.StockCheckId=cmd.StockCheckId AND item.StockCheckDetailId=cmd.StockCheckDetailId)
   OR cmd.ObservationCount<>(SELECT COUNT(*) FROM dbo.LotCountObservations obs WHERE obs.RequestId=cmd.RequestId)
   OR (SELECT SUM(CONVERT(decimal(28,2),obs.Quantity)) FROM dbo.LotCountObservations obs WHERE obs.RequestId=cmd.RequestId)>9999999999999999.99)
  THROW 52112,''Round must contain every snapshot item in its cell atomically.'',1;
END;');
DECLARE @tables table(Name sysname NOT NULL PRIMARY KEY);
INSERT @tables VALUES('LotCountCommands'),('LotCountSnapshots'),('LotCountCells'),('LotCountItems'),('LotCountObservations');
DECLARE @table sysname,@module nvarchar(max);
WHILE EXISTS(SELECT 1 FROM @tables)
BEGIN
    SELECT TOP(1) @table=Name FROM @tables ORDER BY Name;
    SET @module=N'CREATE OR ALTER TRIGGER dbo.'+QUOTENAME('TR_'+@table+'_Immutable')+N' ON dbo.'+QUOTENAME(@table)+N' AFTER UPDATE,DELETE AS
        BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM deleted) THROW 52110,''Lot count audit rows are immutable.'',1; END;';
    EXEC sys.sp_executesql @module;
    IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
    BEGIN
        SET @module=N'DENY INSERT,UPDATE,DELETE ON dbo.'+QUOTENAME(@table)+N' TO warehouse_stock_operator;';
        EXEC sys.sp_executesql @module;
    END;
    DELETE FROM @tables WHERE Name=@table;
END;
COMMIT;
