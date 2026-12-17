-- Inactive isolated integration: internal moves and interwarehouse dispatch only.
-- Receipt/partial settlement is deliberately still blocked until its own atomic helper is installed and verified.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
 THROW 52500,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.TransferLotDraftAllocations','U') IS NULL OR COL_LENGTH('dbo.TransferLotDraftNativeLines','ToQuarantine') IS NULL
 OR OBJECT_ID('dbo.ApplyLotCountPosting','P') IS NULL THROW 52501,'Revised migrations through 024 required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52502,'Cannot lock transfer lot posting installation.',1;
IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
 OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
  AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
 THROW 52501,'Intact inactive trusted activation guard required.',1;
IF OBJECT_ID('dbo.TransferLotPostings','U') IS NULL
BEGIN
 CREATE TABLE dbo.TransferLotPostings(
  PostingId bigint NOT NULL PRIMARY KEY REFERENCES dbo.StockPostings(PostingId),TransferId int NOT NULL UNIQUE REFERENCES dbo.StockTransfers(TransferId),
  DraftRequestId uniqueidentifier NOT NULL,FromWarehouseId int NOT NULL,ToWarehouseId int NOT NULL,Mode char(1) NOT NULL,
  WarehouseDate date NOT NULL,ValidatedAtUtc datetime2 NOT NULL,
  CONSTRAINT UQ_TransferLotPostings_Context UNIQUE(PostingId,TransferId,DraftRequestId,FromWarehouseId,ToWarehouseId,Mode),
  CONSTRAINT FK_TransferLotPostings_Draft FOREIGN KEY(DraftRequestId,TransferId,FromWarehouseId,ToWarehouseId,Mode)
   REFERENCES dbo.TransferLotDrafts(RequestId,TransferId,FromWarehouseId,ToWarehouseId,Mode),
  CONSTRAINT CK_TransferLotPostings_Mode CHECK(Mode COLLATE Latin1_General_100_BIN2 IN('M','S')
   AND((Mode='M' AND FromWarehouseId=ToWarehouseId) OR(Mode='S' AND FromWarehouseId<>ToWarehouseId)))
 );
 CREATE TABLE dbo.TransferLotPostingLines(
  ShipmentItemId bigint IDENTITY NOT NULL PRIMARY KEY,PostingId bigint NOT NULL,TransferId int NOT NULL,DraftRequestId uniqueidentifier NOT NULL,
  FromWarehouseId int NOT NULL,ToWarehouseId int NOT NULL,Mode char(1) NOT NULL,TransferDetailId int NOT NULL,
  FromLocationId int NOT NULL,ToLocationId int NOT NULL,ProductId int NOT NULL,LotId int NOT NULL,
  Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),SourceBalanceVersion binary(8) NOT NULL,
  LotCode nvarchar(80) NOT NULL,ManufactureDate date NULL,ExpiryDate date NULL,IsVerified bit NOT NULL,
  SourceReceivedAt datetime2 NULL,IsOpeningCohort bit NOT NULL,
  CONSTRAINT UQ_TransferLotPostingLines_Source UNIQUE(PostingId,TransferDetailId,LotId),
  CONSTRAINT UQ_TransferLotPostingLines_ReceiptContext UNIQUE(ShipmentItemId,TransferId,TransferDetailId,ProductId,LotId),
  CONSTRAINT FK_TransferLotPostingLines_Header FOREIGN KEY(PostingId,TransferId,DraftRequestId,FromWarehouseId,ToWarehouseId,Mode)
   REFERENCES dbo.TransferLotPostings(PostingId,TransferId,DraftRequestId,FromWarehouseId,ToWarehouseId,Mode),
  CONSTRAINT FK_TransferLotPostingLines_Native FOREIGN KEY(TransferDetailId,TransferId) REFERENCES dbo.StockTransferDetails(TransferDetailId,TransferId),
  CONSTRAINT FK_TransferLotPostingLines_Draft FOREIGN KEY(DraftRequestId,TransferDetailId,LotId) REFERENCES dbo.TransferLotDraftAllocations(RequestId,TransferDetailId,LotId),
  CONSTRAINT FK_TransferLotPostingLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
  CONSTRAINT FK_TransferLotPostingLines_From FOREIGN KEY(FromLocationId,FromWarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
  CONSTRAINT FK_TransferLotPostingLines_To FOREIGN KEY(ToLocationId,ToWarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
  CONSTRAINT CK_TransferLotPostingLines_Locations CHECK(FromLocationId<>ToLocationId),
  CONSTRAINT CK_TransferLotPostingLines_Dates CHECK(ManufactureDate IS NULL OR ExpiryDate IS NULL OR ManufactureDate<=ExpiryDate),
  CONSTRAINT CK_TransferLotPostingLines_Ship CHECK(Mode<>'S' OR(IsVerified=1 AND SourceReceivedAt IS NOT NULL AND LotCode<>N'__UNVERIFIED__'))
 );
END;
IF OBJECT_ID('dbo.TransferLotPostingLines','U') IS NULL THROW 52503,'Partial transfer ledger installation; inspect before retrying.',1;
GO
CREATE OR ALTER PROCEDURE dbo.ValidateLotTransferPosting
 @PostingId bigint,@TransferId int,@Mode char(1),@AfterAggregate bit,@Draft uniqueidentifier OUTPUT,@Utc datetime2 OUTPUT,@Day date OUTPUT
AS
BEGIN
 SET NOCOUNT ON;SET @Draft=NULL;
 IF XACT_STATE()<>1 OR @@TRANCOUNT=0 OR @Mode IS NULL OR @Mode COLLATE Latin1_General_100_BIN2 NOT IN('M','S') OR @AfterAggregate IS NULL
  OR OBJECT_ID('tempdb..#StockDelta') IS NULL
  OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
  THROW 52504,'Transfer lots require the owning posting transaction, delta and lock.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.StockTransferDetails n JOIN dbo.ProductLotSettings c ON c.ProductId=n.ProductId AND c.TrackingEnabled=1 WHERE n.TransferId=@TransferId)
 BEGIN
  IF EXISTS(SELECT 1 FROM dbo.TransferLotDrafts WHERE TransferId=@TransferId) THROW 52505,'Draft tracking changed; inspect before posting.',1;
  RETURN;
 END;
 DECLARE @from int,@to int,@policy binary(8),@planned date,@snapshot datetime2,@native int,@tracked int,@products int,@allocations int,
  @zone sysname,@inclusive bit,@opening bit;
 SELECT TOP(1) @Draft=RequestId,@from=FromWarehouseId,@to=ToWarehouseId,@policy=PolicyVersion,@planned=PlannedWarehouseDate,@snapshot=SnapshotAtUtc,
  @native=NativeCount,@tracked=TrackedCount,@products=ProductCount,@allocations=AllocationCount
 FROM dbo.TransferLotDrafts WITH(UPDLOCK,HOLDLOCK) WHERE TransferId=@TransferId ORDER BY Revision DESC;
 IF @Draft IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.TransferLotDrafts WHERE RequestId=@Draft AND Mode=@Mode)
  OR NOT EXISTS(SELECT 1 FROM dbo.StockTransfers t JOIN dbo.StockPostings p ON p.TransferId=t.TransferId
    JOIN dbo.Employees e ON e.EmployeeId=p.PostedBy AND e.IsActive=1
    WHERE t.TransferId=@TransferId AND t.Status='APPROVED' AND t.FromWarehouseId=@from AND t.ToWarehouseId=@to
     AND p.PostingId=@PostingId AND p.TransferReceiptId IS NULL AND p.IsTransferDispatch=CASE WHEN @Mode='S' THEN 1 ELSE 0 END)
  OR EXISTS(SELECT 1 FROM dbo.TransferLotPostings WHERE PostingId=@PostingId OR TransferId=@TransferId)
  OR NOT EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseId=@from AND IsActive=1)
  OR NOT EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseId=@to AND IsActive=1)
  THROW 52505,'Current unposted transfer, actor and latest complete draft required.',1;
 IF @native<>(SELECT COUNT(*) FROM dbo.StockTransferDetails WHERE TransferId=@TransferId)
  OR @native<>(SELECT COUNT(*) FROM dbo.TransferLotDraftNativeLines WHERE RequestId=@Draft)
  OR @tracked<>(SELECT COUNT(*) FROM dbo.TransferLotDraftNativeLines WHERE RequestId=@Draft AND IsTracked=1)
  OR @products<>(SELECT COUNT(*) FROM dbo.TransferLotDraftProducts WHERE RequestId=@Draft)
  OR @products<>(SELECT COUNT(DISTINCT ProductId) FROM dbo.TransferLotDraftNativeLines WHERE RequestId=@Draft AND IsTracked=1)
  OR @allocations<>(SELECT COUNT(*) FROM dbo.TransferLotDraftAllocations WHERE RequestId=@Draft)
  OR EXISTS(SELECT 1 FROM dbo.TransferLotDraftNativeLines f LEFT JOIN dbo.StockTransferDetails n ON n.TransferDetailId=f.TransferDetailId AND n.TransferId=@TransferId
   LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=f.ProductId LEFT JOIN dbo.Products p ON p.ProductId=f.ProductId
   LEFT JOIN dbo.WarehouseLocations src ON src.LocationId=f.FromLocationId AND src.WarehouseId=@from
   LEFT JOIN dbo.WarehouseLocations dst ON dst.LocationId=f.ToLocationId AND dst.WarehouseId=@to
   WHERE f.RequestId=@Draft AND(n.TransferDetailId IS NULL OR n.ProductId<>f.ProductId OR n.FromWarehouseId<>@from OR n.ToWarehouseId<>@to
    OR n.FromLocationId<>f.FromLocationId OR n.ToLocationId<>f.ToLocationId OR n.Quantity<>f.Quantity OR f.FromLocationId=f.ToLocationId
    OR f.IsTracked<>ISNULL(CONVERT(int,cfg.TrackingEnabled),0) OR f.ProductActive<>1 OR p.ProductId IS NULL OR p.IsActive<>1
    OR src.LocationId IS NULL OR dst.LocationId IS NULL OR src.IsActive<>1 OR dst.IsActive<>1
    OR src.IsQuarantine<>f.FromQuarantine OR dst.IsQuarantine<>f.ToQuarantine
    OR(@Mode='S' AND(src.IsQuarantine=1 OR dst.IsQuarantine=1)) OR(@Mode='M' AND src.IsQuarantine=1 AND dst.IsQuarantine=0)
    OR(f.IsTracked=1 AND f.Quantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),a.Quantity)) FROM dbo.TransferLotDraftAllocations a WHERE a.RequestId=@Draft AND a.TransferDetailId=f.TransferDetailId),0))
    OR(f.IsTracked=0 AND EXISTS(SELECT 1 FROM dbo.TransferLotDraftAllocations a WHERE a.RequestId=@Draft AND a.TransferDetailId=f.TransferDetailId))))
  OR EXISTS(SELECT 1 FROM dbo.TransferLotDraftProducts f LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=f.ProductId
   WHERE f.RequestId=@Draft AND(cfg.ProductId IS NULL OR cfg.TrackingEnabled<>1 OR cfg.ExpiryRequired<>f.ExpiryRequired
    OR NOT EXISTS(SELECT 1 FROM dbo.TransferLotDraftNativeLines n WHERE n.RequestId=@Draft AND n.ProductId=f.ProductId AND n.IsTracked=1)
    OR NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=@from AND r.ProductId=f.ProductId)
    OR NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=@to AND r.ProductId=f.ProductId)))
  OR EXISTS(SELECT 1 FROM dbo.TransferLotDraftAllocations a LEFT JOIN dbo.TransferLotDraftNativeLines n
   ON n.RequestId=a.RequestId AND n.TransferDetailId=a.TransferDetailId AND n.ProductId=a.ProductId AND n.FromLocationId=a.FromLocationId AND n.ToLocationId=a.ToLocationId
   WHERE a.RequestId=@Draft AND(n.TransferDetailId IS NULL OR n.IsTracked<>1))
  THROW 52506,'Frozen native, SKU policy, opening or allocation coverage changed.',1;
 SELECT @zone=z.name,@inclusive=p.ExpiryDayInclusive,@opening=p.OpeningCohortFifoAllowed FROM dbo.WarehouseLotPolicies p WITH(UPDLOCK,HOLDLOCK)
  JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId WHERE p.WarehouseId=@from AND p.Version=@policy AND p.PolicyApproved=1
   AND NULLIF(LTRIM(RTRIM(p.PolicyEvidence)),N'') IS NOT NULL;
 IF @zone IS NULL THROW 52507,'Approved source warehouse policy changed.',1;
 SET @Utc=SYSUTCDATETIME();SET @Day=CONVERT(date,@Utc AT TIME ZONE 'UTC' AT TIME ZONE @zone);
 IF @planned<>@Day OR @snapshot>@Utc THROW 52507,'Source warehouse day changed or snapshot is in the future.',1;
 -- Compare the entire native gross delta, including untracked lines and counterflow.
 SELECT v.WarehouseId,v.LocationId,n.ProductId,CONVERT(decimal(28,2),SUM(v.OutQty)) AS OutQty,CONVERT(decimal(28,2),SUM(v.InQty)) AS InQty INTO #ExpectedTransferNative
 FROM dbo.TransferLotDraftNativeLines n CROSS APPLY(VALUES
  (@from,n.FromLocationId,CONVERT(decimal(28,2),n.Quantity),CONVERT(decimal(28,2),0)),
  (@to,n.ToLocationId,CONVERT(decimal(28,2),0),CONVERT(decimal(28,2),CASE WHEN @Mode='M' THEN n.Quantity ELSE 0 END)))v(WarehouseId,LocationId,OutQty,InQty)
 WHERE n.RequestId=@Draft AND(v.OutQty<>0 OR v.InQty<>0) GROUP BY v.WarehouseId,v.LocationId,n.ProductId;
 IF EXISTS(SELECT 1 FROM #StockDelta GROUP BY WarehouseId,LocationId,ProductId HAVING COUNT(*)>1)
  OR EXISTS(SELECT 1 FROM #ExpectedTransferNative e FULL JOIN #StockDelta d ON d.WarehouseId=e.WarehouseId AND d.LocationId=e.LocationId AND d.ProductId=e.ProductId
   WHERE e.ProductId IS NULL OR d.ProductId IS NULL OR e.OutQty<>d.OutQty OR e.InQty<>d.InQty)
  THROW 52508,'Transfer native gross delta differs from complete frozen lines.',1;
 IF EXISTS(SELECT 1 FROM #ExpectedTransferNative d LEFT JOIN dbo.Stock s WITH(UPDLOCK,HOLDLOCK)
   ON s.WarehouseId=d.WarehouseId AND s.LocationId=d.LocationId AND s.ProductId=d.ProductId
   WHERE CONVERT(decimal(28,2),ISNULL(s.Quantity,0))+CASE WHEN @AfterAggregate=0 THEN d.InQty-d.OutQty ELSE 0 END NOT BETWEEN 0 AND 9999999999999999.99)
  THROW 52513,'Native transfer target capacity is invalid.',1;
 IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN dbo.TransferLotDraftProducts t ON t.RequestId=@Draft AND t.ProductId=s.ProductId
   LEFT JOIN #StockDelta d ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),b.Quantity))) AS Quantity FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
    WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
   WHERE s.WarehouseId=@from AND s.Quantity<>ISNULL(q.Quantity,0)+CASE WHEN @AfterAggregate=1 THEN ISNULL(d.InQty,0)-ISNULL(d.OutQty,0) ELSE 0 END)
  OR EXISTS(SELECT 1 FROM dbo.StockLotBalances b JOIN dbo.TransferLotDraftProducts t ON t.RequestId=@Draft AND t.ProductId=b.ProductId
   WHERE b.WarehouseId=@from AND NOT EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId=b.WarehouseId AND s.LocationId=b.LocationId AND s.ProductId=b.ProductId))
  THROW 52509,'Complete source warehouse lot and aggregate stock do not reconcile.',1;
 IF EXISTS(SELECT 1 FROM dbo.TransferLotDraftAllocations a LEFT JOIN dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
   ON b.WarehouseId=@from AND b.LocationId=a.FromLocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
   LEFT JOIN dbo.InventoryLots l ON l.LotId=a.LotId AND l.ProductId=a.ProductId
   LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=@from AND age.ProductId=a.ProductId AND age.LotId=a.LotId
   WHERE a.RequestId=@Draft AND(b.LotId IS NULL OR b.Version<>a.ExpectedBalanceVersion
    OR EXISTS(SELECT CONVERT(varbinary(max),l.LotCode),l.ManufactureDate,l.ExpiryDate,l.IsVerified,age.ReceivedAt,ISNULL(age.HasOpeningCohort,0)
      EXCEPT SELECT CONVERT(varbinary(max),a.LotCode),a.ManufactureDate,a.ExpiryDate,a.IsVerified,a.SourceReceivedAt,a.IsOpeningCohort)))
  OR EXISTS(SELECT 1 FROM dbo.TransferLotDraftAllocations a JOIN dbo.StockLotBalances b ON b.WarehouseId=@from AND b.LocationId=a.FromLocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
   WHERE a.RequestId=@Draft GROUP BY a.ProductId,a.FromLocationId,a.LotId,b.Quantity HAVING SUM(CONVERT(decimal(28,2),a.Quantity))>b.Quantity)
  THROW 52510,'Source lot version, metadata, warehouse age or original gross quantity changed.',1;
 SELECT b.LocationId,b.ProductId,b.LotId,b.Quantity,l.ExpiryDate,age.ReceivedAt,cfg.ExpiryRequired INTO #EligibleTransferLots
 FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK) JOIN dbo.TransferLotDraftProducts cfg ON cfg.RequestId=@Draft AND cfg.ProductId=b.ProductId
 JOIN dbo.InventoryLots l ON l.LotId=b.LotId AND l.ProductId=b.ProductId AND l.IsVerified=1 AND l.LotCode<>N'__UNVERIFIED__'
 JOIN dbo.Products p ON p.ProductId=b.ProductId AND p.IsActive=1 JOIN dbo.Warehouses w ON w.WarehouseId=b.WarehouseId AND w.IsActive=1
 JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId AND loc.IsActive=1 AND loc.IsQuarantine=0
 JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
 WHERE b.WarehouseId=@from AND b.Quantity>0 AND age.ReceivedAt<=@Utc AND(age.HasOpeningCohort=0 OR @opening=1)
  AND(l.ManufactureDate IS NULL OR l.ManufactureDate<=@Day)
  AND((l.ExpiryDate IS NULL AND cfg.ExpiryRequired=0) OR l.ExpiryDate>@Day OR(l.ExpiryDate=@Day AND @inclusive=1));
 SELECT a.ProductId,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),a.Quantity))) AS Quantity INTO #TransferEligibleRemoved
 FROM dbo.TransferLotDraftAllocations a JOIN #EligibleTransferLots e ON e.ProductId=a.ProductId AND e.LocationId=a.FromLocationId AND e.LotId=a.LotId
 JOIN dbo.TransferLotDraftNativeLines n ON n.RequestId=a.RequestId AND n.TransferDetailId=a.TransferDetailId
 WHERE a.RequestId=@Draft AND(@Mode='S' OR n.ToQuarantine=1) GROUP BY a.ProductId;
 IF EXISTS(SELECT 1 FROM #TransferEligibleRemoved demand
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),Quantity))) AS Quantity FROM #EligibleTransferLots e WHERE e.ProductId=demand.ProductId)eligible
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),r.Held))) AS Quantity FROM dbo.SalesReservations r WITH(UPDLOCK,HOLDLOCK)
    JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId
    WHERE o.WarehouseId=@from AND d.ProductId=demand.ProductId)held
   WHERE ISNULL(eligible.Quantity,0)-demand.Quantity<ISNULL(held.Quantity,0))
  THROW 52511,'Transfer would remove eligible goods protected by current sales holds.',1;
 IF @Mode='S'
 BEGIN
  IF EXISTS(SELECT 1 FROM dbo.TransferLotDraftAllocations a LEFT JOIN #EligibleTransferLots e ON e.ProductId=a.ProductId AND e.LocationId=a.FromLocationId AND e.LotId=a.LotId
   WHERE a.RequestId=@Draft AND e.LotId IS NULL) THROW 52510,'Dispatch lot is no longer eligible.',1;
  SELECT ProductId,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),Quantity))) AS Quantity INTO #TransferLotDemand FROM dbo.TransferLotDraftNativeLines WHERE RequestId=@Draft AND IsTracked=1 GROUP BY ProductId;
  ;WITH ranked AS(
   SELECT e.*,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),e.Quantity)) OVER(PARTITION BY e.ProductId ORDER BY CASE WHEN e.ExpiryRequired=1 THEN e.ExpiryDate END,e.ReceivedAt,e.LotId,e.LocationId ROWS UNBOUNDED PRECEDING))-e.Quantity AS PriorQuantity
   FROM #EligibleTransferLots e)
  SELECT e.*,CONVERT(decimal(28,2),CASE WHEN d.Quantity<=e.PriorQuantity THEN 0 WHEN d.Quantity>=e.PriorQuantity+e.Quantity THEN e.Quantity ELSE d.Quantity-e.PriorQuantity END) AS PickQuantity
   INTO #ExpectedTransferPicks FROM ranked e JOIN #TransferLotDemand d ON d.ProductId=e.ProductId;
  -- Split global FEFO/FIFO picks over native lines in the same stable order as the server planner.
  ;WITH nativeRanges AS(
   SELECT n.*,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),n.Quantity)) OVER(PARTITION BY n.ProductId,n.FromLocationId ORDER BY n.TransferDetailId ROWS UNBOUNDED PRECEDING))-n.Quantity AS PriorQuantity
   FROM dbo.TransferLotDraftNativeLines n WHERE n.RequestId=@Draft AND n.IsTracked=1),lotRanges AS(
   SELECT p.*,CONVERT(decimal(28,2),SUM(p.PickQuantity) OVER(PARTITION BY p.ProductId,p.LocationId ORDER BY CASE WHEN p.ExpiryRequired=1 THEN p.ExpiryDate END,p.ReceivedAt,p.LotId ROWS UNBOUNDED PRECEDING))-p.PickQuantity AS PriorAtLocation
   FROM #ExpectedTransferPicks p WHERE p.PickQuantity>0)
  SELECT n.TransferDetailId,n.ProductId,p.LotId,CONVERT(decimal(28,2),bound.Hi-bound.Lo) AS Quantity INTO #ExpectedTransferAllocations
   FROM nativeRanges n JOIN lotRanges p ON p.ProductId=n.ProductId AND p.LocationId=n.FromLocationId
   CROSS APPLY(SELECT CASE WHEN n.PriorQuantity>p.PriorAtLocation THEN n.PriorQuantity ELSE p.PriorAtLocation END AS Lo,
    CASE WHEN n.PriorQuantity+n.Quantity<p.PriorAtLocation+p.PickQuantity THEN n.PriorQuantity+n.Quantity ELSE p.PriorAtLocation+p.PickQuantity END AS Hi)bound
   WHERE bound.Hi>bound.Lo;
  IF EXISTS(SELECT 1 FROM #ExpectedTransferAllocations e FULL JOIN(SELECT * FROM dbo.TransferLotDraftAllocations WHERE RequestId=@Draft)a
    ON a.TransferDetailId=e.TransferDetailId AND a.ProductId=e.ProductId AND a.LotId=e.LotId
    WHERE e.LotId IS NULL OR a.LotId IS NULL OR a.Quantity<>e.Quantity)
   THROW 52512,'Current global FEFO/FIFO or its per-native-line split changed; reallocate.',1;
 END;
 -- Check each physical lot target after gross outflow; a planned inflow never finances a source.
 SELECT v.LocationId,a.ProductId,a.LotId,CONVERT(decimal(28,2),SUM(v.OutQty)) AS OutQty,CONVERT(decimal(28,2),SUM(v.InQty)) AS InQty INTO #ExpectedTransferLots
 FROM dbo.TransferLotDraftAllocations a CROSS APPLY(VALUES
  (a.FromLocationId,CONVERT(decimal(28,2),a.Quantity),CONVERT(decimal(28,2),0)),
  (a.ToLocationId,CONVERT(decimal(28,2),0),CONVERT(decimal(28,2),CASE WHEN @Mode='M' THEN a.Quantity ELSE 0 END)))v(LocationId,OutQty,InQty)
 WHERE a.RequestId=@Draft AND(v.OutQty<>0 OR v.InQty<>0) GROUP BY v.LocationId,a.ProductId,a.LotId;
 IF EXISTS(SELECT 1 FROM #ExpectedTransferLots d LEFT JOIN dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
   ON b.WarehouseId=@from AND b.LocationId=d.LocationId AND b.ProductId=d.ProductId AND b.LotId=d.LotId
   WHERE ISNULL(b.Quantity,0)<d.OutQty OR CONVERT(decimal(28,2),ISNULL(b.Quantity,0))-d.OutQty+d.InQty NOT BETWEEN 0 AND 9999999999999999.99)
  THROW 52513,'Lot target capacity or original gross outflow is invalid.',1;
END;
GO
CREATE OR ALTER PROCEDURE dbo.PrepareLotTransferPosting @PostingId bigint,@TransferId int,@Mode char(1)
AS
BEGIN
 SET NOCOUNT ON;DECLARE @draft uniqueidentifier,@utc datetime2,@day date;
 EXEC dbo.ValidateLotTransferPosting @PostingId,@TransferId,@Mode,0,@draft OUTPUT,@utc OUTPUT,@day OUTPUT;
END;
GO
CREATE OR ALTER PROCEDURE dbo.ApplyLotTransferPosting @PostingId bigint,@TransferId int,@Mode char(1)
AS
BEGIN
 SET NOCOUNT ON;DECLARE @draft uniqueidentifier,@utc datetime2,@day date;
 EXEC dbo.ValidateLotTransferPosting @PostingId,@TransferId,@Mode,1,@draft OUTPUT,@utc OUTPUT,@day OUTPUT;
 IF @draft IS NULL RETURN;
 DECLARE @from int=(SELECT FromWarehouseId FROM dbo.TransferLotDrafts WHERE RequestId=@draft);
 INSERT dbo.TransferLotPostings(PostingId,TransferId,DraftRequestId,FromWarehouseId,ToWarehouseId,Mode,WarehouseDate,ValidatedAtUtc)
 SELECT @PostingId,TransferId,RequestId,FromWarehouseId,ToWarehouseId,Mode,@day,@utc FROM dbo.TransferLotDrafts WHERE RequestId=@draft;
 INSERT dbo.TransferLotPostingLines(PostingId,TransferId,DraftRequestId,FromWarehouseId,ToWarehouseId,Mode,TransferDetailId,FromLocationId,ToLocationId,ProductId,LotId,
  Quantity,SourceBalanceVersion,LotCode,ManufactureDate,ExpiryDate,IsVerified,SourceReceivedAt,IsOpeningCohort)
 SELECT @PostingId,h.TransferId,@draft,h.FromWarehouseId,h.ToWarehouseId,h.Mode,a.TransferDetailId,a.FromLocationId,a.ToLocationId,a.ProductId,a.LotId,
  a.Quantity,a.ExpectedBalanceVersion,a.LotCode,a.ManufactureDate,a.ExpiryDate,a.IsVerified,a.SourceReceivedAt,a.IsOpeningCohort
 FROM dbo.TransferLotDrafts h JOIN dbo.TransferLotDraftAllocations a ON a.RequestId=h.RequestId WHERE h.RequestId=@draft;
 SELECT v.LocationId,a.ProductId,a.LotId,CONVERT(decimal(28,2),SUM(v.OutQty)) AS OutQty,CONVERT(decimal(28,2),SUM(v.InQty)) AS InQty INTO #TransferLotChanges
 FROM dbo.TransferLotPostingLines a CROSS APPLY(VALUES
  (a.FromLocationId,CONVERT(decimal(28,2),a.Quantity),CONVERT(decimal(28,2),0)),
  (a.ToLocationId,CONVERT(decimal(28,2),0),CONVERT(decimal(28,2),CASE WHEN @Mode='M' THEN a.Quantity ELSE 0 END)))v(LocationId,OutQty,InQty)
 WHERE a.PostingId=@PostingId AND(v.OutQty<>0 OR v.InQty<>0) GROUP BY v.LocationId,a.ProductId,a.LotId;
 UPDATE b SET Quantity=b.Quantity-d.OutQty+d.InQty FROM dbo.StockLotBalances b JOIN #TransferLotChanges d
  ON b.WarehouseId=@from AND b.LocationId=d.LocationId AND b.ProductId=d.ProductId AND b.LotId=d.LotId;
 INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
 SELECT @from,d.LocationId,d.ProductId,d.LotId,d.InQty FROM #TransferLotChanges d WHERE NOT EXISTS(SELECT 1 FROM dbo.StockLotBalances b
  WHERE b.WarehouseId=@from AND b.LocationId=d.LocationId AND b.ProductId=d.ProductId AND b.LotId=d.LotId);
 IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN dbo.TransferLotDraftProducts t ON t.RequestId=@draft AND t.ProductId=s.ProductId
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),b.Quantity))) AS Quantity FROM dbo.StockLotBalances b
    WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q WHERE s.WarehouseId=@from AND s.Quantity<>ISNULL(q.Quantity,0))
  THROW 52514,'Lot and aggregate stock differ after transfer application.',1;
 DECLARE @zone sysname=(SELECT WindowsTimeZoneId FROM dbo.WarehouseLotPolicies WHERE WarehouseId=@from);
 IF CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE @zone)<>@day THROW 52507,'Warehouse day changed during transfer; prepare a fresh intent.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotPostingLines_Complete ON dbo.TransferLotPostingLines AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM(SELECT DISTINCT PostingId FROM inserted)i JOIN dbo.TransferLotPostings h ON h.PostingId=i.PostingId JOIN dbo.TransferLotDrafts d ON d.RequestId=h.DraftRequestId
  WHERE d.AllocationCount<>(SELECT COUNT(*) FROM dbo.TransferLotPostingLines l WHERE l.PostingId=h.PostingId)
   OR NOT EXISTS(SELECT 1 FROM dbo.StockPostings p WHERE p.PostingId=h.PostingId AND p.TransferId=h.TransferId AND p.IsTransferDispatch=CASE WHEN h.Mode='S' THEN 1 ELSE 0 END)
   OR EXISTS(SELECT l.TransferDetailId,l.ProductId,l.LotId,l.FromLocationId,l.ToLocationId,l.Quantity,l.SourceBalanceVersion,
       CONVERT(varbinary(max),l.LotCode),l.ManufactureDate,l.ExpiryDate,l.IsVerified,l.SourceReceivedAt,l.IsOpeningCohort FROM dbo.TransferLotPostingLines l WHERE l.PostingId=h.PostingId
     EXCEPT SELECT a.TransferDetailId,a.ProductId,a.LotId,a.FromLocationId,a.ToLocationId,a.Quantity,a.ExpectedBalanceVersion,
       CONVERT(varbinary(max),a.LotCode),a.ManufactureDate,a.ExpiryDate,a.IsVerified,a.SourceReceivedAt,a.IsOpeningCohort FROM dbo.TransferLotDraftAllocations a WHERE a.RequestId=h.DraftRequestId))
  THROW 52515,'Complete immutable transfer ledger must match every frozen allocation.',1;
END;
GO
-- Preserve the previous modules; install no preparation/hold exception without the atomic parent lot application.
DECLARE @original nvarchar(max),@definition nvarchar(max),@anchor nvarchar(max),@hook nvarchar(max),@start int;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @parent nvarchar(max)=N'        -- LOT-HOOK-015: same transaction, after aggregate balances and before status/COMMIT.'+CHAR(10)
 +N'        EXEC dbo.ApplyLotStockPosting @PostingId,@DocumentType,@DocumentId,@ImportCheckId;'+CHAR(10)+CHAR(10);
IF @definition IS NULL OR CHARINDEX(@parent,@definition)=0 OR CHARINDEX(N'LOT-COUNT-PREPARE-023',@definition)=0
 OR NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='015' AND DefinitionHash=HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText)))
 THROW 52520,'Reviewed atomic parent hook and count preparation required.',1;
SET @anchor=N'        IF @DocumentType<>''TRANSFER_RECEIVE'' AND NOT EXISTS (SELECT 1 FROM #StockDelta)';
SET @hook=N'        IF @DocumentType IN(''TRANSFER'',''TRANSFER_SHIP'')'+CHAR(10)
 +N'        BEGIN DECLARE @lotTransferMode char(1)=CASE WHEN @DocumentType=''TRANSFER'' THEN ''M'' ELSE ''S'' END; EXEC dbo.PrepareLotTransferPosting @PostingId,@DocumentId,@lotTransferMode; END; /* LOT-TRANSFER-PREPARE-025 */'+CHAR(10)+CHAR(10);
IF (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52520,'Native transfer preparation anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-PREPARE')
BEGIN
 IF CHARINDEX(N'LOT-TRANSFER-PREPARE-025',@definition)>0 THROW 52520,'Transfer prepare hook lacks backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('025-PREPARE',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-PREPARE' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52520,'Transfer prepare backup integrity failed.',1;
IF CHARINDEX(N'LOT-TRANSFER-PREPARE-025',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-PREPARE-025',N'')))/LEN(N'LOT-TRANSFER-PREPARE-025')<>1 THROW 52520,'Transfer prepare hook drift.',1;
-- Explicit opt-in for an adapter retaining authorization/snapshot locks around
-- native posting. Standalone callers keep the original transaction prohibition.
DECLARE @signature nvarchar(max)=N'    @MovementWarehouseId int=NULL'+CHAR(10)+N'AS';
DECLARE @adapterSignature nvarchar(max)=N'    @MovementWarehouseId int=NULL,'+CHAR(10)+N'    @LotAdapterTransaction bit=0'+CHAR(10)+N'AS';
DECLARE @transactionAnchor nvarchar(max)=N'    IF @@TRANCOUNT <> 0'+CHAR(10)
 +N'        THROW 51100, ''Call PostStockDocument outside an existing transaction.'', 1;';
DECLARE @transactionHook nvarchar(max)=N'    -- LOT-TRANSFER-AMBIENT-025'+CHAR(10)
 +N'    IF @@TRANCOUNT<>0 OR ISNULL(@LotAdapterTransaction,0)=1'+CHAR(10)
 +N'    BEGIN'+CHAR(10)
 +N'        IF ISNULL(@LotAdapterTransaction,0)<>1 OR @@TRANCOUNT<>1 OR XACT_STATE()<>1'+CHAR(10)
 +N'            OR @DocumentType NOT IN(''TRANSFER'',''TRANSFER_SHIP'')'+CHAR(10)
 +N'            OR ISNULL(APPLOCK_MODE(''public'',N''dbo.PostStockDocument'',''Transaction''),''NoLock'')<>''Exclusive'''+CHAR(10)
 +N'            OR NOT EXISTS(SELECT 1 FROM sys.dm_exec_sessions WHERE session_id=@@SPID AND transaction_isolation_level=4)'+CHAR(10)
 +N'            OR NOT EXISTS(SELECT 1 FROM dbo.TransferLotDrafts WHERE RequestId=@RequestId AND TransferId=@DocumentId AND EmployeeId=@EmployeeId'+CHAR(10)
 +N'                AND Mode=CASE WHEN @DocumentType=''TRANSFER'' THEN ''M'' ELSE ''S'' END)'+CHAR(10)
 +N'            THROW 51100, ''An adapter-owned serializable transaction, posting lock and matching lot draft are required.'', 1;'+CHAR(10)
 +N'    END;';
IF CHARINDEX(N'LOT-TRANSFER-AMBIENT-025',@definition)=0
BEGIN
 IF (LEN(@definition)-LEN(REPLACE(@definition,@signature,N'')))/LEN(@signature)<>1
  OR (LEN(@definition)-LEN(REPLACE(@definition,@transactionAnchor,N'')))/LEN(@transactionAnchor)<>1
  THROW 52520,'Native adapter transaction anchor drift.',1;
 SET @definition=REPLACE(REPLACE(@definition,@signature,@adapterSignature),@transactionAnchor,@transactionHook);
END
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@transactionHook,N'')))/LEN(@transactionHook)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,@adapterSignature,N'')))/LEN(@adapterSignature)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-AMBIENT-025',N'')))/LEN(N'LOT-TRANSFER-AMBIENT-025')<>1
 THROW 52520,'Native adapter transaction hook drift.',1;
SET @start=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52520,'Unexpected native declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @anchor=N'    SELECT d.* INTO #TrackedStockDelta FROM #StockDelta d';
SET @hook=N'    IF @DocumentType IN(''TRANSFER'',''TRANSFER_SHIP'')'+CHAR(10)
 +N'    BEGIN DECLARE @transferMode char(1)=CASE WHEN @DocumentType=''TRANSFER'' THEN ''M'' ELSE ''S'' END; EXEC dbo.ApplyLotTransferPosting @PostingId,@DocumentId,@transferMode; RETURN; END; /* LOT-TRANSFER-DISPATCH-025 */'+CHAR(10)
 +N'    IF @DocumentType=''TRANSFER_RECEIVE'' AND (EXISTS(SELECT 1 FROM dbo.StockTransferDetails n JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=n.ProductId AND cfg.TrackingEnabled=1 WHERE n.TransferId=@DocumentId)'+CHAR(10)
 +N'      OR EXISTS(SELECT 1 FROM dbo.TransferLotPostings p WHERE p.TransferId=@DocumentId AND p.Mode=''S''))'+CHAR(10)
 +N'      THROW 51505,''Lot transfer settlement is not integrated yet, including loss-only receipts.'',1; /* LOT-TRANSFER-RECEIVE-GUARD-025 */'+CHAR(10);
IF @definition IS NULL OR CHARINDEX(N'LOT-COUNT-DISPATCH-023',@definition)=0
 OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52520,'Reviewed dispatcher transfer anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-DISPATCH')
BEGIN
 IF CHARINDEX(N'LOT-TRANSFER-DISPATCH-025',@definition)>0 THROW 52520,'Transfer dispatcher hook lacks backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('025-DISPATCH',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-DISPATCH' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52520,'Transfer dispatcher backup integrity failed.',1;
IF CHARINDEX(N'LOT-TRANSFER-DISPATCH-025',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-DISPATCH-025',N'')))/LEN(N'LOT-TRANSFER-DISPATCH-025')<>1 THROW 52520,'Transfer dispatcher hook drift.',1;
SET @start=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52520,'Unexpected dispatcher declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.TR_StockPostings_SalesReservations'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @anchor=N'            GROUP BY h.WarehouseId,h.ProductId';
SET @hook=N'              AND NOT (h.ChangeType IN(''TRANSFER_OUT'',''TRANSFER_IN'') AND EXISTS(SELECT 1 FROM dbo.ProductLotSettings cfg WHERE cfg.ProductId=h.ProductId AND cfg.TrackingEnabled=1)'+CHAR(10)
 +N'                AND EXISTS(SELECT 1 FROM dbo.StockPostings posted JOIN dbo.TransferLotDrafts d ON d.TransferId=posted.TransferId AND d.Mode=''M'''+CHAR(10)
 +N'                  WHERE posted.PostingId=h.PostingId AND posted.IsTransferDispatch=0 AND d.Revision=(SELECT MAX(latest.Revision) FROM dbo.TransferLotDrafts latest WHERE latest.TransferId=d.TransferId))) /* LOT-TRANSFER-HOLDS-025 */'+CHAR(10);
IF @definition IS NULL OR CHARINDEX(N'LOT-COUNT-HOLDS-023',@definition)=0 OR CHARINDEX(N'LOT-SUPPLIER-HOLD-020',@definition)=0
 OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52520,'Reviewed transfer hold anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-HOLDS')
BEGIN
 IF CHARINDEX(N'LOT-TRANSFER-HOLDS-025',@definition)>0 THROW 52520,'Transfer hold hook lacks backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('025-HOLDS',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-HOLDS' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52520,'Transfer hold backup integrity failed.',1;
IF CHARINDEX(N'LOT-TRANSFER-HOLDS-025',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-HOLDS-025',N'')))/LEN(N'LOT-TRANSFER-HOLDS-025')<>1 THROW 52520,'Transfer hold hook drift.',1;
-- Preserve the known leading comments retained from migration 004.
DECLARE @preamble nvarchar(400)=N'-- StockHistory projects the inserted posting before PostStockDocument updates the physical balance.'+CHAR(10)
 +N'-- Any subsequent validation failure rolls back both the posting and the reservation consumption.'+CHAR(10);
IF LEFT(@definition,LEN(@preamble))=@preamble
 SET @definition=SUBSTRING(@definition,LEN(@preamble)+1,LEN(@definition));
ELSE SET @preamble=N'';
SET @start=CHARINDEX(N'TRIGGER',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52520,'Unexpected hold declaration.',1;
SET @definition=@preamble+N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.LotStockHistory'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @hook=CHAR(10)+N'    UNION ALL /* LOT-TRANSFER-HISTORY-025 */'+CHAR(10)
 +N'    SELECT l.PostingId,CASE WHEN l.Mode=''S'' THEN ''TRANSFER_SHIP'' ELSE ''TRANSFER_OUT'' END,l.TransferDetailId,CAST(NULL AS int),l.FromWarehouseId,l.FromLocationId,l.ProductId,l.LotId,-l.Quantity,p.PostedBy,p.PostedAt'+CHAR(10)
 +N'    FROM dbo.TransferLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId'+CHAR(10)
 +N'    UNION ALL'+CHAR(10)
 +N'    SELECT l.PostingId,''TRANSFER_IN'',l.TransferDetailId,CAST(NULL AS int),l.ToWarehouseId,l.ToLocationId,l.ProductId,l.LotId,l.Quantity,p.PostedBy,p.PostedAt'+CHAR(10)
 +N'    FROM dbo.TransferLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId WHERE l.Mode=''M''';
IF @definition IS NULL THROW 52520,'Lot history missing.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-HISTORY')
BEGIN
 IF CHARINDEX(N'LOT-TRANSFER-HISTORY-025',@definition)>0 THROW 52520,'Transfer history hook lacks backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('025-HISTORY',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='025-HISTORY' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52520,'Transfer history backup integrity failed.',1;
IF CHARINDEX(N'LOT-TRANSFER-HISTORY-025',@definition)=0
BEGIN
 WHILE RIGHT(@definition,1) IN(';',CHAR(10),CHAR(13),' ') SET @definition=LEFT(@definition,LEN(@definition+N'#')-2);
 SET @definition=@definition+@hook+N';';
END
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+N';',N'')))/LEN(@hook+N';')<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-HISTORY-025',N'')))/LEN(N'LOT-TRANSFER-HISTORY-025')<>1 THROW 52520,'Transfer history hook drift.',1;
SET @start=CHARINDEX(N'VIEW',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52520,'Unexpected history declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotPostings_Immutable ON dbo.TransferLotPostings AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52515,'Transfer lot header audit is immutable.',1;END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotPostingLines_Immutable ON dbo.TransferLotPostingLines AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52515,'Transfer lot movement audit is immutable.',1;END;
GO
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotPostings TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.TransferLotPostingLines TO warehouse_stock_operator;
 DENY EXECUTE ON dbo.ValidateLotTransferPosting TO warehouse_stock_operator;
 DENY EXECUTE ON dbo.PrepareLotTransferPosting TO warehouse_stock_operator;
 DENY EXECUTE ON dbo.ApplyLotTransferPosting TO warehouse_stock_operator;
END;
COMMIT;
