-- Inactive, isolated supplier return integration. Keep activation CHECK intact.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 52000,'Fresh isolated lot database session required.',1;
IF OBJECT_ID('dbo.ApplyLotCustomerReturn','P') IS NULL OR OBJECT_ID('dbo.ImportLotPostingLines','U') IS NULL
    OR OBJECT_ID('dbo.TR_StockPostings_SalesReservations','TR') IS NULL
    OR ISNULL(CHARINDEX(N'EXEC dbo.ApplyLotStockPosting @PostingId,@DocumentType,@DocumentId,@ImportCheckId;',OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument'))),0)=0
    OR ISNULL(CHARINDEX(N'EXEC dbo.ApplyLotExportPosting @PostingId,@DocumentId;',OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'))),0)=0
    OR ISNULL(CHARINDEX(N'EXEC dbo.ApplyLotCustomerReturn @PostingId,@DocumentId;',OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'))),0)=0
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 52001,'Migrations through 019 and intact activation guard required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52002,'Cannot lock supplier lot return installation.',1;
IF OBJECT_ID('dbo.PurchaseReturnLotDrafts','U') IS NULL
BEGIN
    CREATE TABLE dbo.PurchaseReturnLotDrafts(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY,PurchaseReturnId int NOT NULL,WarehouseId int NOT NULL,SourceImportId int NOT NULL,
        Revision int NOT NULL CHECK(Revision>0),ExpectedRevision int NOT NULL CHECK(ExpectedRevision>=0),
        EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),SourceVersion char(64) NOT NULL,RequestHash char(64) NOT NULL,
        PolicyVersion binary(8) NOT NULL,PlannedWarehouseDate date NOT NULL,LineCount int NOT NULL CHECK(LineCount BETWEEN 1 AND 500),
        CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_PurchaseReturnLotDrafts_Revision CHECK(Revision=ExpectedRevision+1),
        CONSTRAINT UQ_PurchaseReturnLotDrafts_Revision UNIQUE(PurchaseReturnId,Revision),
        CONSTRAINT UQ_PurchaseReturnLotDrafts_Context UNIQUE(RequestId,PurchaseReturnId,WarehouseId,SourceImportId),
        CONSTRAINT FK_PurchaseReturnLotDrafts_Return FOREIGN KEY(PurchaseReturnId,WarehouseId,SourceImportId)
            REFERENCES dbo.PurchaseReturns(PurchaseReturnId,WarehouseId,ImportId)
    );
    CREATE TABLE dbo.PurchaseReturnLotDraftLines(
        RequestId uniqueidentifier NOT NULL,PurchaseReturnId int NOT NULL,WarehouseId int NOT NULL,SourceImportId int NOT NULL,
        PurchaseReturnDetailId int NOT NULL,ProductId int NOT NULL,LotId int NOT NULL,LocationId int NOT NULL,
        SourcePostingId bigint NOT NULL,SourceImportDetailId int NOT NULL,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
        FromRejected bit NOT NULL,ExpectedBalanceVersion binary(8) NOT NULL,
        CONSTRAINT PK_PurchaseReturnLotDraftLines PRIMARY KEY(RequestId,PurchaseReturnDetailId,SourcePostingId,LotId),
        CONSTRAINT FK_PurchaseReturnLotDraftLines_Header FOREIGN KEY(RequestId,PurchaseReturnId,WarehouseId,SourceImportId)
            REFERENCES dbo.PurchaseReturnLotDrafts(RequestId,PurchaseReturnId,WarehouseId,SourceImportId),
        CONSTRAINT FK_PurchaseReturnLotDraftLines_Origin FOREIGN KEY(SourcePostingId,SourceImportDetailId,LotId)
            REFERENCES dbo.ImportLotPostingLines(PostingId,ImportDetailId,LotId),
        CONSTRAINT FK_PurchaseReturnLotDraftLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_PurchaseReturnLotDraftLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
    );
    CREATE TABLE dbo.PurchaseReturnLotPostings(
        PostingId bigint NOT NULL PRIMARY KEY REFERENCES dbo.StockPostings(PostingId),PurchaseReturnId int NOT NULL UNIQUE,
        WarehouseId int NOT NULL,SourceImportId int NOT NULL,DraftRequestId uniqueidentifier NOT NULL,
        PolicyVersion binary(8) NOT NULL,WarehouseDate date NOT NULL,
        CONSTRAINT UQ_PurchaseReturnLotPostings_Context UNIQUE(PostingId,PurchaseReturnId,WarehouseId,SourceImportId),
        CONSTRAINT FK_PurchaseReturnLotPostings_Draft FOREIGN KEY(DraftRequestId,PurchaseReturnId,WarehouseId,SourceImportId)
            REFERENCES dbo.PurchaseReturnLotDrafts(RequestId,PurchaseReturnId,WarehouseId,SourceImportId)
    );
    CREATE TABLE dbo.PurchaseReturnLotPostingLines(
        PostingId bigint NOT NULL,PurchaseReturnId int NOT NULL,WarehouseId int NOT NULL,SourceImportId int NOT NULL,
        PurchaseReturnDetailId int NOT NULL REFERENCES dbo.PurchaseReturnDetails(PurchaseReturnDetailId),ProductId int NOT NULL,LotId int NOT NULL,LocationId int NOT NULL,
        SourcePostingId bigint NOT NULL,SourceImportDetailId int NOT NULL,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
        FromRejected bit NOT NULL,SourceBalanceVersion binary(8) NOT NULL,
        CONSTRAINT PK_PurchaseReturnLotPostingLines PRIMARY KEY(PostingId,PurchaseReturnDetailId,SourcePostingId,LotId),
        CONSTRAINT FK_PurchaseReturnLotPostingLines_Header FOREIGN KEY(PostingId,PurchaseReturnId,WarehouseId,SourceImportId)
            REFERENCES dbo.PurchaseReturnLotPostings(PostingId,PurchaseReturnId,WarehouseId,SourceImportId),
        CONSTRAINT FK_PurchaseReturnLotPostingLines_Origin FOREIGN KEY(SourcePostingId,SourceImportDetailId,LotId)
            REFERENCES dbo.ImportLotPostingLines(PostingId,ImportDetailId,LotId),
        CONSTRAINT FK_PurchaseReturnLotPostingLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_PurchaseReturnLotPostingLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
    );
END;
IF OBJECT_ID('dbo.PurchaseReturnLotDraftLines','U') IS NULL OR OBJECT_ID('dbo.PurchaseReturnLotPostings','U') IS NULL OR OBJECT_ID('dbo.PurchaseReturnLotPostingLines','U') IS NULL
    THROW 52003,'Incomplete supplier lot return schema; inspect before retrying.',1;
GO
CREATE OR ALTER PROCEDURE dbo.ApplyLotSupplierReturn @PostingId bigint,@PurchaseReturnId int
AS
BEGIN
    SET NOCOUNT ON;
    IF XACT_STATE()<>1 OR @@TRANCOUNT=0 OR OBJECT_ID('tempdb..#TrackedStockDelta') IS NULL
        OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
        THROW 52004,'Supplier lot returns require the owning posting transaction and lock.',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.StockPostings WHERE PostingId=@PostingId AND PurchaseReturnId=@PurchaseReturnId)
        OR EXISTS(SELECT 1 FROM dbo.PurchaseReturnLotPostings WHERE PostingId=@PostingId OR PurchaseReturnId=@PurchaseReturnId)
        THROW 52005,'Supplier lot return context invalid or already materialized.',1;
    DECLARE @warehouse int,@import int,@draft uniqueidentifier,@count int,@policy binary(8),@planned date,
        @zone nvarchar(128),@inclusive bit,@opening bit,@today date;
    SELECT @warehouse=WarehouseId,@import=ImportId FROM dbo.PurchaseReturns WHERE PurchaseReturnId=@PurchaseReturnId AND Status='APPROVED';
    SELECT TOP(1) @draft=RequestId,@count=LineCount,@policy=PolicyVersion,@planned=PlannedWarehouseDate
        FROM dbo.PurchaseReturnLotDrafts WHERE PurchaseReturnId=@PurchaseReturnId ORDER BY Revision DESC;
    IF @warehouse IS NULL OR @import IS NULL OR @draft IS NULL
        OR NOT EXISTS(SELECT 1 FROM dbo.PurchaseReturnLotDrafts WHERE RequestId=@draft AND WarehouseId=@warehouse AND SourceImportId=@import)
        OR @count<>(SELECT COUNT(*) FROM dbo.PurchaseReturnLotDraftLines WHERE RequestId=@draft)
        THROW 52006,'Complete current supplier return allocation required.',1;
    SELECT @zone=p.WindowsTimeZoneId,@inclusive=p.ExpiryDayInclusive,@opening=p.OpeningCohortFifoAllowed
    FROM dbo.WarehouseLotPolicies p JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId
    WHERE p.WarehouseId=@warehouse AND p.PolicyApproved=1 AND p.Version=@policy AND NULLIF(LTRIM(RTRIM(p.PolicyEvidence)),N'') IS NOT NULL;
    IF @zone IS NULL THROW 52011,'Supplier return policy or version changed.',1;
    SET @today=CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE @zone);
    IF @today<>@planned THROW 52011,'Warehouse day changed; prepare a new supplier return allocation.',1;
    SELECT a.* INTO #SupplierReturnLots FROM dbo.PurchaseReturnLotDraftLines a
        JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=a.ProductId AND cfg.TrackingEnabled=1 WHERE a.RequestId=@draft;
    IF EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM #SupplierReturnLots a WHERE a.PurchaseReturnDetailId=d.PurchaseReturnDetailId AND a.ProductId=d.ProductId)q
        WHERE d.PurchaseReturnId=@PurchaseReturnId AND (q.Quantity IS NULL OR q.Quantity<>d.Quantity))
        OR EXISTS(SELECT 1 FROM #SupplierReturnLots a
            LEFT JOIN dbo.PurchaseReturnDetails d ON d.PurchaseReturnId=@PurchaseReturnId AND d.PurchaseReturnDetailId=a.PurchaseReturnDetailId AND d.ProductId=a.ProductId
            LEFT JOIN dbo.ImportLotPostingLines origin ON origin.PostingId=a.SourcePostingId AND origin.ImportDetailId=a.SourceImportDetailId AND origin.LotId=a.LotId
            LEFT JOIN dbo.StockPostings p ON p.PostingId=origin.PostingId
            LEFT JOIN dbo.ImportReceipts receipt ON receipt.ImportId=origin.ImportId
            LEFT JOIN dbo.ReceiptAllocations quality ON quality.ImportDetailId=a.SourceImportDetailId
            LEFT JOIN dbo.WarehouseLocations loc ON loc.LocationId=a.LocationId AND loc.WarehouseId=a.WarehouseId
            LEFT JOIN dbo.InventoryLots lot ON lot.LotId=a.LotId AND lot.ProductId=a.ProductId
            WHERE d.PurchaseReturnDetailId IS NULL OR origin.PostingId IS NULL OR p.ImportId IS NULL OR p.ImportId<>@import OR p.ImportCheckId IS NULL
                OR receipt.ImportId IS NULL OR receipt.Status<>'COMPLETED' OR receipt.WarehouseId<>@warehouse
                OR quality.ImportDetailId IS NULL OR origin.ImportId<>@import OR origin.WarehouseId<>@warehouse OR origin.ProductId<>a.ProductId
                OR d.ImportId<>@import OR d.ImportDetailId<>a.SourceImportDetailId OR d.WarehouseId<>@warehouse OR d.LocationId<>a.LocationId
                OR a.SourceImportId<>@import OR a.PurchaseReturnId<>@PurchaseReturnId OR a.WarehouseId<>@warehouse
                OR loc.LocationId IS NULL OR loc.IsActive=0 OR lot.LotId IS NULL OR lot.IsVerified=0
                OR a.FromRejected<>CONVERT(bit,CASE WHEN quality.BadQuantity>0 THEN 1 ELSE 0 END)
                OR (quality.BadQuantity>0 AND (quality.QuarantineLocationId IS NULL OR a.LocationId<>quality.QuarantineLocationId OR loc.IsQuarantine=0)))
        THROW 52007,'Supplier return must use original receipt/lot, quality pool and valid source location.',1;
    -- Full frozen quality coverage prevents a missing bad-lot row being treated as a good-only source.
    IF EXISTS(SELECT 1 FROM(SELECT DISTINCT SourcePostingId,SourceImportDetailId FROM #SupplierReturnLots)s
        JOIN dbo.ReceiptAllocations quality ON quality.ImportDetailId=s.SourceImportDetailId
        JOIN dbo.ImportDetails native ON native.ImportDetailId=s.SourceImportDetailId
        OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(GoodQuantity)) AS GoodQuantity,CONVERT(decimal(28,2),SUM(BadQuantity)) AS BadQuantity FROM dbo.ImportLotPostingLines frozen
            WHERE frozen.PostingId=s.SourcePostingId AND frozen.ImportDetailId=s.SourceImportDetailId)q
        WHERE q.GoodQuantity IS NULL OR q.GoodQuantity<>quality.GoodQuantity OR q.BadQuantity<>quality.BadQuantity
            OR q.GoodQuantity+q.BadQuantity<>native.Quantity)
        OR EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails old JOIN dbo.StockPostings p ON p.PurchaseReturnId=old.PurchaseReturnId
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.PurchaseReturnLotPostingLines frozen
                WHERE frozen.PostingId=p.PostingId AND frozen.PurchaseReturnDetailId=old.PurchaseReturnDetailId
                    AND frozen.PurchaseReturnId=old.PurchaseReturnId AND frozen.WarehouseId=old.WarehouseId AND frozen.ProductId=old.ProductId
                    AND frozen.SourceImportId=old.ImportId AND frozen.SourceImportDetailId=old.ImportDetailId AND frozen.LocationId=old.LocationId)q
            WHERE p.PostingId<>@PostingId AND ISNULL(q.Quantity,0)<>old.Quantity
                AND (EXISTS(SELECT 1 FROM #SupplierReturnLots a WHERE a.SourceImportDetailId=old.ImportDetailId)
                    OR EXISTS(SELECT 1 FROM dbo.PurchaseReturnLotPostingLines frozen JOIN #SupplierReturnLots a ON a.SourceImportDetailId=frozen.SourceImportDetailId
                        WHERE frozen.PostingId=p.PostingId AND frozen.PurchaseReturnDetailId=old.PurchaseReturnDetailId)))
        OR EXISTS(SELECT 1 FROM(SELECT SourcePostingId,SourceImportDetailId,LotId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity
            FROM #SupplierReturnLots GROUP BY SourcePostingId,SourceImportDetailId,LotId)a
            JOIN dbo.ImportLotPostingLines origin ON origin.PostingId=a.SourcePostingId AND origin.ImportDetailId=a.SourceImportDetailId AND origin.LotId=a.LotId
            JOIN dbo.ReceiptAllocations quality ON quality.ImportDetailId=a.SourceImportDetailId
            OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity FROM dbo.PurchaseReturnLotPostingLines prior
                WHERE prior.SourcePostingId=a.SourcePostingId AND prior.SourceImportDetailId=a.SourceImportDetailId AND prior.LotId=a.LotId)q
            WHERE a.Quantity+ISNULL(q.Quantity,0)>CASE WHEN quality.BadQuantity>0 THEN origin.BadQuantity ELSE origin.GoodQuantity END)
        THROW 52008,'Supplier return exceeds original lot pool or historical provenance/quality needs reconciliation.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta WHERE WarehouseId<>@warehouse OR InQty<>0 OR OutQty<=0)
        THROW 52013,'Supplier return aggregate delta invalid.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta d WHERE NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=d.WarehouseId AND r.ProductId=d.ProductId))
        OR EXISTS(SELECT 1 FROM dbo.Stock s JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
            LEFT JOIN #TrackedStockDelta d ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
                WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
            WHERE ISNULL(q.Quantity,0)<>s.Quantity+ISNULL(d.OutQty,0)-ISNULL(d.InQty,0))
        THROW 52009,'Lot and aggregate balances differ before supplier return.',1;
    SELECT WarehouseId,LocationId,ProductId,LotId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity INTO #SupplierLotOutgoing
        FROM #SupplierReturnLots GROUP BY WarehouseId,LocationId,ProductId,LotId;
    IF EXISTS(SELECT 1 FROM #SupplierReturnLots a LEFT JOIN dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
        ON b.WarehouseId=a.WarehouseId AND b.LocationId=a.LocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
        WHERE b.LotId IS NULL OR b.Version<>a.ExpectedBalanceVersion)
        OR EXISTS(SELECT 1 FROM #SupplierLotOutgoing a JOIN dbo.StockLotBalances b ON b.WarehouseId=a.WarehouseId AND b.LocationId=a.LocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
            WHERE a.Quantity>b.Quantity)
        THROW 52010,'Supplier return lot balance/version changed or quantity is insufficient.',1;
    -- Raw PRE-return lot balances, not the drift-guarded view during aggregate/lot transition.
    SELECT b.WarehouseId,b.LocationId,b.ProductId,b.LotId,b.Quantity INTO #SupplierEligibleBefore
    FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
    JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t ON t.WarehouseId=b.WarehouseId AND t.ProductId=b.ProductId
    JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=b.ProductId AND cfg.TrackingEnabled=1
    JOIN dbo.InventoryLots lot ON lot.LotId=b.LotId AND lot.ProductId=b.ProductId AND lot.IsVerified=1
    JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId AND loc.IsActive=1 AND loc.IsQuarantine=0
    JOIN dbo.Products product ON product.ProductId=b.ProductId AND product.IsActive=1
    JOIN dbo.Warehouses warehouse ON warehouse.WarehouseId=b.WarehouseId AND warehouse.IsActive=1
    JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
    WHERE b.Quantity>0 AND (age.HasOpeningCohort=0 OR @opening=1)
        AND ((lot.ExpiryDate IS NULL AND cfg.ExpiryRequired=0) OR lot.ExpiryDate>@today OR (@inclusive=1 AND lot.ExpiryDate=@today));
    IF EXISTS(SELECT 1 FROM(SELECT a.WarehouseId,a.ProductId,CONVERT(decimal(28,2),SUM(a.Quantity)) AS Quantity FROM #SupplierLotOutgoing a
        JOIN #SupplierEligibleBefore b ON b.WarehouseId=a.WarehouseId AND b.LocationId=a.LocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
        GROUP BY a.WarehouseId,a.ProductId)returned
        OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity FROM #SupplierEligibleBefore b WHERE b.WarehouseId=returned.WarehouseId AND b.ProductId=returned.ProductId)eligible
        OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(r.Held)) AS Quantity FROM dbo.SalesReservations r
            JOIN dbo.SalesOrderDetails line ON line.SalesOrderDetailId=r.SalesOrderDetailId JOIN dbo.SalesOrders ord ON ord.SalesOrderId=line.SalesOrderId
            WHERE ord.WarehouseId=returned.WarehouseId AND line.ProductId=returned.ProductId)held
        WHERE ISNULL(eligible.Quantity,0)-returned.Quantity<ISNULL(held.Quantity,0))
        THROW 52012,'Supplier return would consume protected saleable stock; reservations remain unchanged.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta d FULL JOIN(SELECT WarehouseId,LocationId,ProductId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity
        FROM #SupplierLotOutgoing GROUP BY WarehouseId,LocationId,ProductId)a ON a.WarehouseId=d.WarehouseId AND a.LocationId=d.LocationId AND a.ProductId=d.ProductId
        WHERE d.ProductId IS NULL OR a.ProductId IS NULL OR d.OutQty<>a.Quantity)
        THROW 52013,'Supplier lot movements differ from aggregate return movements.',1;
    INSERT dbo.PurchaseReturnLotPostings(PostingId,PurchaseReturnId,WarehouseId,SourceImportId,DraftRequestId,PolicyVersion,WarehouseDate)
        VALUES(@PostingId,@PurchaseReturnId,@warehouse,@import,@draft,@policy,@today);
    INSERT dbo.PurchaseReturnLotPostingLines(PostingId,PurchaseReturnId,WarehouseId,SourceImportId,PurchaseReturnDetailId,ProductId,LotId,LocationId,SourcePostingId,SourceImportDetailId,Quantity,FromRejected,SourceBalanceVersion)
        SELECT @PostingId,@PurchaseReturnId,WarehouseId,SourceImportId,PurchaseReturnDetailId,ProductId,LotId,LocationId,SourcePostingId,SourceImportDetailId,Quantity,FromRejected,ExpectedBalanceVersion FROM #SupplierReturnLots;
    UPDATE b SET Quantity=b.Quantity-a.Quantity FROM dbo.StockLotBalances b JOIN #SupplierLotOutgoing a
        ON a.WarehouseId=b.WarehouseId AND a.LocationId=b.LocationId AND a.ProductId=b.ProductId AND a.LotId=b.LotId;
    IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
        WHERE s.Quantity<>ISNULL(q.Quantity,0)) THROW 52014,'Lot and aggregate balances differ after supplier return.',1;
END;
GO
DECLARE @original nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'));
DECLARE @definition nvarchar(max)=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @anchor nvarchar(max)=N'    IF @DocumentType<>''IMPORT'''+CHAR(10)+N'        THROW 51505,''This tracked posting path is not integrated yet; activation remains prohibited.'',1;';
DECLARE @hook nvarchar(max)=N'    -- LOT-SUPPLIER-RETURN-020'+CHAR(10)+N'    IF @DocumentType=''PURCHASE_RETURN'''+CHAR(10)+N'    BEGIN'+CHAR(10)
    +N'        EXEC dbo.ApplyLotSupplierReturn @PostingId,@DocumentId;'+CHAR(10)+N'        RETURN;'+CHAR(10)+N'    END;'+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 52020,'Dispatcher anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='020-DISPATCH')
BEGIN
    IF CHARINDEX(N'LOT-SUPPLIER-RETURN-020',@definition)>0 THROW 52020,'Dispatcher backup missing.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('020-DISPATCH',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='020-DISPATCH' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52020,'Dispatcher backup integrity failed.',1;
IF CHARINDEX(N'LOT-SUPPLIER-RETURN-020',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
    OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-SUPPLIER-RETURN-020',N'')))/LEN(N'LOT-SUPPLIER-RETURN-020')<>1 THROW 52020,'Supplier hook drift.',1;
DECLARE @start int=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52020,'Unexpected dispatcher declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
GO
DECLARE @original nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.LotStockHistory'));
DECLARE @view nvarchar(max)=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @addition nvarchar(max)=CHAR(10)+N'    UNION ALL /* LOT-SUPPLIER-HISTORY-020 */'+CHAR(10)
    +N'    SELECT l.PostingId,''PURCHASE_RETURN'',l.PurchaseReturnDetailId,CAST(NULL AS int),l.WarehouseId,l.LocationId,l.ProductId,l.LotId,-l.Quantity,p.PostedBy,p.PostedAt'+CHAR(10)
    +N'    FROM dbo.PurchaseReturnLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId';
IF @view IS NULL THROW 52021,'Lot history unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='020-HISTORY')
BEGIN
    IF CHARINDEX(N'LOT-SUPPLIER-HISTORY-020',@view)>0 THROW 52021,'History backup missing.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('020-HISTORY',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='020-HISTORY' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52021,'History backup integrity failed.',1;
IF CHARINDEX(N'LOT-SUPPLIER-HISTORY-020',@view)=0
BEGIN
    WHILE RIGHT(@view,1) IN(';',CHAR(10),CHAR(13),' ') SET @view=LEFT(@view,LEN(@view+N'#')-2);
    SET @view=@view+@addition+N';';
END
ELSE IF (LEN(@view)-LEN(REPLACE(@view,N'LOT-SUPPLIER-HISTORY-020',N'')))/LEN(N'LOT-SUPPLIER-HISTORY-020')<>1 OR CHARINDEX(@addition+N';',@view)=0 THROW 52021,'Supplier history branch drift.',1;
DECLARE @start int=CHARINDEX(N'VIEW',UPPER(@view));IF @start NOT BETWEEN 1 AND 40 THROW 52021,'Unexpected history declaration.',1;
SET @view=N'ALTER '+SUBSTRING(@view,@start,LEN(@view));EXEC sys.sp_executesql @view;
GO
-- Exclude ONLY tracked supplier-return movements from the legacy ordinary-location
-- hold test. ApplyLotSupplierReturn rechecks the actual eligible lots in the same transaction.
-- Export hold consumption and every untracked/other movement retain the exact old behavior.
DECLARE @original nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.TR_StockPostings_SalesReservations'));
DECLARE @definition nvarchar(max)=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @holdAnchor nvarchar(max)=N'WHERE l.IsActive=1 AND l.IsQuarantine=0 GROUP BY h.WarehouseId,h.ProductId';
DECLARE @holdHook nvarchar(max)=N'WHERE l.IsActive=1 AND l.IsQuarantine=0'+CHAR(10)
    +N'              AND NOT (h.ChangeType=''PURCHASE_RETURN'' AND EXISTS(SELECT 1 FROM dbo.ProductLotSettings cfg WHERE cfg.ProductId=h.ProductId AND cfg.TrackingEnabled=1)) /* LOT-SUPPLIER-HOLD-020 */'+CHAR(10)
    +N'            GROUP BY h.WarehouseId,h.ProductId';
IF @definition IS NULL THROW 52022,'Legacy reservation trigger unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='020-HOLDS')
BEGIN
    IF CHARINDEX(N'LOT-SUPPLIER-HOLD-020',@definition)>0 THROW 52022,'Hold trigger backup missing.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('020-HOLDS',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='020-HOLDS' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 52022,'Hold trigger backup integrity failed.',1;
IF CHARINDEX(N'LOT-SUPPLIER-HOLD-020',@definition)=0
BEGIN
    IF (LEN(@definition)-LEN(REPLACE(@definition,@holdAnchor,N'')))/LEN(@holdAnchor)<>1 THROW 52022,'Hold trigger anchor drift.',1;
    SET @definition=REPLACE(@definition,@holdAnchor,@holdHook);
END
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@holdHook,N'')))/LEN(@holdHook)<>1
    OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-SUPPLIER-HOLD-020',N'')))/LEN(N'LOT-SUPPLIER-HOLD-020')<>1 THROW 52022,'Hold trigger hook drift.',1;
-- 004 keeps these leading comments in sys.sql_modules. Recognize only that
-- known preamble; retain the declaration guard and preserve the comments.
DECLARE @preamble nvarchar(400)=N'-- StockHistory projects the inserted posting before PostStockDocument updates the physical balance.'+CHAR(10)
    +N'-- Any subsequent validation failure rolls back both the posting and the reservation consumption.'+CHAR(10);
IF LEFT(@definition,LEN(@preamble))=@preamble
    SET @definition=SUBSTRING(@definition,LEN(@preamble)+1,LEN(@definition));
ELSE SET @preamble=N'';
DECLARE @start int=CHARINDEX(N'TRIGGER',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 52022,'Unexpected hold trigger declaration.',1;
SET @definition=@preamble+N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
    DENY INSERT,UPDATE,DELETE ON dbo.PurchaseReturnLotPostings TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.PurchaseReturnLotPostingLines TO warehouse_stock_operator;
    DENY EXECUTE ON dbo.ApplyLotSupplierReturn TO warehouse_stock_operator;
END;
COMMIT;
