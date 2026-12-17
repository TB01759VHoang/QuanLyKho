-- Isolated independent count approval only. No lot posting/activation hook.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52200,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.LotCountObservations','U') IS NULL OR COL_LENGTH('dbo.LotCountItems','LotCode') IS NULL
    OR COL_LENGTH('dbo.LotCountSnapshots','ItemCount') IS NULL
    THROW 52201,'Complete 021 count draft schema required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52202,'Cannot lock count approval installation.',1;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 52201,'Intact activation guard and inactive settings required.',1;
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID('dbo.LotCountSnapshots') AND name='UX_LotCountSnapshots_ApprovalSource')
    CREATE UNIQUE INDEX UX_LotCountSnapshots_ApprovalSource ON dbo.LotCountSnapshots(StockCheckId,WarehouseId,SourceVersion);
IF OBJECT_ID('dbo.LotCountApprovals','U') IS NULL
BEGIN
    CREATE TABLE dbo.LotCountApprovals(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY CHECK(RequestId<>'00000000-0000-0000-0000-000000000000'),
        StockCheckId int NOT NULL UNIQUE,WarehouseId int NOT NULL,RoundRevision int NOT NULL CHECK(RoundRevision>=2),
        SourceVersion char(64) NOT NULL,ReviewVersion char(64) NOT NULL,PolicyVersion binary(8) NOT NULL,WarehouseDate date NOT NULL,
        RequestHash char(64) NOT NULL,ReviewerEmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),ReviewedAt datetime2 NOT NULL,
        Reason nvarchar(250) NOT NULL CHECK(LEN(LTRIM(RTRIM(Reason)))>0),AdjustmentId int NULL,NeedsPosting bit NOT NULL,
        NativeCellCount int NOT NULL CHECK(NativeCellCount>0),LotItemCount int NOT NULL CHECK(LotItemCount>0),
        NativeDeltaCount int NOT NULL CHECK(NativeDeltaCount>=0),LotDeltaCount int NOT NULL CHECK(LotDeltaCount>=0),
        CONSTRAINT UQ_LotCountApprovals_Context UNIQUE(RequestId,StockCheckId,WarehouseId),
        CONSTRAINT UQ_LotCountApprovals_Count UNIQUE(RequestId,StockCheckId),
        CONSTRAINT FK_LotCountApprovals_Snapshot FOREIGN KEY(StockCheckId,WarehouseId,SourceVersion)
            REFERENCES dbo.LotCountSnapshots(StockCheckId,WarehouseId,SourceVersion),
        CONSTRAINT FK_LotCountApprovals_Adjustment FOREIGN KEY(AdjustmentId,StockCheckId) REFERENCES dbo.StockAdjustments(AdjustmentId,StockCheckId),
        CONSTRAINT FK_LotCountApprovals_AdjustmentWarehouse FOREIGN KEY(AdjustmentId,WarehouseId) REFERENCES dbo.StockAdjustments(AdjustmentId,WarehouseId),
        CONSTRAINT CK_LotCountApprovals_Posting CHECK((NeedsPosting=0 AND AdjustmentId IS NULL AND NativeDeltaCount=0 AND LotDeltaCount=0)
            OR(NeedsPosting=1 AND AdjustmentId IS NOT NULL AND(NativeDeltaCount>0 OR LotDeltaCount>0)))
    );
    CREATE UNIQUE INDEX UX_LotCountApprovals_Adjustment ON dbo.LotCountApprovals(AdjustmentId) WHERE AdjustmentId IS NOT NULL;
    CREATE TABLE dbo.LotCountApprovedCells(
        RequestId uniqueidentifier NOT NULL,StockCheckId int NOT NULL,WarehouseId int NOT NULL,StockCheckDetailId int NOT NULL,
        LocationId int NOT NULL,ProductId int NOT NULL,IsTracked bit NOT NULL,SystemQuantity decimal(18,2) NOT NULL CHECK(SystemQuantity>=0),
        FirstQuantity decimal(18,2) NOT NULL CHECK(FirstQuantity>=0),SecondQuantity decimal(18,2) NOT NULL CHECK(SecondQuantity>=0),
        FirstEmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),FirstRecordedAt datetime2 NOT NULL,
        SecondEmployeeId int NULL REFERENCES dbo.Employees(EmployeeId),SecondRecordedAt datetime2 NULL,StockVersion datetime2 NOT NULL,
        CONSTRAINT PK_LotCountApprovedCells PRIMARY KEY(RequestId,StockCheckDetailId),
        CONSTRAINT UQ_LotCountApprovedCells_Context UNIQUE(RequestId,StockCheckId,StockCheckDetailId),
        CONSTRAINT FK_LotCountApprovedCells_Approval FOREIGN KEY(RequestId,StockCheckId,WarehouseId)
            REFERENCES dbo.LotCountApprovals(RequestId,StockCheckId,WarehouseId),
        CONSTRAINT FK_LotCountApprovedCells_Native FOREIGN KEY(StockCheckDetailId,StockCheckId,LocationId,ProductId)
            REFERENCES dbo.StockCheckDetails(StockCheckDetailId,StockCheckId,LocationId,ProductId),
        CONSTRAINT CK_LotCountApprovedCells_Recount CHECK(
            (SecondEmployeeId IS NULL AND SecondRecordedAt IS NULL AND IsTracked=0 AND FirstQuantity=SecondQuantity)
            OR(SecondEmployeeId IS NOT NULL AND SecondRecordedAt IS NOT NULL AND SecondEmployeeId<>FirstEmployeeId AND SecondRecordedAt>=FirstRecordedAt))
    );
    CREATE TABLE dbo.LotCountApprovedLots(
        RequestId uniqueidentifier NOT NULL,StockCheckId int NOT NULL,StockCheckDetailId int NOT NULL,ItemId int NOT NULL,
        FirstQuantity decimal(18,2) NOT NULL CHECK(FirstQuantity>=0),SecondQuantity decimal(18,2) NOT NULL CHECK(SecondQuantity>=0),
        FirstRequestId uniqueidentifier NOT NULL,SecondRequestId uniqueidentifier NOT NULL,
        FirstAction char(1) NOT NULL DEFAULT('F') CHECK(FirstAction='F'),SecondAction char(1) NOT NULL DEFAULT('S') CHECK(SecondAction='S'),
        CONSTRAINT PK_LotCountApprovedLots PRIMARY KEY(RequestId,ItemId),
        CONSTRAINT FK_LotCountApprovedLots_Cell FOREIGN KEY(RequestId,StockCheckId,StockCheckDetailId)
            REFERENCES dbo.LotCountApprovedCells(RequestId,StockCheckId,StockCheckDetailId),
        CONSTRAINT FK_LotCountApprovedLots_Item FOREIGN KEY(ItemId,StockCheckId,StockCheckDetailId)
            REFERENCES dbo.LotCountItems(ItemId,StockCheckId,StockCheckDetailId),
        CONSTRAINT FK_LotCountApprovedLots_First FOREIGN KEY(FirstRequestId,StockCheckId,StockCheckDetailId,FirstAction)
            REFERENCES dbo.LotCountCommands(RequestId,StockCheckId,StockCheckDetailId,Action),
        CONSTRAINT FK_LotCountApprovedLots_Second FOREIGN KEY(SecondRequestId,StockCheckId,StockCheckDetailId,SecondAction)
            REFERENCES dbo.LotCountCommands(RequestId,StockCheckId,StockCheckDetailId,Action)
    );
END;
IF OBJECT_ID('dbo.LotCountApprovedCells','U') IS NULL OR OBJECT_ID('dbo.LotCountApprovedLots','U') IS NULL
    THROW 52203,'Incomplete count approval schema; inspect before retrying.',1;
-- Missing policy snapshots from an older draft are never backfilled from today's settings.
IF OBJECT_ID('dbo.LotCountApprovedProducts','U') IS NULL
    CREATE TABLE dbo.LotCountApprovedProducts(
        RequestId uniqueidentifier NOT NULL,StockCheckId int NOT NULL,WarehouseId int NOT NULL,
        ProductId int NOT NULL REFERENCES dbo.ProductLotSettings(ProductId),ExpiryRequired bit NOT NULL,
        CONSTRAINT PK_LotCountApprovedProducts PRIMARY KEY(RequestId,ProductId),
        CONSTRAINT FK_LotCountApprovedProducts_Approval FOREIGN KEY(RequestId,StockCheckId,WarehouseId)
            REFERENCES dbo.LotCountApprovals(RequestId,StockCheckId,WarehouseId)
    );
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_LotCountCommands_ApprovalSeal ON dbo.LotCountCommands AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.LotCountApprovals a ON a.StockCheckId=i.StockCheckId)
  THROW 52210,''Count approval has sealed these rounds.'',1;
END;');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_LotCountApprovals_Review ON dbo.LotCountApprovals AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.StockChecks c ON c.StockCheckId=i.StockCheckId
  WHERE c.Status<>''COUNTING'' OR c.EnforceRecount<>1 OR c.CreatedBy=i.ReviewerEmployeeId
   OR NOT EXISTS(SELECT 1 FROM dbo.Employees e WHERE e.EmployeeId=i.ReviewerEmployeeId AND e.IsActive=1)
   OR i.RoundRevision<>(SELECT MAX(Revision) FROM dbo.LotCountCommands cmd WHERE cmd.StockCheckId=i.StockCheckId)
   OR EXISTS(SELECT 1 FROM dbo.LotCountCells cell WHERE cell.StockCheckId=i.StockCheckId AND NOT EXISTS(SELECT 1 FROM dbo.LotCountCommands cmd
      WHERE cmd.StockCheckId=i.StockCheckId AND cmd.StockCheckDetailId=cell.StockCheckDetailId AND cmd.Action=''S''))
   OR EXISTS(SELECT 1 FROM dbo.LotCountCommands cmd WHERE cmd.StockCheckId=i.StockCheckId AND cmd.Action IN(''F'',''S'') AND cmd.EmployeeId=i.ReviewerEmployeeId)
   OR EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId=i.StockCheckId AND d.CountedByEmployeeId=i.ReviewerEmployeeId)
   OR EXISTS(SELECT 1 FROM dbo.StockCheckRecounts r JOIN dbo.StockCheckDetails d ON d.StockCheckDetailId=r.StockCheckDetailId
      WHERE d.StockCheckId=i.StockCheckId AND r.EmployeeId=i.ReviewerEmployeeId))
  THROW 52211,''Independent reviewer and complete current rounds required.'',1;
END;');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_LotCountApprovedLots_Complete ON dbo.LotCountApprovedLots AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM(SELECT DISTINCT RequestId FROM inserted)i JOIN dbo.LotCountApprovals a ON a.RequestId=i.RequestId
  WHERE a.NativeCellCount<>(SELECT COUNT(*) FROM dbo.StockCheckDetails d WHERE d.StockCheckId=a.StockCheckId)
   OR a.NativeCellCount<>(SELECT COUNT(*) FROM dbo.LotCountApprovedCells c WHERE c.RequestId=a.RequestId)
   OR a.LotItemCount<>(SELECT COUNT(*) FROM dbo.LotCountItems item WHERE item.StockCheckId=a.StockCheckId)
   OR a.LotItemCount<>(SELECT COUNT(*) FROM dbo.LotCountApprovedLots l WHERE l.RequestId=a.RequestId)
   OR a.NativeDeltaCount<>(SELECT COUNT(*) FROM dbo.LotCountApprovedCells c WHERE c.RequestId=a.RequestId AND c.SystemQuantity<>c.SecondQuantity)
   OR a.LotDeltaCount<>(SELECT COUNT(*) FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId
       WHERE l.RequestId=a.RequestId AND item.Quantity<>l.SecondQuantity)
   OR (SELECT COUNT(*) FROM dbo.LotCountApprovedProducts p WHERE p.RequestId=a.RequestId)<>
        (SELECT COUNT(DISTINCT c.ProductId) FROM dbo.LotCountApprovedCells c WHERE c.RequestId=a.RequestId AND c.IsTracked=1)
   OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedProducts p WHERE p.RequestId=a.RequestId AND NOT EXISTS(
        SELECT 1 FROM dbo.LotCountApprovedCells c WHERE c.RequestId=a.RequestId AND c.ProductId=p.ProductId AND c.IsTracked=1))
   OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c WHERE c.RequestId=a.RequestId
       AND(c.FirstEmployeeId=a.ReviewerEmployeeId OR c.SecondEmployeeId=a.ReviewerEmployeeId
        OR c.IsTracked<>CASE WHEN EXISTS(SELECT 1 FROM dbo.LotCountCells src WHERE src.StockCheckId=c.StockCheckId AND src.StockCheckDetailId=c.StockCheckDetailId) THEN 1 ELSE 0 END
        OR(c.IsTracked=1 AND(c.FirstQuantity<>(SELECT SUM(CONVERT(decimal(28,2),l.FirstQuantity)) FROM dbo.LotCountApprovedLots l WHERE l.RequestId=c.RequestId AND l.StockCheckDetailId=c.StockCheckDetailId)
          OR c.SecondQuantity<>(SELECT SUM(CONVERT(decimal(28,2),l.SecondQuantity)) FROM dbo.LotCountApprovedLots l WHERE l.RequestId=c.RequestId AND l.StockCheckDetailId=c.StockCheckDetailId)))))
   OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedLots l
       LEFT JOIN dbo.LotCountObservations f ON f.RequestId=l.FirstRequestId AND f.ItemId=l.ItemId
       LEFT JOIN dbo.LotCountObservations s ON s.RequestId=l.SecondRequestId AND s.ItemId=l.ItemId
       JOIN dbo.LotCountCommands cmd ON cmd.RequestId=l.SecondRequestId JOIN dbo.LotCountApprovedCells c ON c.RequestId=l.RequestId AND c.StockCheckDetailId=l.StockCheckDetailId
       WHERE l.RequestId=a.RequestId AND(c.IsTracked=0 OR f.ItemId IS NULL OR s.ItemId IS NULL OR f.Quantity<>l.FirstQuantity OR s.Quantity<>l.SecondQuantity OR cmd.FirstRequestId<>l.FirstRequestId)))
  THROW 52212,''Approval must freeze complete native cells and original two-round lot observations.'',1;
END;');
DECLARE @tables table(Name sysname NOT NULL PRIMARY KEY);
INSERT @tables VALUES('LotCountApprovals'),('LotCountApprovedCells'),('LotCountApprovedLots'),('LotCountApprovedProducts');
DECLARE @table sysname,@module nvarchar(max);
WHILE EXISTS(SELECT 1 FROM @tables)
BEGIN
 SELECT TOP(1) @table=Name FROM @tables ORDER BY Name;
 SET @module=N'CREATE OR ALTER TRIGGER dbo.'+QUOTENAME('TR_'+@table+'_Immutable')+N' ON dbo.'+QUOTENAME(@table)+N' AFTER UPDATE,DELETE AS
  BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM deleted) THROW 52213,''Count approval audit is immutable.'',1; END;';
 EXEC sys.sp_executesql @module;
 IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
 BEGIN
  SET @module=N'DENY INSERT,UPDATE,DELETE ON dbo.'+QUOTENAME(@table)+N' TO warehouse_stock_operator;';EXEC sys.sp_executesql @module;
 END;
 DELETE FROM @tables WHERE Name=@table;
END;
COMMIT;
