-- Inactive isolated request storage and settlement audit schema. No stock writes, native hooks or SKU activation.
-- TRANSFER_RECEIVE remains blocked by 025 until an atomic settlement helper is separately installed and verified.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
 THROW 52600,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.TransferLotPostingLines','U') IS NULL OR OBJECT_ID('dbo.ApplyLotTransferPosting','P') IS NULL
 THROW 52601,'Revised migrations through 025 required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52602,'Cannot lock transfer receipt draft installation.',1;
IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
 OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
  AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
 THROW 52601,'Intact inactive trusted activation guard required.',1;
IF OBJECT_ID('dbo.TransferLotReceiveDrafts','U') IS NULL
BEGIN
 CREATE TABLE dbo.TransferLotReceiveDrafts(
  RequestId uniqueidentifier NOT NULL PRIMARY KEY,TransferId int NOT NULL REFERENCES dbo.StockTransfers(TransferId),
  ShipmentPostingId bigint NOT NULL REFERENCES dbo.TransferLotPostings(PostingId),FromWarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),
  ToWarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),Revision int NOT NULL CHECK(Revision>0),ExpectedRevision int NOT NULL CHECK(ExpectedRevision BETWEEN 0 AND 2147483646),
  EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),SourceVersion char(64) NOT NULL,RequestHash char(64) NOT NULL,FrozenHash char(64) NOT NULL,
  PolicyVersion binary(8) NOT NULL,PlannedWarehouseDate date NOT NULL,SnapshotAtUtc datetime2 NOT NULL,CreatedAtUtc datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  Note nvarchar(250) NULL,LossAuthorizedByEmployeeId int NULL REFERENCES dbo.Employees(EmployeeId),
  NativeCount int NOT NULL CHECK(NativeCount BETWEEN 1 AND 50),ProductCount int NOT NULL CHECK(ProductCount BETWEEN 1 AND 50),OriginCount int NOT NULL CHECK(OriginCount BETWEEN 1 AND 500),
  NativeInputCount int NOT NULL CHECK(NativeInputCount BETWEEN 1 AND 50),LotInputCount int NOT NULL CHECK(LotInputCount BETWEEN 0 AND 500),
  CONSTRAINT UQ_TransferLotReceiveDrafts_Revision UNIQUE(TransferId,Revision),
  CONSTRAINT UQ_TransferLotReceiveDrafts_Context UNIQUE(RequestId,TransferId,ShipmentPostingId,FromWarehouseId,ToWarehouseId),
  CONSTRAINT CK_TransferLotReceiveDrafts_Context CHECK(FromWarehouseId<>ToWarehouseId AND Revision=ExpectedRevision+1 AND NativeInputCount<=NativeCount AND LotInputCount<=OriginCount
   AND(LossAuthorizedByEmployeeId IS NULL OR LossAuthorizedByEmployeeId=EmployeeId)),
  CONSTRAINT CK_TransferLotReceiveDrafts_Hash CHECK(LEN(SourceVersion)=64 AND LEN(RequestHash)=64 AND LEN(FrozenHash)=64
   AND SourceVersion COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%' AND RequestHash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'
   AND FrozenHash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9A-F]%'),
  CONSTRAINT CK_TransferLotReceiveDrafts_Time CHECK(SnapshotAtUtc<=CreatedAtUtc),
  CONSTRAINT CK_TransferLotReceiveDrafts_Note CHECK(Note IS NULL OR(LEN(Note)>0 AND DATALENGTH(Note)=DATALENGTH(LTRIM(RTRIM(Note)))))
 );
 CREATE TABLE dbo.TransferLotReceiveDraftNativeLines(
  RequestId uniqueidentifier NOT NULL REFERENCES dbo.TransferLotReceiveDrafts(RequestId),TransferDetailId int NOT NULL CHECK(TransferDetailId>0),
  ProductId int NOT NULL REFERENCES dbo.Products(ProductId),FromLocationId int NOT NULL REFERENCES dbo.WarehouseLocations(LocationId),ToLocationId int NOT NULL REFERENCES dbo.WarehouseLocations(LocationId),
  ShippedQuantity decimal(18,2) NOT NULL CHECK(ShippedQuantity>0),IsTracked bit NOT NULL,PriorReceived decimal(18,2) NOT NULL CHECK(PriorReceived>=0),
  PriorLost decimal(18,2) NOT NULL CHECK(PriorLost>=0),PriorPending decimal(18,2) NOT NULL CHECK(PriorPending>=0),IsSelected bit NOT NULL,
  Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),LostQuantity decimal(18,2) NOT NULL CHECK(LostQuantity>=0),
  CONSTRAINT PK_TransferLotReceiveDraftNativeLines PRIMARY KEY(RequestId,TransferDetailId),
  CONSTRAINT UQ_TransferLotReceiveDraftNativeLines_Context UNIQUE(RequestId,TransferDetailId,ProductId),
  CONSTRAINT CK_TransferLotReceiveDraftNativeLines_Quantity CHECK(FromLocationId<>ToLocationId AND PriorReceived+PriorLost+PriorPending=ShippedQuantity
   AND Quantity+LostQuantity<=PriorPending AND((IsSelected=1 AND Quantity+LostQuantity>0) OR(IsSelected=0 AND Quantity=0 AND LostQuantity=0)))
 );
 CREATE TABLE dbo.TransferLotReceiveDraftProducts(
  RequestId uniqueidentifier NOT NULL REFERENCES dbo.TransferLotReceiveDrafts(RequestId),ProductId int NOT NULL REFERENCES dbo.ProductLotSettings(ProductId),ExpiryRequired bit NOT NULL,
  CONSTRAINT PK_TransferLotReceiveDraftProducts PRIMARY KEY(RequestId,ProductId)
 );
 CREATE TABLE dbo.TransferLotReceiveDraftOrigins(
  RequestId uniqueidentifier NOT NULL REFERENCES dbo.TransferLotReceiveDrafts(RequestId),ShipmentItemId bigint NOT NULL,TransferId int NOT NULL,TransferDetailId int NOT NULL,
  ProductId int NOT NULL,LotId int NOT NULL,ShippedQuantity decimal(18,2) NOT NULL CHECK(ShippedQuantity>0),PriorReceived decimal(18,2) NOT NULL CHECK(PriorReceived>=0),
  PriorLost decimal(18,2) NOT NULL CHECK(PriorLost>=0),Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),LostQuantity decimal(18,2) NOT NULL CHECK(LostQuantity>=0),DestinationBalanceVersion binary(8) NULL,
  CONSTRAINT PK_TransferLotReceiveDraftOrigins PRIMARY KEY(RequestId,ShipmentItemId),
  CONSTRAINT UQ_TransferLotReceiveDraftOrigins_Lot UNIQUE(RequestId,TransferDetailId,LotId),
  CONSTRAINT FK_TransferLotReceiveDraftOrigins_Native FOREIGN KEY(RequestId,TransferDetailId,ProductId) REFERENCES dbo.TransferLotReceiveDraftNativeLines(RequestId,TransferDetailId,ProductId),
  CONSTRAINT FK_TransferLotReceiveDraftOrigins_Source FOREIGN KEY(ShipmentItemId,TransferId,TransferDetailId,ProductId,LotId)
   REFERENCES dbo.TransferLotPostingLines(ShipmentItemId,TransferId,TransferDetailId,ProductId,LotId),
  CONSTRAINT CK_TransferLotReceiveDraftOrigins_Quantity CHECK(PriorReceived+PriorLost<=ShippedQuantity AND Quantity+LostQuantity<=ShippedQuantity-PriorReceived-PriorLost
   AND(Quantity>0 OR DestinationBalanceVersion IS NULL))
 );
 -- Audit tables reserved for the future atomic receive helper. Creating them does not authorize stock posting.
 CREATE TABLE dbo.TransferLotReceivePostings(
  PostingId bigint NOT NULL PRIMARY KEY REFERENCES dbo.StockPostings(PostingId),TransferReceiptId int NOT NULL UNIQUE,TransferId int NOT NULL,
  ShipmentPostingId bigint NOT NULL REFERENCES dbo.TransferLotPostings(PostingId),DraftRequestId uniqueidentifier NOT NULL UNIQUE,
  FromWarehouseId int NOT NULL,ToWarehouseId int NOT NULL,WarehouseDate date NOT NULL,ValidatedAtUtc datetime2 NOT NULL,
  LossConfirmedByEmployeeId int NULL REFERENCES dbo.Employees(EmployeeId),
  CONSTRAINT UQ_TransferLotReceivePostings_Context UNIQUE(PostingId,TransferReceiptId,TransferId,DraftRequestId,ToWarehouseId),
  CONSTRAINT FK_TransferLotReceivePostings_Native FOREIGN KEY(TransferReceiptId,TransferId) REFERENCES dbo.TransferReceipts(TransferReceiptId,TransferId),
  CONSTRAINT FK_TransferLotReceivePostings_Draft FOREIGN KEY(DraftRequestId,TransferId,ShipmentPostingId,FromWarehouseId,ToWarehouseId)
   REFERENCES dbo.TransferLotReceiveDrafts(RequestId,TransferId,ShipmentPostingId,FromWarehouseId,ToWarehouseId)
 );
 CREATE TABLE dbo.TransferLotReceivePostingLines(
  PostingId bigint NOT NULL,TransferReceiptId int NOT NULL,TransferId int NOT NULL,DraftRequestId uniqueidentifier NOT NULL,
  ShipmentItemId bigint NOT NULL,TransferDetailId int NOT NULL,WarehouseId int NOT NULL,LocationId int NOT NULL,ProductId int NOT NULL,LotId int NOT NULL,
  Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),LostQuantity decimal(18,2) NOT NULL CHECK(LostQuantity>=0),ArrivalAtUtc datetime2(3) NULL,
  LossConfirmedByEmployeeId int NULL REFERENCES dbo.Employees(EmployeeId),
  CONSTRAINT PK_TransferLotReceivePostingLines PRIMARY KEY(PostingId,ShipmentItemId),
  CONSTRAINT FK_TransferLotReceivePostingLines_Header FOREIGN KEY(PostingId,TransferReceiptId,TransferId,DraftRequestId,WarehouseId)
   REFERENCES dbo.TransferLotReceivePostings(PostingId,TransferReceiptId,TransferId,DraftRequestId,ToWarehouseId),
  CONSTRAINT FK_TransferLotReceivePostingLines_Draft FOREIGN KEY(DraftRequestId,ShipmentItemId) REFERENCES dbo.TransferLotReceiveDraftOrigins(RequestId,ShipmentItemId),
  CONSTRAINT FK_TransferLotReceivePostingLines_Source FOREIGN KEY(ShipmentItemId,TransferId,TransferDetailId,ProductId,LotId)
   REFERENCES dbo.TransferLotPostingLines(ShipmentItemId,TransferId,TransferDetailId,ProductId,LotId),
  CONSTRAINT FK_TransferLotReceivePostingLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
  CONSTRAINT CK_TransferLotReceivePostingLines_Quantity CHECK(Quantity+LostQuantity>0 AND((Quantity>0 AND ArrivalAtUtc IS NOT NULL) OR(Quantity=0 AND ArrivalAtUtc IS NULL))
   AND((LostQuantity>0 AND LossConfirmedByEmployeeId IS NOT NULL) OR(LostQuantity=0 AND LossConfirmedByEmployeeId IS NULL)))
 );
END;
IF OBJECT_ID('dbo.TransferLotReceiveDraftNativeLines','U') IS NULL OR OBJECT_ID('dbo.TransferLotReceiveDraftProducts','U') IS NULL
 OR OBJECT_ID('dbo.TransferLotReceiveDraftOrigins','U') IS NULL OR OBJECT_ID('dbo.TransferLotReceivePostings','U') IS NULL OR OBJECT_ID('dbo.TransferLotReceivePostingLines','U') IS NULL
 THROW 52603,'Partial receipt draft/audit schema; inspect before retrying.',1;
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceiveDrafts_Context ON dbo.TransferLotReceiveDrafts AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR ISNULL(APPLOCK_MODE(''public'',N''dbo.PostStockDocument'',''Transaction''),''NoLock'')<>''Exclusive''
  THROW 52604,''Receipt preparation requires its owning lock and transaction.'',1;
 IF EXISTS(SELECT 1 FROM inserted i LEFT JOIN dbo.StockTransfers n ON n.TransferId=i.TransferId
  LEFT JOIN dbo.TransferLotPostings s ON s.PostingId=i.ShipmentPostingId AND s.TransferId=i.TransferId AND s.FromWarehouseId=i.FromWarehouseId AND s.ToWarehouseId=i.ToWarehouseId AND s.Mode=''S''
  LEFT JOIN dbo.StockPostings p ON p.PostingId=s.PostingId AND p.TransferId=s.TransferId AND p.IsTransferDispatch=1
  LEFT JOIN dbo.WarehouseLotPolicies policy ON policy.WarehouseId=i.ToWarehouseId LEFT JOIN sys.time_zone_info zone ON zone.name=policy.WindowsTimeZoneId
  WHERE n.TransferId IS NULL OR n.Status<>''IN_TRANSIT'' OR n.FromWarehouseId<>i.FromWarehouseId OR n.ToWarehouseId<>i.ToWarehouseId OR s.PostingId IS NULL OR p.PostingId IS NULL
   OR i.NativeCount<>(SELECT COUNT(*) FROM dbo.StockTransferDetails d WHERE d.TransferId=i.TransferId)
   OR i.Revision<>ISNULL((SELECT MAX(old.Revision) FROM dbo.TransferLotReceiveDrafts old WHERE old.TransferId=i.TransferId AND old.RequestId<>i.RequestId),0)+1
   OR NOT EXISTS(SELECT 1 FROM dbo.Employees e WHERE e.EmployeeId=i.EmployeeId AND e.IsActive=1)
   OR policy.WarehouseId IS NULL OR policy.Version<>i.PolicyVersion OR policy.PolicyApproved<>1 OR zone.name IS NULL OR NULLIF(LTRIM(RTRIM(policy.PolicyEvidence)),N'''') IS NULL
   OR i.PlannedWarehouseDate<>CONVERT(date,i.SnapshotAtUtc AT TIME ZONE ''UTC'' AT TIME ZONE ISNULL(zone.name,N''UTC'')))
  THROW 52605,''Receipt needs current native transit, immutable dispatch, actor, revision and destination policy.'',1;
END;');
EXEC(N'CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceiveDraftOrigins_Complete ON dbo.TransferLotReceiveDraftOrigins AFTER INSERT AS
BEGIN SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM(SELECT DISTINCT RequestId FROM inserted)i JOIN dbo.TransferLotReceiveDrafts h ON h.RequestId=i.RequestId
  JOIN dbo.TransferLotPostings ship ON ship.PostingId=h.ShipmentPostingId JOIN dbo.TransferLotDrafts sd ON sd.RequestId=ship.DraftRequestId
  WHERE h.NativeCount<>sd.NativeCount OR h.OriginCount<>sd.AllocationCount
   OR h.NativeCount<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=h.RequestId)
   OR h.ProductCount<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftProducts p WHERE p.RequestId=h.RequestId)
   OR h.ProductCount<>(SELECT COUNT(DISTINCT ProductId) FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=h.RequestId AND n.IsTracked=1)
   OR h.OriginCount<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId)
   OR h.NativeInputCount<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=h.RequestId AND n.IsSelected=1)
   OR h.LotInputCount<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId AND a.Quantity+a.LostQuantity>0)
   OR EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n LEFT JOIN dbo.StockTransferDetails live ON live.TransferId=h.TransferId AND live.TransferDetailId=n.TransferDetailId
    LEFT JOIN dbo.TransferLineProgress progress ON progress.TransferId=h.TransferId AND progress.TransferDetailId=n.TransferDetailId
    LEFT JOIN dbo.TransferLotDraftNativeLines frozen ON frozen.RequestId=ship.DraftRequestId AND frozen.TransferDetailId=n.TransferDetailId
    LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=n.ProductId
    WHERE n.RequestId=h.RequestId AND(live.TransferDetailId IS NULL OR frozen.TransferDetailId IS NULL OR progress.TransferDetailId IS NULL
     OR live.ProductId<>n.ProductId OR live.FromWarehouseId<>h.FromWarehouseId OR live.ToWarehouseId<>h.ToWarehouseId OR live.FromLocationId<>n.FromLocationId OR live.ToLocationId<>n.ToLocationId OR live.Quantity<>n.ShippedQuantity
     OR frozen.ProductId<>n.ProductId OR frozen.FromLocationId<>n.FromLocationId OR frozen.ToLocationId<>n.ToLocationId OR frozen.Quantity<>n.ShippedQuantity OR frozen.IsTracked<>n.IsTracked
     OR ISNULL(CONVERT(int,cfg.TrackingEnabled),0)<>n.IsTracked OR progress.Received<>n.PriorReceived OR progress.Lost<>n.PriorLost OR progress.Pending<>n.PriorPending
     OR(n.IsTracked=1 AND(n.ShippedQuantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),a.ShippedQuantity)) FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId AND a.TransferDetailId=n.TransferDetailId),0)
      OR n.PriorReceived<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),a.PriorReceived)) FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId AND a.TransferDetailId=n.TransferDetailId),0)
      OR n.PriorLost<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),a.PriorLost)) FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId AND a.TransferDetailId=n.TransferDetailId),0)
      OR n.Quantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),a.Quantity)) FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId AND a.TransferDetailId=n.TransferDetailId),0)
      OR n.LostQuantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),a.LostQuantity)) FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId AND a.TransferDetailId=n.TransferDetailId),0)))
     OR(n.IsTracked=0 AND EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftOrigins a WHERE a.RequestId=h.RequestId AND a.TransferDetailId=n.TransferDetailId))))
   OR EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftProducts p LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=p.ProductId
    WHERE p.RequestId=h.RequestId AND(cfg.ProductId IS NULL OR cfg.TrackingEnabled<>1 OR cfg.ExpiryRequired<>p.ExpiryRequired
     OR NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=h.RequestId AND n.ProductId=p.ProductId AND n.IsTracked=1)))
   OR EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftOrigins a JOIN dbo.TransferLotPostingLines src ON src.ShipmentItemId=a.ShipmentItemId
    WHERE a.RequestId=h.RequestId AND(a.TransferId<>h.TransferId OR src.PostingId<>h.ShipmentPostingId OR a.ShippedQuantity<>src.Quantity))
   OR(EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=h.RequestId AND n.LostQuantity>0)
    AND(h.LossAuthorizedByEmployeeId IS NULL OR h.LossAuthorizedByEmployeeId<>h.EmployeeId))
   OR(NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=h.RequestId AND n.LostQuantity>0) AND h.LossAuthorizedByEmployeeId IS NOT NULL)
   OR(EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=h.RequestId AND(n.LostQuantity>0 OR n.PriorPending>n.Quantity)) AND h.Note IS NULL))
  THROW 52606,''Receipt draft must cover the entire frozen shipment and separate native received/lost quantities.'',1;
END;');
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceiveDrafts_Immutable ON dbo.TransferLotReceiveDrafts AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52607,'Receipt draft audit is immutable.',1;END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceiveDraftNativeLines_Immutable ON dbo.TransferLotReceiveDraftNativeLines AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52607,'Receipt native snapshot is immutable.',1;END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceiveDraftProducts_Immutable ON dbo.TransferLotReceiveDraftProducts AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52607,'Receipt SKU snapshot is immutable.',1;END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceiveDraftOrigins_Immutable ON dbo.TransferLotReceiveDraftOrigins AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52607,'Receipt origin snapshot is immutable.',1;END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceivePostings_Immutable ON dbo.TransferLotReceivePostings AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52607,'Settlement header audit is immutable.',1;END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceivePostingLines_Immutable ON dbo.TransferLotReceivePostingLines AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52607,'Settlement movement audit is immutable.',1;END;
GO
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotReceiveDrafts TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotReceiveDraftNativeLines TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotReceiveDraftProducts TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotReceiveDraftOrigins TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotReceivePostings TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotReceivePostingLines TO warehouse_stock_operator;
END;
COMMIT;
