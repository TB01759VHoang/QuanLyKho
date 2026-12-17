-- Isolated inactive integration. Native receipt owns aggregate Stock and commit; this helper owns lot settlement only.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%' THROW 52700,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.TransferLotReceiveDraftOrigins','U') IS NULL OR OBJECT_ID('dbo.TransferLotReceivePostingLines','U') IS NULL
 OR OBJECT_ID('dbo.ApplyLotTransferPosting','P') IS NULL OR OBJECT_ID('dbo.LotWarehouseAges','V') IS NULL THROW 52701,'Revised migrations through 026 required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52702,'Cannot lock transfer settlement installation.',1;
IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
 OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
 THROW 52701,'Intact inactive trusted activation guard required.',1;
GO
CREATE OR ALTER PROCEDURE dbo.VerifyLotTransferReceiveAudit @PostingId bigint
AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR @@TRANCOUNT=0 OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
  THROW 52704,'Settlement verification requires its owning transaction and lock.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostings h JOIN dbo.StockPostings p ON p.PostingId=h.PostingId AND p.TransferReceiptId=h.TransferReceiptId
    JOIN dbo.TransferReceipts r ON r.TransferReceiptId=h.TransferReceiptId AND r.TransferId=h.TransferId
    JOIN dbo.TransferLotReceiveDrafts d ON d.RequestId=h.DraftRequestId AND d.RequestId=p.RequestId AND d.EmployeeId=p.PostedBy
     AND d.TransferId=h.TransferId AND d.ShipmentPostingId=h.ShipmentPostingId AND d.FromWarehouseId=h.FromWarehouseId AND d.ToWarehouseId=h.ToWarehouseId
    WHERE h.PostingId=@PostingId AND h.WarehouseDate=d.PlannedWarehouseDate
     AND NOT EXISTS(SELECT r.Note,h.LossConfirmedByEmployeeId EXCEPT SELECT d.Note,d.LossAuthorizedByEmployeeId)
     AND d.NativeInputCount=(SELECT COUNT(*) FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=h.TransferReceiptId)
     AND d.LotInputCount=(SELECT COUNT(*) FROM dbo.TransferLotReceivePostingLines l WHERE l.PostingId=h.PostingId)
     AND((h.LossConfirmedByEmployeeId=p.PostedBy AND EXISTS(SELECT 1 FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=h.TransferReceiptId AND rd.LostQuantity>0))
       OR(h.LossConfirmedByEmployeeId IS NULL AND NOT EXISTS(SELECT 1 FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=h.TransferReceiptId AND rd.LostQuantity>0)))
     AND NOT EXISTS(SELECT rd.TransferDetailId,rd.Quantity,rd.LostQuantity FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=h.TransferReceiptId
      EXCEPT SELECT n.TransferDetailId,n.Quantity,n.LostQuantity FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=d.RequestId AND n.IsSelected=1)
     AND NOT EXISTS(SELECT l.ShipmentItemId,l.Quantity,l.LostQuantity FROM dbo.TransferLotReceivePostingLines l WHERE l.PostingId=h.PostingId
      EXCEPT SELECT o.ShipmentItemId,o.Quantity,o.LostQuantity FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=d.RequestId AND o.Quantity+o.LostQuantity>0)
     AND NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostingLines l JOIN dbo.TransferLotPostingLines s ON s.ShipmentItemId=l.ShipmentItemId
       WHERE l.PostingId=h.PostingId AND(l.TransferId<>h.TransferId OR l.TransferReceiptId<>h.TransferReceiptId OR l.DraftRequestId<>d.RequestId
        OR l.WarehouseId<>h.ToWarehouseId OR l.LocationId<>s.ToLocationId OR s.PostingId<>h.ShipmentPostingId
        OR(l.Quantity>0 AND(l.ArrivalAtUtc IS NULL OR l.ArrivalAtUtc<>p.PostedAt)) OR(l.Quantity=0 AND l.ArrivalAtUtc IS NOT NULL)
        OR(l.LostQuantity>0 AND(l.LossConfirmedByEmployeeId IS NULL OR l.LossConfirmedByEmployeeId<>p.PostedBy))
        OR(l.LostQuantity=0 AND l.LossConfirmedByEmployeeId IS NOT NULL))))
  THROW 52714,'Complete settlement audit must match its immutable intent, native receipt and original dispatch.',1;
END;
GO
CREATE OR ALTER PROCEDURE dbo.ApplyLotTransferReceivePosting @PostingId bigint,@TransferId int
AS
BEGIN
 SET NOCOUNT ON;
 IF XACT_STATE()<>1 OR @@TRANCOUNT=0 OR OBJECT_ID('tempdb..#StockDelta') IS NULL
  OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
  THROW 52704,'Transfer settlement requires the owning posting transaction, complete delta and lock.',1;
 DECLARE @request uniqueidentifier,@receipt int,@employee int,@posted datetime2(3),@ship bigint,@from int,@to int,@revision int,@policy binary(8),@planned date,
  @native int,@products int,@origins int,@nativeInputs int,@lotInputs int,@note nvarchar(250),@lossActor int,@shipDraft uniqueidentifier,@shipAt datetime2(3),@utc datetime2=SYSUTCDATETIME(),@day date,@zone sysname;
 SELECT @request=p.RequestId,@receipt=p.TransferReceiptId,@employee=p.PostedBy,@posted=p.PostedAt FROM dbo.StockPostings p
  JOIN dbo.TransferReceipts r ON r.TransferReceiptId=p.TransferReceiptId AND r.TransferId=@TransferId WHERE p.PostingId=@PostingId;
 SELECT @ship=ShipmentPostingId,@from=FromWarehouseId,@to=ToWarehouseId,@revision=Revision,@policy=PolicyVersion,@planned=PlannedWarehouseDate,
  @native=NativeCount,@products=ProductCount,@origins=OriginCount,@nativeInputs=NativeInputCount,@lotInputs=LotInputCount,@note=Note,@lossActor=LossAuthorizedByEmployeeId
 FROM dbo.TransferLotReceiveDrafts WITH(UPDLOCK,HOLDLOCK) WHERE RequestId=@request AND TransferId=@TransferId AND EmployeeId=@employee;
 SELECT @shipDraft=s.DraftRequestId,@shipAt=p.PostedAt FROM dbo.TransferLotPostings s JOIN dbo.StockPostings p ON p.PostingId=s.PostingId AND p.TransferId=s.TransferId AND p.IsTransferDispatch=1
  WHERE s.PostingId=@ship AND s.TransferId=@TransferId AND s.FromWarehouseId=@from AND s.ToWarehouseId=@to AND s.Mode='S';
 IF @request IS NULL OR @shipDraft IS NULL OR @receipt IS NULL OR @from=@to
  OR @posted<@shipAt OR @posted>DATEADD(millisecond,1,@utc) -- Native PostedAt is datetime2(3), rounded to the nearest millisecond.
  OR NOT EXISTS(SELECT 1 FROM dbo.StockTransfers WHERE TransferId=@TransferId AND FromWarehouseId=@from AND ToWarehouseId=@to AND Status='IN_TRANSIT')
  OR NOT EXISTS(SELECT 1 FROM dbo.Employees WHERE EmployeeId=@employee AND IsActive=1)
  OR EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostings WHERE PostingId=@PostingId OR TransferReceiptId=@receipt OR DraftRequestId=@request)
  OR @revision<>(SELECT MAX(Revision) FROM dbo.TransferLotReceiveDrafts WHERE TransferId=@TransferId)
  OR EXISTS(SELECT Note FROM dbo.TransferReceipts WHERE TransferReceiptId=@receipt EXCEPT SELECT @note)
  THROW 52705,'A current unposted receipt intent, native actor, latest revision and original S dispatch are required.',1;
 SELECT @zone=z.name FROM dbo.WarehouseLotPolicies p WITH(UPDLOCK,HOLDLOCK) JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId
  WHERE p.WarehouseId=@to AND p.Version=@policy AND p.PolicyApproved=1 AND NULLIF(LTRIM(RTRIM(p.PolicyEvidence)),N'') IS NOT NULL;
 IF @zone IS NULL THROW 52707,'Approved destination policy changed.',1;
 SET @day=CONVERT(date,@utc AT TIME ZONE 'UTC' AT TIME ZONE @zone);
 IF @planned<>@day THROW 52707,'Destination warehouse day changed; prepare a fresh receipt.',1;
 IF @native<>(SELECT NativeCount FROM dbo.TransferLotDrafts WHERE RequestId=@shipDraft)
  OR @origins<>(SELECT AllocationCount FROM dbo.TransferLotDrafts WHERE RequestId=@shipDraft)
  OR @native<>(SELECT COUNT(*) FROM dbo.StockTransferDetails WHERE TransferId=@TransferId)
  OR @native<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftNativeLines WHERE RequestId=@request)
  OR @products<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftProducts WHERE RequestId=@request)
  OR @products<>(SELECT COUNT(DISTINCT ProductId) FROM dbo.TransferLotReceiveDraftNativeLines WHERE RequestId=@request AND IsTracked=1)
  OR @origins<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftOrigins WHERE RequestId=@request)
  OR @origins<>(SELECT COUNT(*) FROM dbo.TransferLotPostingLines WHERE PostingId=@ship)
  OR @nativeInputs<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftNativeLines WHERE RequestId=@request AND IsSelected=1)
  OR @lotInputs<>(SELECT COUNT(*) FROM dbo.TransferLotReceiveDraftOrigins WHERE RequestId=@request AND Quantity+LostQuantity>0)
  OR EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n LEFT JOIN dbo.StockTransferDetails live ON live.TransferId=@TransferId AND live.TransferDetailId=n.TransferDetailId
   LEFT JOIN dbo.TransferLotDraftNativeLines src ON src.RequestId=@shipDraft AND src.TransferDetailId=n.TransferDetailId
   LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=n.ProductId
   WHERE n.RequestId=@request AND(live.TransferDetailId IS NULL OR src.TransferDetailId IS NULL OR live.ProductId<>n.ProductId OR live.FromWarehouseId<>@from OR live.ToWarehouseId<>@to
    OR live.FromLocationId<>n.FromLocationId OR live.ToLocationId<>n.ToLocationId OR live.Quantity<>n.ShippedQuantity
    OR src.ProductId<>n.ProductId OR src.FromLocationId<>n.FromLocationId OR src.ToLocationId<>n.ToLocationId OR src.Quantity<>n.ShippedQuantity
    OR src.IsTracked<>n.IsTracked OR ISNULL(CONVERT(int,cfg.TrackingEnabled),0)<>n.IsTracked
    OR(n.IsTracked=0 AND EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=@request AND o.TransferDetailId=n.TransferDetailId))
    OR(n.IsTracked=1 AND(n.ShippedQuantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),o.ShippedQuantity)) FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=@request AND o.TransferDetailId=n.TransferDetailId),0)
      OR n.Quantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),o.Quantity)) FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=@request AND o.TransferDetailId=n.TransferDetailId),0)
      OR n.LostQuantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),o.LostQuantity)) FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=@request AND o.TransferDetailId=n.TransferDetailId),0)))))
  OR EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftProducts f LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=f.ProductId
    WHERE f.RequestId=@request AND(cfg.ProductId IS NULL OR cfg.TrackingEnabled<>1 OR cfg.ExpiryRequired<>f.ExpiryRequired
     OR NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=@to AND r.ProductId=f.ProductId)
     OR NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=@request AND n.ProductId=f.ProductId AND n.IsTracked=1)))
  THROW 52706,'Complete native source, SKU policy, opening or allocation coverage changed.',1;
 IF @nativeInputs<>(SELECT COUNT(*) FROM dbo.TransferReceiptDetails WHERE TransferReceiptId=@receipt)
  OR EXISTS(SELECT rd.TransferDetailId,rd.Quantity,rd.LostQuantity FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=@receipt
    EXCEPT SELECT n.TransferDetailId,n.Quantity,n.LostQuantity FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=@request AND n.IsSelected=1)
  OR(EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines WHERE RequestId=@request AND LostQuantity>0) AND(@lossActor IS NULL OR @lossActor<>@employee))
  OR(NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines WHERE RequestId=@request AND LostQuantity>0) AND @lossActor IS NOT NULL)
  OR(EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines WHERE RequestId=@request AND(LostQuantity>0 OR PriorPending>Quantity)) AND NULLIF(LTRIM(RTRIM(@note)),N'') IS NULL)
  THROW 52709,'Native received/lost quantities, loss attestation or discrepancy note differ from immutable intent.',1;
 -- Validate all earlier native receipts, including untracked-only/loss-only receipts; never infer legacy lot progress.
 IF EXISTS(SELECT 1 FROM dbo.StockPostings p JOIN dbo.TransferReceipts r ON r.TransferReceiptId=p.TransferReceiptId
   LEFT JOIN dbo.TransferLotReceivePostings a ON a.PostingId=p.PostingId LEFT JOIN dbo.TransferLotReceiveDrafts d ON d.RequestId=a.DraftRequestId
   WHERE r.TransferId=@TransferId AND p.PostingId<>@PostingId AND(a.PostingId IS NULL OR a.TransferReceiptId<>r.TransferReceiptId OR a.TransferId<>@TransferId OR a.ShipmentPostingId<>@ship
    OR a.FromWarehouseId<>@from OR a.ToWarehouseId<>@to OR d.RequestId IS NULL OR d.EmployeeId<>p.PostedBy OR p.RequestId<>d.RequestId OR a.WarehouseDate<>d.PlannedWarehouseDate
    OR EXISTS(SELECT r.Note,a.LossConfirmedByEmployeeId EXCEPT SELECT d.Note,d.LossAuthorizedByEmployeeId)
    OR p.PostedAt<@shipAt OR p.PostedAt>DATEADD(millisecond,1,@utc)
    OR(a.LossConfirmedByEmployeeId IS NULL AND EXISTS(SELECT 1 FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId AND rd.LostQuantity>0))
    OR(a.LossConfirmedByEmployeeId IS NOT NULL AND(a.LossConfirmedByEmployeeId<>p.PostedBy OR NOT EXISTS(SELECT 1 FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId AND rd.LostQuantity>0)))
    OR d.NativeInputCount<>(SELECT COUNT(*) FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId)
    OR d.LotInputCount<>(SELECT COUNT(*) FROM dbo.TransferLotReceivePostingLines l WHERE l.PostingId=p.PostingId)
    OR EXISTS(SELECT rd.TransferDetailId,rd.Quantity,rd.LostQuantity FROM dbo.TransferReceiptDetails rd WHERE rd.TransferReceiptId=r.TransferReceiptId
      EXCEPT SELECT n.TransferDetailId,n.Quantity,n.LostQuantity FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=d.RequestId AND n.IsSelected=1)
    OR EXISTS(SELECT l.ShipmentItemId,l.Quantity,l.LostQuantity FROM dbo.TransferLotReceivePostingLines l WHERE l.PostingId=p.PostingId
      EXCEPT SELECT o.ShipmentItemId,o.Quantity,o.LostQuantity FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=d.RequestId AND o.Quantity+o.LostQuantity>0)
    OR EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostingLines l JOIN dbo.TransferLotPostingLines origin ON origin.ShipmentItemId=l.ShipmentItemId
      WHERE l.PostingId=p.PostingId AND(l.WarehouseId<>@to OR l.LocationId<>origin.ToLocationId OR origin.PostingId<>@ship
       OR(l.Quantity>0 AND(l.ArrivalAtUtc IS NULL OR l.ArrivalAtUtc<>p.PostedAt)) OR(l.Quantity=0 AND l.ArrivalAtUtc IS NOT NULL)
       OR(l.LostQuantity>0 AND(l.LossConfirmedByEmployeeId IS NULL OR l.LossConfirmedByEmployeeId<>p.PostedBy OR a.LossConfirmedByEmployeeId IS NULL))
       OR(l.LostQuantity=0 AND l.LossConfirmedByEmployeeId IS NOT NULL)))))
  THROW 52708,'Earlier native settlement lacks complete original lot audit; reconcile legacy data first.',1;
 IF EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),rd.Quantity))) AS Received,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),rd.LostQuantity))) AS Lost
    FROM dbo.TransferReceiptDetails rd JOIN dbo.StockPostings p ON p.TransferReceiptId=rd.TransferReceiptId
    WHERE rd.TransferId=@TransferId AND rd.TransferDetailId=n.TransferDetailId AND p.PostingId<>@PostingId)prior
   WHERE n.RequestId=@request AND(n.PriorReceived<>ISNULL(prior.Received,0) OR n.PriorLost<>ISNULL(prior.Lost,0)
    OR n.PriorPending<>CONVERT(decimal(28,2),n.ShippedQuantity)-ISNULL(prior.Received,0)-ISNULL(prior.Lost,0)))
  OR EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftOrigins o JOIN dbo.TransferLotPostingLines src ON src.ShipmentItemId=o.ShipmentItemId
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),l.Quantity))) AS Received,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),l.LostQuantity))) AS Lost
    FROM dbo.TransferLotReceivePostingLines l JOIN dbo.TransferLotReceivePostings h ON h.PostingId=l.PostingId
     JOIN dbo.StockPostings p ON p.PostingId=h.PostingId AND p.TransferReceiptId=h.TransferReceiptId
    WHERE h.ShipmentPostingId=@ship AND l.ShipmentItemId=o.ShipmentItemId AND l.PostingId<>@PostingId)prior
   WHERE o.RequestId=@request AND(src.PostingId<>@ship OR src.TransferId<>@TransferId OR src.TransferDetailId<>o.TransferDetailId OR src.ProductId<>o.ProductId OR src.LotId<>o.LotId
    OR o.ShippedQuantity<>src.Quantity OR o.PriorReceived<>ISNULL(prior.Received,0) OR o.PriorLost<>ISNULL(prior.Lost,0)
    OR CONVERT(decimal(28,2),o.Quantity)+o.LostQuantity>CONVERT(decimal(28,2),src.Quantity)-ISNULL(prior.Received,0)-ISNULL(prior.Lost,0)))
  OR EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=@request AND n.IsTracked=1
   AND(n.PriorReceived<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),o.PriorReceived)) FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=@request AND o.TransferDetailId=n.TransferDetailId),0)
    OR n.PriorLost<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),o.PriorLost)) FROM dbo.TransferLotReceiveDraftOrigins o WHERE o.RequestId=@request AND o.TransferDetailId=n.TransferDetailId),0)))
  THROW 52708,'Per-item or native pending changed; a receipt cannot borrow another lot remaining quantity.',1;
 IF EXISTS(SELECT s.TransferDetailId,s.ProductId,s.LotId,s.FromLocationId,s.ToLocationId,s.Quantity,s.SourceBalanceVersion,CONVERT(varbinary(max),s.LotCode),s.ManufactureDate,s.ExpiryDate,s.IsVerified,s.SourceReceivedAt,s.IsOpeningCohort
   FROM dbo.TransferLotPostingLines s WHERE s.PostingId=@ship
   EXCEPT SELECT d.TransferDetailId,d.ProductId,d.LotId,d.FromLocationId,d.ToLocationId,d.Quantity,d.ExpectedBalanceVersion,CONVERT(varbinary(max),d.LotCode),d.ManufactureDate,d.ExpiryDate,d.IsVerified,d.SourceReceivedAt,d.IsOpeningCohort
   FROM dbo.TransferLotDraftAllocations d WHERE d.RequestId=@shipDraft)
  OR EXISTS(SELECT 1 FROM dbo.TransferLotPostingLines s LEFT JOIN dbo.InventoryLots l ON l.LotId=s.LotId AND l.ProductId=s.ProductId
    WHERE s.PostingId=@ship AND(l.LotId IS NULL OR EXISTS(SELECT CONVERT(varbinary(max),s.LotCode),s.ManufactureDate,s.ExpiryDate,s.IsVerified
      EXCEPT SELECT CONVERT(varbinary(max),l.LotCode),l.ManufactureDate,l.ExpiryDate,l.IsVerified)))
  THROW 52710,'Original lot identity or immutable dispatch payload changed; do not relabel goods in transit.',1;
 SELECT n.ToLocationId AS LocationId,n.ProductId,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),n.Quantity))) AS InQty INTO #ExpectedReceiveNative
 FROM dbo.TransferLotReceiveDraftNativeLines n WHERE n.RequestId=@request AND n.Quantity>0 GROUP BY n.ToLocationId,n.ProductId;
 IF EXISTS(SELECT 1 FROM #StockDelta GROUP BY WarehouseId,LocationId,ProductId HAVING COUNT(*)>1)
  OR EXISTS(SELECT 1 FROM #StockDelta d FULL JOIN #ExpectedReceiveNative e ON e.LocationId=d.LocationId AND e.ProductId=d.ProductId AND d.WarehouseId=@to
    WHERE d.ProductId IS NULL OR e.ProductId IS NULL OR d.OutQty<>0 OR d.InQty<>e.InQty)
  THROW 52709,'Complete native receipt delta differs from immutable selected inputs.',1;
 IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN dbo.TransferLotReceiveDraftProducts cfg ON cfg.RequestId=@request AND cfg.ProductId=s.ProductId
   LEFT JOIN #StockDelta d ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),b.Quantity))) AS Quantity FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
    WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)lot
   WHERE s.WarehouseId=@to AND s.Quantity<>ISNULL(lot.Quantity,0)+ISNULL(d.InQty,0))
  OR EXISTS(SELECT 1 FROM dbo.StockLotBalances b JOIN dbo.TransferLotReceiveDraftProducts cfg ON cfg.RequestId=@request AND cfg.ProductId=b.ProductId WHERE b.WarehouseId=@to
    AND NOT EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId=b.WarehouseId AND s.LocationId=b.LocationId AND s.ProductId=b.ProductId))
  THROW 52712,'Whole destination warehouse lot and aggregate stock do not reconcile before settlement.',1;
 IF EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDraftOrigins o JOIN dbo.TransferLotPostingLines src ON src.ShipmentItemId=o.ShipmentItemId
   LEFT JOIN dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK) ON b.WarehouseId=@to AND b.LocationId=src.ToLocationId AND b.ProductId=o.ProductId AND b.LotId=o.LotId
   WHERE o.RequestId=@request AND o.Quantity>0 AND((b.LotId IS NULL AND o.DestinationBalanceVersion IS NOT NULL)
    OR(b.LotId IS NOT NULL AND(o.DestinationBalanceVersion IS NULL OR b.Version<>o.DestinationBalanceVersion))))
  THROW 52710,'Destination lot row or version changed since receipt confirmation.',1;
 -- Do not turn old unaged positive stock into fresh stock merely by receiving the same LotId again.
 IF EXISTS(SELECT 1 FROM dbo.StockLotBalances b JOIN dbo.TransferLotReceiveDraftOrigins o ON o.RequestId=@request AND o.ProductId=b.ProductId AND o.LotId=b.LotId AND o.Quantity>0
   LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
   WHERE b.WarehouseId=@to AND b.Quantity>0 AND(age.ReceivedAt IS NULL OR age.ReceivedAt>@utc))
  THROW 52711,'Existing positive destination lot has unknown/future arrival provenance; reconcile it before adding receipts.',1;
 SELECT src.ToLocationId AS LocationId,o.ProductId,o.LotId,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),o.Quantity))) AS Quantity INTO #ReceiveLotIn
 FROM dbo.TransferLotReceiveDraftOrigins o JOIN dbo.TransferLotPostingLines src ON src.ShipmentItemId=o.ShipmentItemId
 WHERE o.RequestId=@request AND o.Quantity>0 GROUP BY src.ToLocationId,o.ProductId,o.LotId;
 IF EXISTS(SELECT 1 FROM #ReceiveLotIn d LEFT JOIN dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
   ON b.WarehouseId=@to AND b.LocationId=d.LocationId AND b.ProductId=d.ProductId AND b.LotId=d.LotId
   WHERE CONVERT(decimal(28,2),ISNULL(b.Quantity,0))+d.Quantity>9999999999999999.99)
  THROW 52713,'Destination lot balance would exceed native base precision capacity.',1;
 INSERT dbo.TransferLotReceivePostings(PostingId,TransferReceiptId,TransferId,ShipmentPostingId,DraftRequestId,FromWarehouseId,ToWarehouseId,WarehouseDate,ValidatedAtUtc,LossConfirmedByEmployeeId)
 VALUES(@PostingId,@receipt,@TransferId,@ship,@request,@from,@to,@day,@utc,@lossActor);
 INSERT dbo.TransferLotReceivePostingLines(PostingId,TransferReceiptId,TransferId,DraftRequestId,ShipmentItemId,TransferDetailId,WarehouseId,LocationId,ProductId,LotId,Quantity,LostQuantity,ArrivalAtUtc,LossConfirmedByEmployeeId)
 SELECT @PostingId,@receipt,@TransferId,@request,o.ShipmentItemId,o.TransferDetailId,@to,src.ToLocationId,o.ProductId,o.LotId,o.Quantity,o.LostQuantity,
  CASE WHEN o.Quantity>0 THEN @posted END,CASE WHEN o.LostQuantity>0 THEN @employee END
 FROM dbo.TransferLotReceiveDraftOrigins o JOIN dbo.TransferLotPostingLines src ON src.ShipmentItemId=o.ShipmentItemId WHERE o.RequestId=@request AND o.Quantity+o.LostQuantity>0;
 EXEC dbo.VerifyLotTransferReceiveAudit @PostingId;
 UPDATE b SET Quantity=b.Quantity+d.Quantity FROM dbo.StockLotBalances b JOIN #ReceiveLotIn d
  ON b.WarehouseId=@to AND b.LocationId=d.LocationId AND b.ProductId=d.ProductId AND b.LotId=d.LotId;
 INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
 SELECT @to,d.LocationId,d.ProductId,d.LotId,d.Quantity FROM #ReceiveLotIn d WHERE NOT EXISTS(SELECT 1 FROM dbo.StockLotBalances b
  WHERE b.WarehouseId=@to AND b.LocationId=d.LocationId AND b.ProductId=d.ProductId AND b.LotId=d.LotId);
 IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN dbo.TransferLotReceiveDraftProducts cfg ON cfg.RequestId=@request AND cfg.ProductId=s.ProductId
   OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),b.Quantity))) AS Quantity FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)lot
   WHERE s.WarehouseId=@to AND s.Quantity<>ISNULL(lot.Quantity,0)) THROW 52712,'Destination lot and aggregate stock differ after settlement.',1;
 IF CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE @zone)<>@day THROW 52707,'Warehouse day changed during receipt; read current state before retrying.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferLotReceivePostingLines_Complete ON dbo.TransferLotReceivePostingLines AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;DECLARE @posting bigint;
 DECLARE receipts CURSOR LOCAL FAST_FORWARD FOR SELECT DISTINCT PostingId FROM inserted;
 OPEN receipts;FETCH NEXT FROM receipts INTO @posting;
 WHILE @@FETCH_STATUS=0 BEGIN EXEC dbo.VerifyLotTransferReceiveAudit @posting;FETCH NEXT FROM receipts INTO @posting;END;
 CLOSE receipts;DEALLOCATE receipts;
END;
GO
CREATE OR ALTER VIEW dbo.LotTransferTransit AS
 SELECT s.ShipmentItemId,s.PostingId AS ShipmentPostingId,s.TransferId,s.TransferDetailId,s.FromWarehouseId,s.FromLocationId,s.ToWarehouseId,s.ToLocationId,s.ProductId,s.LotId,
  s.Quantity AS Shipped,CONVERT(decimal(18,2),ISNULL(q.Received,0)) AS Received,CONVERT(decimal(18,2),ISNULL(q.Lost,0)) AS Lost,
  CONVERT(decimal(18,2),CONVERT(decimal(28,2),s.Quantity)-ISNULL(q.Received,0)-ISNULL(q.Lost,0)) AS Pending,p.PostedAt AS ShippedAtUtc
 FROM dbo.TransferLotPostingLines s JOIN dbo.TransferLotPostings h ON h.PostingId=s.PostingId AND h.Mode='S'
  JOIN dbo.StockPostings p ON p.PostingId=h.PostingId AND p.TransferId=h.TransferId AND p.IsTransferDispatch=1
 OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),l.Quantity))) AS Received,CONVERT(decimal(28,2),SUM(CONVERT(decimal(28,2),l.LostQuantity))) AS Lost
  FROM dbo.TransferLotReceivePostingLines l JOIN dbo.TransferLotReceivePostings r ON r.PostingId=l.PostingId AND r.ShipmentPostingId=h.PostingId
   JOIN dbo.StockPostings posted ON posted.PostingId=r.PostingId AND posted.TransferReceiptId=r.TransferReceiptId WHERE l.ShipmentItemId=s.ShipmentItemId)q;
GO
-- Replace only the reviewed fail-closed 025 receive branch; preserve every other posting path.
DECLARE @original nvarchar(max),@definition nvarchar(max),@anchor nvarchar(max),@hook nvarchar(max),@start int;
DECLARE @parent nvarchar(max)=REPLACE(OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument')),CHAR(13)+CHAR(10),CHAR(10));
DECLARE @atomic nvarchar(max)=N'        -- LOT-HOOK-015: same transaction, after aggregate balances and before status/COMMIT.'+CHAR(10)
 +N'        EXEC dbo.ApplyLotStockPosting @PostingId,@DocumentType,@DocumentId,@ImportCheckId;'+CHAR(10)+CHAR(10);
IF @parent IS NULL OR CHARINDEX(@atomic,@parent)=0 OR CHARINDEX(N'LOT-TRANSFER-PREPARE-025',@parent)=0
 OR NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='015' AND DefinitionHash=HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText)))
 THROW 52720,'Reviewed atomic native lot hook and original backup required.',1;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @anchor=N'    IF @DocumentType=''TRANSFER_RECEIVE'' AND (EXISTS(SELECT 1 FROM dbo.StockTransferDetails n JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=n.ProductId AND cfg.TrackingEnabled=1 WHERE n.TransferId=@DocumentId)'+CHAR(10)
 +N'      OR EXISTS(SELECT 1 FROM dbo.TransferLotPostings p WHERE p.TransferId=@DocumentId AND p.Mode=''S''))'+CHAR(10)
 +N'      THROW 51505,''Lot transfer settlement is not integrated yet, including loss-only receipts.'',1; /* LOT-TRANSFER-RECEIVE-GUARD-025 */'+CHAR(10);
SET @hook=N'    IF @DocumentType=''TRANSFER_RECEIVE'' AND (EXISTS(SELECT 1 FROM dbo.StockTransferDetails n JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=n.ProductId AND cfg.TrackingEnabled=1 WHERE n.TransferId=@DocumentId)'+CHAR(10)
 +N'      OR EXISTS(SELECT 1 FROM dbo.TransferLotPostings p WHERE p.TransferId=@DocumentId AND p.Mode=''S''))'+CHAR(10)
 +N'    BEGIN EXEC dbo.ApplyLotTransferReceivePosting @PostingId,@DocumentId; RETURN; END; /* LOT-TRANSFER-RECEIVE-027 */'+CHAR(10);
IF @definition IS NULL OR CHARINDEX(N'LOT-TRANSFER-DISPATCH-025',@definition)=0 THROW 52720,'Reviewed 025 dispatcher required.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-DISPATCH')
BEGIN
 IF CHARINDEX(N'LOT-TRANSFER-RECEIVE-027',@definition)>0 OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52720,'Receive guard missing/drifted before backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('027-DISPATCH',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-DISPATCH' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52720,'Receive dispatcher backup integrity failed.',1;
IF CHARINDEX(N'LOT-TRANSFER-RECEIVE-027',@definition)=0
BEGIN
 IF (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52720,'Receive replacement anchor drift.',1;
 SET @definition=REPLACE(@definition,@anchor,@hook);
END
ELSE IF CHARINDEX(@anchor,@definition)>0 OR (LEN(@definition)-LEN(REPLACE(@definition,@hook,N'')))/LEN(@hook)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-RECEIVE-027',N'')))/LEN(N'LOT-TRANSFER-RECEIVE-027')<>1 THROW 52720,'Receive dispatcher hook drift.',1;
SET @start=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52720,'Unexpected dispatcher declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.LotStockHistory'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @hook=CHAR(10)+N'    UNION ALL /* LOT-TRANSFER-RECEIVE-HISTORY-027 */'+CHAR(10)
 +N'    SELECT l.PostingId,''TRANSFER_RECEIVE'',l.TransferDetailId,CAST(NULL AS int),l.WarehouseId,l.LocationId,l.ProductId,l.LotId,l.Quantity,p.PostedBy,p.PostedAt'+CHAR(10)
 +N'    FROM dbo.TransferLotReceivePostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId WHERE l.Quantity>0';
IF @definition IS NULL THROW 52720,'Lot history missing.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-HISTORY')
BEGIN
 IF CHARINDEX(N'LOT-TRANSFER-RECEIVE-HISTORY-027',@definition)>0 THROW 52720,'Receive history lacks backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('027-HISTORY',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-HISTORY' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52720,'Receive history backup integrity failed.',1;
IF CHARINDEX(N'LOT-TRANSFER-RECEIVE-HISTORY-027',@definition)=0
BEGIN WHILE RIGHT(@definition,1) IN(';',CHAR(10),CHAR(13),' ') SET @definition=LEFT(@definition,LEN(@definition+N'#')-2);SET @definition=@definition+@hook+N';';END
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+N';',N'')))/LEN(@hook+N';')<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-RECEIVE-HISTORY-027',N'')))/LEN(N'LOT-TRANSFER-RECEIVE-HISTORY-027')<>1 THROW 52720,'Receive history hook drift.',1;
SET @start=CHARINDEX(N'VIEW',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52720,'Unexpected history declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.LotWarehouseAges'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @anchor=N'    ) ages GROUP BY WarehouseId,ProductId,LotId;';
SET @hook=N'        UNION ALL /* LOT-TRANSFER-ARRIVAL-AGE-027 */'+CHAR(10)
 +N'        SELECT l.WarehouseId,l.ProductId,l.LotId,l.ArrivalAtUtc,0'+CHAR(10)
 +N'        FROM dbo.TransferLotReceivePostingLines l JOIN dbo.TransferLotReceivePostings h ON h.PostingId=l.PostingId'+CHAR(10)
 +N'        JOIN dbo.StockPostings p ON p.PostingId=h.PostingId AND p.TransferReceiptId=h.TransferReceiptId'+CHAR(10)
 +N'        WHERE l.Quantity>0 AND l.ArrivalAtUtc=p.PostedAt'+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52720,'Reviewed warehouse age anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-AGES')
BEGIN
 IF CHARINDEX(N'LOT-TRANSFER-ARRIVAL-AGE-027',@definition)>0 THROW 52720,'Arrival age hook lacks backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('027-AGES',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-AGES' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52720,'Arrival age backup integrity failed.',1;
IF CHARINDEX(N'LOT-TRANSFER-ARRIVAL-AGE-027',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-TRANSFER-ARRIVAL-AGE-027',N'')))/LEN(N'LOT-TRANSFER-ARRIVAL-AGE-027')<>1 THROW 52720,'Arrival age hook drift.',1;
SET @start=CHARINDEX(N'VIEW',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52720,'Unexpected age declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
GO
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
 DENY EXECUTE ON dbo.ApplyLotTransferReceivePosting TO warehouse_stock_operator;
 DENY EXECUTE ON dbo.VerifyLotTransferReceiveAudit TO warehouse_stock_operator;
END;
GO
-- Extend the explicit 025 adapter opt-in only to the exact saved receive intent.
DECLARE @original nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument'));
DECLARE @definition nvarchar(max)=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @oldTypes nvarchar(max)=N'            OR @DocumentType NOT IN(''TRANSFER'',''TRANSFER_SHIP'')';
DECLARE @newTypes nvarchar(max)=N'            OR @DocumentType NOT IN(''TRANSFER'',''TRANSFER_SHIP'',''TRANSFER_RECEIVE'') /* LOT-RECEIVE-AMBIENT-027 */';
DECLARE @oldDraft nvarchar(max)=N'            OR NOT EXISTS(SELECT 1 FROM dbo.TransferLotDrafts WHERE RequestId=@RequestId AND TransferId=@DocumentId AND EmployeeId=@EmployeeId'+CHAR(10)
 +N'                AND Mode=CASE WHEN @DocumentType=''TRANSFER'' THEN ''M'' ELSE ''S'' END)';
DECLARE @newDraft nvarchar(max)=N'            OR NOT( (@DocumentType IN(''TRANSFER'',''TRANSFER_SHIP'') AND EXISTS(SELECT 1 FROM dbo.TransferLotDrafts WHERE RequestId=@RequestId AND TransferId=@DocumentId AND EmployeeId=@EmployeeId'+CHAR(10)
 +N'                AND Mode=CASE WHEN @DocumentType=''TRANSFER'' THEN ''M'' ELSE ''S'' END))'+CHAR(10)
 +N'                OR (@DocumentType=''TRANSFER_RECEIVE'' AND EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDrafts WHERE RequestId=@RequestId AND TransferId=@DocumentId AND EmployeeId=@EmployeeId)))';
IF @definition IS NULL OR CHARINDEX(N'LOT-TRANSFER-AMBIENT-025',@definition)=0 THROW 52720,'Reviewed source adapter transaction guard required.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-NATIVE')
BEGIN
 IF CHARINDEX(N'LOT-RECEIVE-AMBIENT-027',@definition)>0 THROW 52720,'Receive native backup missing.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('027-NATIVE',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='027-NATIVE' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52720,'Receive native backup integrity failed.',1;
IF CHARINDEX(N'LOT-RECEIVE-AMBIENT-027',@definition)=0
BEGIN
 IF (LEN(@definition)-LEN(REPLACE(@definition,@oldTypes,N'')))/LEN(@oldTypes)<>1
  OR (LEN(@definition)-LEN(REPLACE(@definition,@oldDraft,N'')))/LEN(@oldDraft)<>1 THROW 52720,'Source adapter transaction anchors drifted.',1;
 SET @definition=REPLACE(REPLACE(@definition,@oldTypes,@newTypes),@oldDraft,@newDraft);
END
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@newTypes,N'')))/LEN(@newTypes)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,@newDraft,N'')))/LEN(@newDraft)<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-RECEIVE-AMBIENT-027',N'')))/LEN(N'LOT-RECEIVE-AMBIENT-027')<>1 THROW 52720,'Receive adapter transaction guard drifted.',1;
DECLARE @start int=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52720,'Unexpected native declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
GO
COMMIT;
