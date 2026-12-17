-- Inactive isolated integration. Requires the revised 022 SKU policy snapshot.
-- Never enables tracking. Apply with sqlcmd -b and retain all installation receipts.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
 THROW 52300,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.LotCountApprovedProducts','U') IS NULL OR OBJECT_ID('dbo.ApplyLotSupplierReturn','P') IS NULL
 OR OBJECT_ID('dbo.LotPostingModuleBackups','U') IS NULL THROW 52301,'Complete 020 through revised 022 required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52302,'Cannot lock count posting installation.',1;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
 OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 52301,'Intact inactive activation guard required.',1;
IF OBJECT_ID('dbo.CountLotPostings','U') IS NULL
BEGIN
 CREATE TABLE dbo.CountLotPostings(
  PostingId bigint NOT NULL PRIMARY KEY REFERENCES dbo.StockPostings(PostingId),AdjustmentId int NOT NULL UNIQUE,StockCheckId int NOT NULL,
  WarehouseId int NOT NULL,ApprovalRequestId uniqueidentifier NOT NULL,WarehouseDate date NOT NULL,ValidatedAtUtc datetime2 NOT NULL,
  CONSTRAINT UQ_CountLotPostings_Context UNIQUE(PostingId,StockCheckId,ApprovalRequestId),
  CONSTRAINT FK_CountLotPostings_Adjustment FOREIGN KEY(AdjustmentId,StockCheckId) REFERENCES dbo.StockAdjustments(AdjustmentId,StockCheckId),
  CONSTRAINT FK_CountLotPostings_Approval FOREIGN KEY(ApprovalRequestId,StockCheckId,WarehouseId)
   REFERENCES dbo.LotCountApprovals(RequestId,StockCheckId,WarehouseId)
 );
 CREATE TABLE dbo.CountLotPostingLines(
  PostingId bigint NOT NULL,StockCheckId int NOT NULL,ApprovalRequestId uniqueidentifier NOT NULL,StockCheckDetailId int NOT NULL,ItemId int NOT NULL,
  WarehouseId int NOT NULL,LocationId int NOT NULL,ProductId int NOT NULL,LotId int NOT NULL,
  BeforeQuantity decimal(18,2) NOT NULL CHECK(BeforeQuantity>=0),AfterQuantity decimal(18,2) NOT NULL CHECK(AfterQuantity>=0),
  QuantityChange decimal(18,2) NOT NULL CHECK(QuantityChange<>0),
  CONSTRAINT PK_CountLotPostingLines PRIMARY KEY(PostingId,ItemId),
  CONSTRAINT CK_CountLotPostingLines_Delta CHECK(QuantityChange=AfterQuantity-BeforeQuantity),
  CONSTRAINT FK_CountLotPostingLines_Header FOREIGN KEY(PostingId,StockCheckId,ApprovalRequestId)
   REFERENCES dbo.CountLotPostings(PostingId,StockCheckId,ApprovalRequestId),
  CONSTRAINT FK_CountLotPostingLines_Source FOREIGN KEY(ApprovalRequestId,ItemId) REFERENCES dbo.LotCountApprovedLots(RequestId,ItemId),
  CONSTRAINT FK_CountLotPostingLines_Item FOREIGN KEY(ItemId,StockCheckId,StockCheckDetailId)
   REFERENCES dbo.LotCountItems(ItemId,StockCheckId,StockCheckDetailId),
  CONSTRAINT FK_CountLotPostingLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
  CONSTRAINT FK_CountLotPostingLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
 );
END;
IF OBJECT_ID('dbo.CountLotPostingLines','U') IS NULL THROW 52303,'Incomplete count ledger; inspect before retrying.',1;
GO
CREATE OR ALTER PROCEDURE dbo.ValidateLotCountPosting
 @PostingId bigint,@AdjustmentId int,@AfterAggregate bit,@Approval uniqueidentifier OUTPUT,@Utc datetime2 OUTPUT,@Day date OUTPUT
AS
BEGIN
 SET NOCOUNT ON;SET @Approval=NULL;
 IF XACT_STATE()<>1 OR @@TRANCOUNT=0 OR @AfterAggregate IS NULL
  OR OBJECT_ID('tempdb..#StockDelta') IS NULL
  OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
  THROW 52304,'Count lots require their owning posting transaction, delta and lock.',1;
 DECLARE @count int,@warehouse int,@reviewer int,@reviewed datetime2,@policy binary(8),@round int,@nativeCount int,@itemCount int,@lotDeltas int,@nativeDeltas int;
 SELECT @Approval=a.RequestId,@count=a.StockCheckId,@warehouse=a.WarehouseId,@reviewer=a.ReviewerEmployeeId,@reviewed=a.ReviewedAt,
  @policy=a.PolicyVersion,@round=a.RoundRevision,@nativeCount=a.NativeCellCount,@itemCount=a.LotItemCount,@lotDeltas=a.LotDeltaCount,@nativeDeltas=a.NativeDeltaCount
 FROM dbo.LotCountApprovals a WHERE a.AdjustmentId=@AdjustmentId AND a.NeedsPosting=1;
 IF @Approval IS NULL
 BEGIN
  IF EXISTS(SELECT 1 FROM #StockDelta d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1)
   OR EXISTS(SELECT 1 FROM dbo.StockAdjustments adj JOIN dbo.StockCheckDetails d ON d.StockCheckId=adj.StockCheckId
    JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1 WHERE adj.AdjustmentId=@AdjustmentId)
   THROW 52305,'Tracked adjustment needs its complete independent lot approval.',1;
  RETURN;
 END;
 IF NOT EXISTS(SELECT 1 FROM dbo.StockPostings p WHERE p.PostingId=@PostingId AND p.AdjustmentId=@AdjustmentId)
  OR EXISTS(SELECT 1 FROM dbo.CountLotPostings WHERE PostingId=@PostingId OR AdjustmentId=@AdjustmentId)
  THROW 52305,'Invalid or already materialized count posting context.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.StockAdjustments a JOIN dbo.StockChecks c ON c.StockCheckId=a.StockCheckId AND c.WarehouseId=a.WarehouseId
   JOIN dbo.LotCountApprovals frozen ON frozen.AdjustmentId=a.AdjustmentId
   JOIN dbo.LotCountSnapshots snap ON snap.StockCheckId=c.StockCheckId
   JOIN dbo.WarehouseOperations ops ON ops.WarehouseId=c.WarehouseId
   WHERE a.AdjustmentId=@AdjustmentId AND a.Status='APPROVED' AND c.Status='APPROVED' AND c.EnforceRecount=1
    AND c.ApprovedByEmployeeId=@reviewer AND c.ReviewedAt=@reviewed AND c.CreatedBy=snap.CreatedByEmployeeId AND c.CheckDate=snap.CheckDate
    AND a.CreatedBy=@reviewer AND a.CreatedAt=@reviewed AND a.Reason=frozen.Reason AND c.CreatedBy<>@reviewer
    AND ops.RecountEnabled=1 AND ops.UpdatedAt=snap.RecountPolicyUpdatedAt AND snap.SourceVersion=frozen.SourceVersion)
  OR @round<>(SELECT MAX(Revision) FROM dbo.LotCountCommands WHERE StockCheckId=@count)
  OR @nativeCount<>(SELECT COUNT(*) FROM dbo.StockCheckDetails WHERE StockCheckId=@count)
  OR @nativeCount<>(SELECT COUNT(*) FROM dbo.LotCountApprovedCells WHERE RequestId=@Approval)
  OR @itemCount<>(SELECT COUNT(*) FROM dbo.LotCountItems WHERE StockCheckId=@count)
  OR @itemCount<>(SELECT COUNT(*) FROM dbo.LotCountApprovedLots WHERE RequestId=@Approval)
  OR @nativeDeltas<>(SELECT COUNT(*) FROM dbo.LotCountApprovedCells WHERE RequestId=@Approval AND SecondQuantity<>SystemQuantity)
  OR @lotDeltas<>(SELECT COUNT(*) FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId
    WHERE l.RequestId=@Approval AND l.SecondQuantity<>item.Quantity)
  OR EXISTS(SELECT 1 FROM dbo.LotCountCommands WHERE StockCheckId=@count AND Action IN('F','S') AND EmployeeId=@reviewer)
  THROW 52306,'Count approval, native document or complete frozen coverage has changed.',1;
 IF EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c LEFT JOIN dbo.StockCheckDetails d ON d.StockCheckDetailId=c.StockCheckDetailId
   LEFT JOIN dbo.StockCheckRecounts r ON r.StockCheckDetailId=c.StockCheckDetailId
   WHERE c.RequestId=@Approval AND(d.StockCheckDetailId IS NULL OR d.StockCheckId<>@count OR d.WarehouseId<>c.WarehouseId
    OR d.LocationId<>c.LocationId OR d.ProductId<>c.ProductId OR d.SystemQuantity<>c.SystemQuantity
    OR d.ActualQuantity IS NULL OR d.ActualQuantity<>c.SecondQuantity OR d.SnapshotStockVersion IS NULL OR d.SnapshotStockVersion<>c.StockVersion
    OR d.CountedByEmployeeId IS NULL OR d.CountedByEmployeeId<>c.FirstEmployeeId OR d.CountedAt IS NULL OR d.CountedAt<>c.FirstRecordedAt
    OR c.FirstEmployeeId=@reviewer OR c.SecondEmployeeId=@reviewer
    OR c.IsTracked<>CASE WHEN EXISTS(SELECT 1 FROM dbo.LotCountCells original WHERE original.StockCheckId=@count AND original.StockCheckDetailId=c.StockCheckDetailId) THEN 1 ELSE 0 END
    OR(c.SecondEmployeeId IS NULL AND r.StockCheckDetailId IS NOT NULL)
    OR(c.SecondEmployeeId IS NOT NULL AND(r.StockCheckDetailId IS NULL OR r.FirstQuantity<>c.FirstQuantity OR r.Quantity<>c.SecondQuantity
      OR r.EmployeeId<>c.SecondEmployeeId OR r.RecordedAt<>c.SecondRecordedAt))))
  OR (SELECT COUNT(*) FROM dbo.StockAdjustmentDetails WHERE AdjustmentId=@AdjustmentId)<>@nativeDeltas
  OR EXISTS(SELECT 1 FROM dbo.StockAdjustmentDetails d LEFT JOIN dbo.LotCountApprovedCells c ON c.RequestId=@Approval AND c.StockCheckDetailId=d.StockCheckDetailId
   WHERE d.AdjustmentId=@AdjustmentId AND(c.StockCheckDetailId IS NULL OR d.StockCheckId IS NULL OR d.StockCheckId<>@count
    OR d.WarehouseId<>c.WarehouseId OR d.LocationId<>c.LocationId OR d.ProductId<>c.ProductId
    OR c.SecondQuantity=c.SystemQuantity OR d.QuantityChange<>c.SecondQuantity-c.SystemQuantity))
  THROW 52306,'Native count/recount/variance no longer matches its frozen lot approval.',1;
 IF EXISTS(SELECT 1 FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId
   LEFT JOIN dbo.LotCountObservations f ON f.RequestId=l.FirstRequestId AND f.ItemId=l.ItemId
   LEFT JOIN dbo.LotCountObservations s ON s.RequestId=l.SecondRequestId AND s.ItemId=l.ItemId
   JOIN dbo.LotCountCommands cmdF ON cmdF.RequestId=l.FirstRequestId JOIN dbo.LotCountCommands cmdS ON cmdS.RequestId=l.SecondRequestId
   JOIN dbo.LotCountApprovedCells c ON c.RequestId=l.RequestId AND c.StockCheckDetailId=l.StockCheckDetailId
   WHERE l.RequestId=@Approval AND(c.IsTracked<>1 OR f.ItemId IS NULL OR s.ItemId IS NULL OR f.Quantity<>l.FirstQuantity OR s.Quantity<>l.SecondQuantity
    OR cmdF.Action<>'F' OR cmdS.Action<>'S' OR cmdS.FirstRequestId<>l.FirstRequestId
    OR cmdF.EmployeeId<>c.FirstEmployeeId OR cmdS.EmployeeId<>c.SecondEmployeeId OR cmdF.EmployeeId=cmdS.EmployeeId
    OR cmdF.RecordedAt<>c.FirstRecordedAt OR cmdS.RecordedAt<>c.SecondRecordedAt))
  OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c WHERE c.RequestId=@Approval AND c.IsTracked=1
   AND(c.FirstQuantity<>(SELECT SUM(CONVERT(decimal(28,2),l.FirstQuantity)) FROM dbo.LotCountApprovedLots l WHERE l.RequestId=c.RequestId AND l.StockCheckDetailId=c.StockCheckDetailId)
    OR c.SecondQuantity<>(SELECT SUM(CONVERT(decimal(28,2),l.SecondQuantity)) FROM dbo.LotCountApprovedLots l WHERE l.RequestId=c.RequestId AND l.StockCheckDetailId=c.StockCheckDetailId)))
  THROW 52306,'The original independent two-round observations are incomplete.',1;
 IF (SELECT COUNT(*) FROM dbo.LotCountApprovedProducts WHERE RequestId=@Approval)<>
    (SELECT COUNT(DISTINCT ProductId) FROM dbo.LotCountApprovedCells WHERE RequestId=@Approval AND IsTracked=1)
  OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedProducts p LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=p.ProductId
    WHERE p.RequestId=@Approval AND(cfg.ProductId IS NULL OR cfg.TrackingEnabled<>1 OR cfg.ExpiryRequired<>p.ExpiryRequired
    OR NOT EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c WHERE c.RequestId=@Approval AND c.ProductId=p.ProductId AND c.IsTracked=1)
    OR NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns opening WHERE opening.WarehouseId=p.WarehouseId AND opening.ProductId=p.ProductId)))
  OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c LEFT JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=c.ProductId
    WHERE c.RequestId=@Approval AND c.IsTracked<>ISNULL(CONVERT(int,cfg.TrackingEnabled),0))
  THROW 52308,'SKU tracking or expiry policy changed, or old approval has no policy snapshot.',1;
 IF EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c JOIN dbo.Products p ON p.ProductId=c.ProductId
   JOIN dbo.WarehouseLocations loc ON loc.LocationId=c.LocationId AND loc.WarehouseId=c.WarehouseId JOIN dbo.Warehouses w ON w.WarehouseId=c.WarehouseId
   WHERE c.RequestId=@Approval AND(p.IsActive=0 OR loc.IsActive=0 OR w.IsActive=0)
    AND(c.SystemQuantity<>c.SecondQuantity OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId
        WHERE l.RequestId=@Approval AND l.StockCheckDetailId=c.StockCheckDetailId AND l.SecondQuantity<>item.Quantity)))
  THROW 52308,'Changed count cells require active SKU, warehouse and location.',1;
 -- The temp delta must be exactly the native variance, with optional zero contexts only for real lot-only changes.
 IF EXISTS(SELECT 1 FROM #StockDelta GROUP BY WarehouseId,LocationId,ProductId HAVING COUNT(*)>1)
  OR EXISTS(SELECT 1 FROM #StockDelta d LEFT JOIN dbo.LotCountApprovedCells c ON c.RequestId=@Approval AND c.WarehouseId=d.WarehouseId AND c.LocationId=d.LocationId AND c.ProductId=d.ProductId
   WHERE c.StockCheckDetailId IS NULL OR d.OutQty<>CASE WHEN c.SystemQuantity>c.SecondQuantity THEN c.SystemQuantity-c.SecondQuantity ELSE 0 END
    OR d.InQty<>CASE WHEN c.SecondQuantity>c.SystemQuantity THEN c.SecondQuantity-c.SystemQuantity ELSE 0 END
    OR(d.OutQty=0 AND d.InQty=0 AND NOT EXISTS(SELECT 1 FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId
        WHERE l.RequestId=@Approval AND l.StockCheckDetailId=c.StockCheckDetailId AND l.SecondQuantity<>item.Quantity)))
  OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c WHERE c.RequestId=@Approval AND c.SystemQuantity<>c.SecondQuantity
    AND NOT EXISTS(SELECT 1 FROM #StockDelta d WHERE d.WarehouseId=c.WarehouseId AND d.LocationId=c.LocationId AND d.ProductId=c.ProductId))
  THROW 52307,'Native adjustment delta differs from the approved cell variance.',1;
 IF EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c LEFT JOIN dbo.Stock s WITH(UPDLOCK,HOLDLOCK)
    ON s.WarehouseId=c.WarehouseId AND s.LocationId=c.LocationId AND s.ProductId=c.ProductId
   LEFT JOIN #StockDelta d ON d.WarehouseId=c.WarehouseId AND d.LocationId=c.LocationId AND d.ProductId=c.ProductId
   WHERE c.RequestId=@Approval AND(s.StockId IS NULL OR s.Quantity<>CASE WHEN @AfterAggregate=1 THEN c.SecondQuantity ELSE c.SystemQuantity END
    OR((@AfterAggregate=0 OR d.ProductId IS NULL) AND s.UpdatedAt<>c.StockVersion)))
  OR EXISTS(SELECT 1 FROM dbo.Stock s JOIN dbo.LotCountApprovedProducts p ON p.RequestId=@Approval AND p.WarehouseId=s.WarehouseId AND p.ProductId=s.ProductId
    WHERE NOT EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c WHERE c.RequestId=@Approval AND c.WarehouseId=s.WarehouseId AND c.LocationId=s.LocationId AND c.ProductId=s.ProductId))
  THROW 52310,'Stock or its full tracked cell set changed after the count snapshot.',1;
 IF EXISTS(SELECT 1 FROM dbo.LotCountItems item JOIN dbo.LotCountApprovedCells c ON c.RequestId=@Approval AND c.StockCheckDetailId=item.StockCheckDetailId
   LEFT JOIN dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK) ON b.WarehouseId=c.WarehouseId AND b.LocationId=item.LocationId AND b.ProductId=item.ProductId AND b.LotId=item.LotId
   LEFT JOIN dbo.InventoryLots lot ON lot.LotId=item.LotId AND lot.ProductId=item.ProductId
   JOIN dbo.WarehouseLocations loc ON loc.LocationId=item.LocationId AND loc.WarehouseId=c.WarehouseId
   JOIN dbo.Products product ON product.ProductId=item.ProductId JOIN dbo.Warehouses warehouse ON warehouse.WarehouseId=c.WarehouseId
   LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=c.WarehouseId AND age.ProductId=item.ProductId AND age.LotId=item.LotId
   WHERE item.StockCheckId=@count AND item.LotId IS NOT NULL AND(b.LotId IS NULL OR b.Quantity<>item.Quantity OR b.Version<>item.BalanceVersion
    OR EXISTS(SELECT CONVERT(varbinary(max),lot.LotCode),lot.ManufactureDate,lot.ExpiryDate,lot.IsVerified,
        CONVERT(bit,CASE WHEN lot.LotCode=N'__UNVERIFIED__' THEN 1 ELSE 0 END),loc.IsQuarantine,
        CONVERT(bit,CASE WHEN loc.IsActive=1 AND product.IsActive=1 AND warehouse.IsActive=1 THEN 1 ELSE 0 END),age.ReceivedAt,ISNULL(age.HasOpeningCohort,0)
      EXCEPT SELECT CONVERT(varbinary(max),item.LotCode),item.ManufactureDate,item.ExpiryDate,item.IsVerified,item.IsUnknown,item.IsQuarantine,item.IsActive,item.ReceivedAt,item.IsOpeningCohort)))
  OR EXISTS(SELECT 1 FROM dbo.StockLotBalances b JOIN dbo.LotCountApprovedProducts p ON p.RequestId=@Approval AND p.WarehouseId=b.WarehouseId AND p.ProductId=b.ProductId
    WHERE NOT EXISTS(SELECT 1 FROM dbo.LotCountItems item WHERE item.StockCheckId=@count AND item.LocationId=b.LocationId AND item.ProductId=b.ProductId AND item.LotId=b.LotId))
  OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedCells c OUTER APPLY(SELECT SUM(CONVERT(decimal(28,2),Quantity)) AS Quantity FROM dbo.StockLotBalances b
    WHERE b.WarehouseId=c.WarehouseId AND b.LocationId=c.LocationId AND b.ProductId=c.ProductId)q
    WHERE c.RequestId=@Approval AND c.IsTracked=1 AND ISNULL(q.Quantity,0)<>c.SystemQuantity)
  THROW 52311,'Lot quantity, version, metadata, warehouse age or full lot set changed; reconcile before posting.',1;
 DECLARE @timezone sysname,@inclusive bit,@opening bit;
 SELECT @timezone=z.name,@inclusive=p.ExpiryDayInclusive,@opening=p.OpeningCohortFifoAllowed FROM dbo.WarehouseLotPolicies p WITH(UPDLOCK,HOLDLOCK)
  JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId WHERE p.WarehouseId=@warehouse AND p.PolicyApproved=1 AND p.Version=@policy
   AND NULLIF(LTRIM(RTRIM(p.PolicyEvidence)),N'') IS NOT NULL;
 IF @timezone IS NULL THROW 52309,'Approved warehouse policy/time zone changed.',1;
 SET @Utc=SYSUTCDATETIME();SET @Day=CONVERT(date,@Utc AT TIME ZONE 'UTC' AT TIME ZONE @timezone);
 -- Count corrections do not allocate by FEFO; current eligibility is required to protect every held unit.
 IF EXISTS(SELECT 1 FROM dbo.LotCountApprovedProducts p
   OUTER APPLY(SELECT CONVERT(decimal(28,2),ISNULL(SUM(CONVERT(decimal(28,2),l.SecondQuantity)),0)) AS Quantity
     FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId
     WHERE l.RequestId=@Approval AND item.ProductId=p.ProductId AND item.IsVerified=1 AND item.IsUnknown=0 AND item.IsQuarantine=0 AND item.IsActive=1
      AND item.ReceivedAt IS NOT NULL AND item.ReceivedAt<=@Utc AND(item.IsOpeningCohort=0 OR @opening=1)
      AND((item.ExpiryDate IS NULL AND p.ExpiryRequired=0) OR item.ExpiryDate>@Day OR(item.ExpiryDate=@Day AND @inclusive=1)))eligible
   OUTER APPLY(SELECT CONVERT(decimal(28,2),ISNULL(SUM(CONVERT(decimal(28,2),r.Held)),0)) AS Quantity FROM dbo.SalesReservations r
     JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId
     WHERE o.WarehouseId=@warehouse AND d.ProductId=p.ProductId)held
   WHERE p.RequestId=@Approval AND eligible.Quantity<held.Quantity)
  THROW 52312,'Final eligible counted stock cannot cover current sales holds.',1;
END;
GO
CREATE OR ALTER PROCEDURE dbo.PrepareLotCountPosting @PostingId bigint,@AdjustmentId int
AS
BEGIN
 SET NOCOUNT ON;DECLARE @approval uniqueidentifier,@utc datetime2,@day date;
 EXEC dbo.ValidateLotCountPosting @PostingId,@AdjustmentId,0,@approval OUTPUT,@utc OUTPUT,@day OUTPUT;
 IF @approval IS NULL RETURN;
 INSERT #StockDelta(WarehouseId,LocationId,ProductId,OutQty,InQty)
 SELECT c.WarehouseId,c.LocationId,c.ProductId,CONVERT(decimal(28,2),0),CONVERT(decimal(28,2),0) FROM dbo.LotCountApprovedCells c
 WHERE c.RequestId=@approval AND c.IsTracked=1 AND EXISTS(SELECT 1 FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId
   WHERE l.RequestId=@approval AND l.StockCheckDetailId=c.StockCheckDetailId AND l.SecondQuantity<>item.Quantity)
  AND NOT EXISTS(SELECT 1 FROM #StockDelta d WHERE d.WarehouseId=c.WarehouseId AND d.LocationId=c.LocationId AND d.ProductId=c.ProductId);
END;
GO
CREATE OR ALTER PROCEDURE dbo.ApplyLotCountPosting @PostingId bigint,@AdjustmentId int
AS
BEGIN
 SET NOCOUNT ON;DECLARE @approval uniqueidentifier,@utc datetime2,@day date;
 EXEC dbo.ValidateLotCountPosting @PostingId,@AdjustmentId,1,@approval OUTPUT,@utc OUTPUT,@day OUTPUT;
 IF @approval IS NULL RETURN;
 INSERT dbo.CountLotPostings(PostingId,AdjustmentId,StockCheckId,WarehouseId,ApprovalRequestId,WarehouseDate,ValidatedAtUtc)
 SELECT @PostingId,@AdjustmentId,StockCheckId,WarehouseId,RequestId,@day,@utc FROM dbo.LotCountApprovals WHERE RequestId=@approval;
 INSERT dbo.CountLotPostingLines(PostingId,StockCheckId,ApprovalRequestId,StockCheckDetailId,ItemId,WarehouseId,LocationId,ProductId,LotId,BeforeQuantity,AfterQuantity,QuantityChange)
 SELECT @PostingId,a.StockCheckId,@approval,l.StockCheckDetailId,l.ItemId,a.WarehouseId,item.LocationId,item.ProductId,item.LotId,item.Quantity,l.SecondQuantity,l.SecondQuantity-item.Quantity
 FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId JOIN dbo.LotCountApprovals a ON a.RequestId=l.RequestId
 WHERE l.RequestId=@approval AND l.SecondQuantity<>item.Quantity;
 UPDATE b SET Quantity=l.AfterQuantity FROM dbo.StockLotBalances b JOIN dbo.CountLotPostingLines l
  ON l.WarehouseId=b.WarehouseId AND l.LocationId=b.LocationId AND l.ProductId=b.ProductId AND l.LotId=b.LotId WHERE l.PostingId=@PostingId;
 IF @@ROWCOUNT<>(SELECT LotDeltaCount FROM dbo.LotCountApprovals WHERE RequestId=@approval)
  THROW 52313,'Count lot write coverage does not match approval.',1;
 IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN dbo.LotCountApprovedProducts p ON p.RequestId=@approval AND p.WarehouseId=s.WarehouseId AND p.ProductId=s.ProductId
   OUTER APPLY(SELECT SUM(CONVERT(decimal(28,2),Quantity)) AS Quantity FROM dbo.StockLotBalances b
    WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q WHERE s.Quantity<>ISNULL(q.Quantity,0))
  OR EXISTS(SELECT 1 FROM dbo.LotCountApprovedLots l JOIN dbo.LotCountItems item ON item.ItemId=l.ItemId JOIN dbo.LotCountApprovals a ON a.RequestId=l.RequestId
   LEFT JOIN dbo.StockLotBalances b ON b.WarehouseId=a.WarehouseId AND b.LocationId=item.LocationId AND b.ProductId=item.ProductId AND b.LotId=item.LotId
   WHERE l.RequestId=@approval AND item.LotId IS NOT NULL AND(b.LotId IS NULL OR b.Quantity<>l.SecondQuantity))
  THROW 52314,'Count lot and aggregate balances differ after posting.',1;
 DECLARE @zone sysname=(SELECT WindowsTimeZoneId FROM dbo.WarehouseLotPolicies WHERE WarehouseId=(SELECT WarehouseId FROM dbo.LotCountApprovals WHERE RequestId=@approval));
 IF CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE @zone)<>@day
  THROW 52309,'Warehouse day changed during posting; retry with current eligibility.',1;
END;
GO
-- Patch four existing modules surgically. Every backup is verified before changing text.
DECLARE @original nvarchar(max),@definition nvarchar(max),@anchor nvarchar(max),@hook nvarchar(max),@start int;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument'));
SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @baseHook nvarchar(max)=N'        -- LOT-HOOK-015: same transaction, after aggregate balances and before status/COMMIT.'+CHAR(10)
 +N'        EXEC dbo.ApplyLotStockPosting @PostingId,@DocumentType,@DocumentId,@ImportCheckId;'+CHAR(10)+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-HOOK-015',N'')))/LEN(N'LOT-HOOK-015')<>1
 OR CHARINDEX(@baseHook,@definition)=0 OR NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='015'
  AND DefinitionHash=HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText)))
 THROW 52320,'Reviewed parent lot hook and intact original backup required; never install preparation without atomic lot application.',1;
SET @anchor=N'        IF @DocumentType<>''TRANSFER_RECEIVE'' AND NOT EXISTS (SELECT 1 FROM #StockDelta)';
SET @hook=N'        IF @DocumentType=''ADJUST'' EXEC dbo.PrepareLotCountPosting @PostingId,@DocumentId; /* LOT-COUNT-PREPARE-023 */'+CHAR(10)+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52320,'Native empty-delta anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-PREPARE')
BEGIN
 IF CHARINDEX(N'LOT-COUNT-PREPARE-023',@definition)>0 THROW 52320,'Prepare hook exists without backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('023-PREPARE',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-PREPARE' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52320,'Prepare backup integrity failed.',1;
IF CHARINDEX(N'LOT-COUNT-PREPARE-023',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-COUNT-PREPARE-023',N'')))/LEN(N'LOT-COUNT-PREPARE-023')<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1 THROW 52320,'Prepare hook drift.',1;
SET @start=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52320,'Unexpected native declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @anchor=N'    SELECT d.* INTO #TrackedStockDelta FROM #StockDelta d';
SET @hook=N'    IF @DocumentType=''ADJUST'' BEGIN EXEC dbo.ApplyLotCountPosting @PostingId,@DocumentId; RETURN; END; /* LOT-COUNT-DISPATCH-023 */'+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52320,'Dispatcher anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-DISPATCH')
BEGIN
 IF CHARINDEX(N'LOT-COUNT-DISPATCH-023',@definition)>0 THROW 52320,'Dispatcher hook exists without backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('023-DISPATCH',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-DISPATCH' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52320,'Dispatcher backup integrity failed.',1;
IF CHARINDEX(N'LOT-COUNT-DISPATCH-023',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-COUNT-DISPATCH-023',N'')))/LEN(N'LOT-COUNT-DISPATCH-023')<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1 THROW 52320,'Dispatcher hook drift.',1;
SET @start=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52320,'Unexpected dispatcher declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.TR_StockPostings_SalesReservations'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @anchor=N'            GROUP BY h.WarehouseId,h.ProductId';
SET @hook=N'              AND NOT (h.ChangeType=''ADJUST'' AND EXISTS(SELECT 1 FROM dbo.ProductLotSettings cfg WHERE cfg.ProductId=h.ProductId AND cfg.TrackingEnabled=1)'+CHAR(10)
 +N'                AND EXISTS(SELECT 1 FROM dbo.LotCountApprovals a JOIN dbo.StockPostings posted ON posted.AdjustmentId=a.AdjustmentId WHERE posted.PostingId=h.PostingId AND a.NeedsPosting=1)) /* LOT-COUNT-HOLDS-023 */'+CHAR(10);
IF @definition IS NULL OR CHARINDEX(N'LOT-SUPPLIER-HOLD-020',@definition)=0
 OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52320,'Reviewed hold trigger anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-HOLDS')
BEGIN
 IF CHARINDEX(N'LOT-COUNT-HOLDS-023',@definition)>0 THROW 52320,'Hold hook exists without backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('023-HOLDS',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-HOLDS' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52320,'Hold backup integrity failed.',1;
IF CHARINDEX(N'LOT-COUNT-HOLDS-023',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-COUNT-HOLDS-023',N'')))/LEN(N'LOT-COUNT-HOLDS-023')<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1 THROW 52320,'Hold hook drift.',1;
-- Preserve the known leading comments retained from migration 004.
DECLARE @preamble nvarchar(400)=N'-- StockHistory projects the inserted posting before PostStockDocument updates the physical balance.'+CHAR(10)
 +N'-- Any subsequent validation failure rolls back both the posting and the reservation consumption.'+CHAR(10);
IF LEFT(@definition,LEN(@preamble))=@preamble
 SET @definition=SUBSTRING(@definition,LEN(@preamble)+1,LEN(@definition));
ELSE SET @preamble=N'';
SET @start=CHARINDEX(N'TRIGGER',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52320,'Unexpected hold declaration.',1;
SET @definition=@preamble+N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
SELECT @original=OBJECT_DEFINITION(OBJECT_ID('dbo.LotStockHistory'));SET @definition=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
SET @hook=CHAR(10)+N'    UNION ALL /* LOT-COUNT-HISTORY-023 */'+CHAR(10)
 +N'    SELECT l.PostingId,''COUNT_ADJUST'',l.StockCheckDetailId,CAST(NULL AS int),l.WarehouseId,l.LocationId,l.ProductId,l.LotId,l.QuantityChange,p.PostedBy,p.PostedAt'+CHAR(10)
 +N'    FROM dbo.CountLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId';
IF @definition IS NULL THROW 52320,'Lot history missing.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-HISTORY')
BEGIN
 IF CHARINDEX(N'LOT-COUNT-HISTORY-023',@definition)>0 THROW 52320,'History hook exists without backup.',1;
 INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('023-HISTORY',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='023-HISTORY' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52320,'History backup integrity failed.',1;
IF CHARINDEX(N'LOT-COUNT-HISTORY-023',@definition)=0
BEGIN
 WHILE RIGHT(@definition,1) IN(';',CHAR(10),CHAR(13),' ') SET @definition=LEFT(@definition,LEN(@definition+N'#')-2);
 SET @definition=@definition+@hook+N';';
END
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-COUNT-HISTORY-023',N'')))/LEN(N'LOT-COUNT-HISTORY-023')<>1
 OR (LEN(@definition)-LEN(REPLACE(@definition,@hook+N';',N'')))/LEN(@hook+N';')<>1 THROW 52320,'History hook drift.',1;
SET @start=CHARINDEX(N'VIEW',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52320,'Unexpected history declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
GO
CREATE OR ALTER TRIGGER dbo.TR_CountLotPostings_Immutable ON dbo.CountLotPostings AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52321,'Count lot posting audit is immutable.',1;END;
GO
CREATE OR ALTER TRIGGER dbo.TR_CountLotPostingLines_Immutable ON dbo.CountLotPostingLines AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;IF EXISTS(SELECT 1 FROM deleted) THROW 52321,'Count lot movement audit is immutable.',1;END;
GO
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
 DENY INSERT,UPDATE,DELETE ON dbo.CountLotPostings TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.CountLotPostingLines TO warehouse_stock_operator;
 DENY EXECUTE ON dbo.ValidateLotCountPosting TO warehouse_stock_operator;
 DENY EXECUTE ON dbo.PrepareLotCountPosting TO warehouse_stock_operator;
 DENY EXECUTE ON dbo.ApplyLotCountPosting TO warehouse_stock_operator;
END;
COMMIT;
