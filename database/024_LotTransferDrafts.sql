-- Isolated inactive preparation only. Does not install posting hooks or enable tracking.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
 THROW 52400,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.ApplyLotCountPosting','P') IS NULL OR OBJECT_ID('dbo.LotWarehouseAges','V') IS NULL
 OR OBJECT_ID('dbo.TransferLineProgress','V') IS NULL THROW 52401,'Migrations through 023 required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52402,'Cannot lock transfer lot draft installation.',1;
IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
 OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
  AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
 THROW 52401,'Inactive trusted activation guard required.',1;
IF OBJECT_ID('dbo.TransferLotDrafts','U') IS NULL
BEGIN
 CREATE TABLE dbo.TransferLotDrafts(
  RequestId uniqueidentifier NOT NULL PRIMARY KEY,TransferId int NOT NULL REFERENCES dbo.StockTransfers(TransferId),
  FromWarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),ToWarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),Mode char(1) NOT NULL,
  Revision int NOT NULL CHECK(Revision>0),ExpectedRevision int NOT NULL CHECK(ExpectedRevision BETWEEN 0 AND 2147483646),
  EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),SourceVersion char(64) NOT NULL,RequestHash char(64) NOT NULL,FrozenHash char(64) NOT NULL,
  PolicyVersion binary(8) NOT NULL,PlannedWarehouseDate date NOT NULL,SnapshotAtUtc datetime2 NOT NULL,CreatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  NativeCount int NOT NULL CHECK(NativeCount BETWEEN 1 AND 50),TrackedCount int NOT NULL CHECK(TrackedCount BETWEEN 1 AND 50),
  ProductCount int NOT NULL CHECK(ProductCount BETWEEN 1 AND 50),AllocationCount int NOT NULL CHECK(AllocationCount BETWEEN 1 AND 500),
  CONSTRAINT CK_TransferLotDrafts_Context CHECK(Mode COLLATE Latin1_General_100_BIN2 IN('M','S')
   AND((Mode='M' AND FromWarehouseId=ToWarehouseId) OR(Mode='S' AND FromWarehouseId<>ToWarehouseId))),
  CONSTRAINT CK_TransferLotDrafts_Revision CHECK(Revision=ExpectedRevision+1 AND TrackedCount<=NativeCount),
  CONSTRAINT CK_TransferLotDrafts_Hash CHECK(LEN(SourceVersion)=64 AND LEN(RequestHash)=64 AND LEN(FrozenHash)=64
   AND SourceVersion COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'
   AND RequestHash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%' AND FrozenHash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'),
  CONSTRAINT CK_TransferLotDrafts_Time CHECK(SnapshotAtUtc<=CreatedAtUtc),
  CONSTRAINT UQ_TransferLotDrafts_Revision UNIQUE(TransferId,Revision),
  CONSTRAINT UQ_TransferLotDrafts_RequestTransfer UNIQUE(RequestId,TransferId),
  CONSTRAINT UQ_TransferLotDrafts_Context UNIQUE(RequestId,TransferId,FromWarehouseId,ToWarehouseId,Mode)
 );
 -- No FK to mutable native detail IDs: native Edit replaces them. Preserve historical draft snapshots.
 CREATE TABLE dbo.TransferLotDraftNativeLines(
  RequestId uniqueidentifier NOT NULL,TransferId int NOT NULL,FromWarehouseId int NOT NULL,ToWarehouseId int NOT NULL,Mode char(1) NOT NULL CHECK(Mode COLLATE Latin1_General_100_BIN2 IN('M','S')),
  TransferDetailId int NOT NULL CHECK(TransferDetailId>0),ProductId int NOT NULL REFERENCES dbo.Products(ProductId),
  FromLocationId int NOT NULL,ToLocationId int NOT NULL,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),IsTracked bit NOT NULL,ProductActive bit NOT NULL,
  FromQuarantine bit NOT NULL,ToQuarantine bit NOT NULL,
  CONSTRAINT PK_TransferLotDraftNativeLines PRIMARY KEY(RequestId,TransferDetailId),
  CONSTRAINT UQ_TransferLotDraftNativeLines_Context UNIQUE(RequestId,TransferDetailId,ProductId,FromLocationId,ToLocationId),
  CONSTRAINT FK_TransferLotDraftNativeLines_Header FOREIGN KEY(RequestId,TransferId,FromWarehouseId,ToWarehouseId,Mode)
   REFERENCES dbo.TransferLotDrafts(RequestId,TransferId,FromWarehouseId,ToWarehouseId,Mode),
  CONSTRAINT FK_TransferLotDraftNativeLines_From FOREIGN KEY(FromLocationId,FromWarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
  CONSTRAINT FK_TransferLotDraftNativeLines_To FOREIGN KEY(ToLocationId,ToWarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
  CONSTRAINT CK_TransferLotDraftNativeLines_Locations CHECK(FromLocationId<>ToLocationId)
 );
 CREATE TABLE dbo.TransferLotDraftProducts(
  RequestId uniqueidentifier NOT NULL,TransferId int NOT NULL,ProductId int NOT NULL REFERENCES dbo.ProductLotSettings(ProductId),ExpiryRequired bit NOT NULL,
  CONSTRAINT PK_TransferLotDraftProducts PRIMARY KEY(RequestId,ProductId),
  CONSTRAINT FK_TransferLotDraftProducts_Header FOREIGN KEY(RequestId,TransferId) REFERENCES dbo.TransferLotDrafts(RequestId,TransferId)
 );
 CREATE TABLE dbo.TransferLotDraftAllocations(
  RequestId uniqueidentifier NOT NULL,TransferDetailId int NOT NULL,ProductId int NOT NULL,LotId int NOT NULL,FromLocationId int NOT NULL,ToLocationId int NOT NULL,
  Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),ExpectedBalanceVersion binary(8) NOT NULL,LotCode nvarchar(80) NOT NULL,
  ManufactureDate date NULL,ExpiryDate date NULL,IsVerified bit NOT NULL,SourceReceivedAt datetime2 NULL,IsOpeningCohort bit NOT NULL,
  CONSTRAINT PK_TransferLotDraftAllocations PRIMARY KEY(RequestId,TransferDetailId,LotId),
  CONSTRAINT FK_TransferLotDraftAllocations_Native FOREIGN KEY(RequestId,TransferDetailId,ProductId,FromLocationId,ToLocationId)
   REFERENCES dbo.TransferLotDraftNativeLines(RequestId,TransferDetailId,ProductId,FromLocationId,ToLocationId),
  CONSTRAINT FK_TransferLotDraftAllocations_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
  CONSTRAINT CK_TransferLotDraftAllocations_Dates CHECK(ManufactureDate IS NULL OR ExpiryDate IS NULL OR ManufactureDate<=ExpiryDate),
  CONSTRAINT CK_TransferLotDraftAllocations_Identity CHECK((IsVerified=1 AND LotCode<>N'__UNVERIFIED__')
   OR(IsVerified=0 AND LotCode=N'__UNVERIFIED__' AND ManufactureDate IS NULL AND ExpiryDate IS NULL))
 );
END;
IF OBJECT_ID('dbo.TransferLotDraftNativeLines','U') IS NULL OR OBJECT_ID('dbo.TransferLotDraftProducts','U') IS NULL
 OR OBJECT_ID('dbo.TransferLotDraftAllocations','U') IS NULL THROW 52403,'Partial transfer draft installation; inspect before retrying.',1;
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_TransferLotDrafts_Context ON dbo.TransferLotDrafts AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN dbo.StockTransfers h ON h.TransferId=i.TransferId
  LEFT JOIN dbo.Warehouses f ON f.WarehouseId=i.FromWarehouseId LEFT JOIN dbo.Warehouses t ON t.WarehouseId=i.ToWarehouseId
  LEFT JOIN dbo.WarehouseLotPolicies p ON p.WarehouseId=i.FromWarehouseId LEFT JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId
  WHERE h.TransferId IS NULL OR h.Status<>''APPROVED'' OR h.FromWarehouseId<>i.FromWarehouseId OR h.ToWarehouseId<>i.ToWarehouseId
   OR f.IsActive<>1 OR t.IsActive<>1 OR p.WarehouseId IS NULL OR p.PolicyApproved<>1 OR p.Version<>i.PolicyVersion OR z.name IS NULL
   OR NULLIF(LTRIM(RTRIM(p.PolicyEvidence)),N'''') IS NULL
   OR i.PlannedWarehouseDate<>CONVERT(date,i.SnapshotAtUtc AT TIME ZONE ''UTC'' AT TIME ZONE ISNULL(z.name,N''UTC''))
   OR i.Revision<>ISNULL((SELECT MAX(old.Revision) FROM dbo.TransferLotDrafts old WHERE old.TransferId=i.TransferId AND old.RequestId<>i.RequestId),0)+1
   OR NOT EXISTS(SELECT 1 FROM dbo.Employees e WHERE e.EmployeeId=i.EmployeeId AND e.IsActive=1)
   OR EXISTS(SELECT 1 FROM dbo.StockPostings posted WHERE posted.TransferId=i.TransferId)
   OR i.NativeCount<>(SELECT COUNT(*) FROM dbo.StockTransferDetails d WHERE d.TransferId=i.TransferId))
  THROW 52404,''Transfer draft needs current native context, revision, employee and approved warehouse policy.'',1;
END;');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_TransferLotDraftAllocations_Complete ON dbo.TransferLotDraftAllocations AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM(SELECT DISTINCT RequestId FROM inserted)i JOIN dbo.TransferLotDrafts h ON h.RequestId=i.RequestId
  WHERE h.NativeCount<>(SELECT COUNT(*) FROM dbo.TransferLotDraftNativeLines n WHERE n.RequestId=h.RequestId)
   OR h.TrackedCount<>(SELECT COUNT(*) FROM dbo.TransferLotDraftNativeLines n WHERE n.RequestId=h.RequestId AND n.IsTracked=1)
   OR h.ProductCount<>(SELECT COUNT(*) FROM dbo.TransferLotDraftProducts p WHERE p.RequestId=h.RequestId)
   OR h.ProductCount<>(SELECT COUNT(DISTINCT ProductId) FROM dbo.TransferLotDraftNativeLines n WHERE n.RequestId=h.RequestId AND n.IsTracked=1)
   OR h.AllocationCount<>(SELECT COUNT(*) FROM dbo.TransferLotDraftAllocations a WHERE a.RequestId=h.RequestId)
   OR EXISTS(SELECT 1 FROM dbo.TransferLotDraftNativeLines n LEFT JOIN dbo.StockTransferDetails d ON d.TransferDetailId=n.TransferDetailId AND d.TransferId=n.TransferId
    LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=n.ProductId JOIN dbo.Products product ON product.ProductId=n.ProductId
    JOIN dbo.WarehouseLocations f ON f.LocationId=n.FromLocationId JOIN dbo.WarehouseLocations t ON t.LocationId=n.ToLocationId
    WHERE n.RequestId=h.RequestId AND(d.TransferDetailId IS NULL OR d.ProductId<>n.ProductId OR d.FromWarehouseId<>n.FromWarehouseId OR d.ToWarehouseId<>n.ToWarehouseId
     OR d.FromLocationId<>n.FromLocationId OR d.ToLocationId<>n.ToLocationId OR d.Quantity<>n.Quantity OR n.IsTracked<>ISNULL(CONVERT(int,cfg.TrackingEnabled),0)
     OR n.ProductActive<>1 OR product.IsActive<>1 OR f.IsActive<>1 OR t.IsActive<>1 OR n.FromQuarantine<>f.IsQuarantine OR n.ToQuarantine<>t.IsQuarantine
     OR(h.Mode=''S'' AND(f.IsQuarantine=1 OR t.IsQuarantine=1)) OR(h.Mode=''M'' AND f.IsQuarantine=1 AND t.IsQuarantine=0)
     OR(n.IsTracked=1 AND n.Quantity<>ISNULL((SELECT SUM(a.Quantity) FROM dbo.TransferLotDraftAllocations a WHERE a.RequestId=n.RequestId AND a.TransferDetailId=n.TransferDetailId),0))
     OR(n.IsTracked=0 AND EXISTS(SELECT 1 FROM dbo.TransferLotDraftAllocations a WHERE a.RequestId=n.RequestId AND a.TransferDetailId=n.TransferDetailId))))
   OR EXISTS(SELECT 1 FROM dbo.TransferLotDraftProducts p LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=p.ProductId
    WHERE p.RequestId=h.RequestId AND(cfg.ProductId IS NULL OR cfg.TrackingEnabled<>1 OR cfg.ExpiryRequired<>p.ExpiryRequired
     OR NOT EXISTS(SELECT 1 FROM dbo.TransferLotDraftNativeLines n WHERE n.RequestId=p.RequestId AND n.ProductId=p.ProductId AND n.IsTracked=1)))
   OR EXISTS(SELECT 1 FROM dbo.TransferLotDraftAllocations a JOIN dbo.TransferLotDraftNativeLines n ON n.RequestId=a.RequestId AND n.TransferDetailId=a.TransferDetailId
    JOIN dbo.InventoryLots lot ON lot.LotId=a.LotId AND lot.ProductId=a.ProductId
    LEFT JOIN dbo.StockLotBalances b ON b.WarehouseId=n.FromWarehouseId AND b.LocationId=a.FromLocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
    LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=n.FromWarehouseId AND age.ProductId=a.ProductId AND age.LotId=a.LotId
    WHERE a.RequestId=h.RequestId AND(n.IsTracked<>1 OR b.LotId IS NULL OR b.Version<>a.ExpectedBalanceVersion
     OR b.Quantity<(SELECT SUM(x.Quantity) FROM dbo.TransferLotDraftAllocations x WHERE x.RequestId=a.RequestId AND x.ProductId=a.ProductId AND x.FromLocationId=a.FromLocationId AND x.LotId=a.LotId)
     OR EXISTS(SELECT CONVERT(varbinary(max),lot.LotCode),lot.ManufactureDate,lot.ExpiryDate,lot.IsVerified,age.ReceivedAt,ISNULL(age.HasOpeningCohort,0)
       EXCEPT SELECT CONVERT(varbinary(max),a.LotCode),a.ManufactureDate,a.ExpiryDate,a.IsVerified,a.SourceReceivedAt,a.IsOpeningCohort)
     OR(h.Mode=''S'' AND(a.IsVerified<>1 OR a.SourceReceivedAt IS NULL OR a.SourceReceivedAt>h.SnapshotAtUtc)))))
  THROW 52405,''Transfer draft must freeze complete native/SKU/lot coverage with current source versions and metadata.'',1;
END;');
DECLARE @tables table(Name sysname NOT NULL PRIMARY KEY);
INSERT @tables VALUES('TransferLotDrafts'),('TransferLotDraftNativeLines'),('TransferLotDraftProducts'),('TransferLotDraftAllocations');
DECLARE @table sysname,@module nvarchar(max);
WHILE EXISTS(SELECT 1 FROM @tables)
BEGIN
 SELECT TOP(1) @table=Name FROM @tables ORDER BY Name;
 SET @module=N'CREATE OR ALTER TRIGGER dbo.'+QUOTENAME('TR_'+@table+'_Immutable')+N' ON dbo.'+QUOTENAME(@table)+N' AFTER UPDATE,DELETE AS
  BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52406,''Transfer lot draft audit is immutable.'',1;END;';
 EXEC sys.sp_executesql @module;
 IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
 BEGIN SET @module=N'DENY INSERT,UPDATE,DELETE ON dbo.'+QUOTENAME(@table)+N' TO warehouse_stock_operator;';EXEC sys.sp_executesql @module;END;
 DELETE @tables WHERE Name=@table;
END;
COMMIT;
