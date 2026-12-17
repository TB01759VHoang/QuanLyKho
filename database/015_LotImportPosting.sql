-- Inactive integration work. Isolated copies only. Keep ActivationPending CHECK intact.
-- Apply with sqlcmd -b, after verified 012/013/014; capture logs and inspect after interruption.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 51500,'Lot posting integration requires an isolated lot database.',1;
IF OBJECT_ID('dbo.LotReceiptDraftLines','U') IS NULL
    OR OBJECT_ID('dbo.PostStockDocument','P') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 51501,'Receipt drafts, posting procedure and activation guard required.',1;
BEGIN TRANSACTION;
DECLARE @installLock int;
EXEC @installLock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=15000;
IF @installLock<0 THROW 51502,'Cannot lock lot posting installation.',1;
IF OBJECT_ID('dbo.ImportLotPostings','U') IS NULL
BEGIN
    CREATE TABLE dbo.ImportLotPostings(
        PostingId bigint NOT NULL PRIMARY KEY REFERENCES dbo.StockPostings(PostingId),
        ImportId int NOT NULL,
        WarehouseId int NOT NULL,
        DraftRequestId uniqueidentifier NOT NULL,
        CONSTRAINT UQ_ImportLotPostings_Import UNIQUE(ImportId),
        CONSTRAINT UQ_ImportLotPostings_Context UNIQUE(PostingId,ImportId,WarehouseId),
        CONSTRAINT FK_ImportLotPostings_Draft FOREIGN KEY(DraftRequestId,ImportId,WarehouseId)
            REFERENCES dbo.LotReceiptDrafts(RequestId,ImportId,WarehouseId)
    );
    CREATE TABLE dbo.ImportLotPostingLines(
        PostingId bigint NOT NULL,
        ImportId int NOT NULL,
        WarehouseId int NOT NULL,
        ImportDetailId int NOT NULL,
        ProductId int NOT NULL,
        LotId int NOT NULL,
        GoodLocationId int NOT NULL,
        QuarantineLocationId int NULL,
        GoodQuantity decimal(18,2) NOT NULL CHECK(GoodQuantity>=0),
        BadQuantity decimal(18,2) NOT NULL CHECK(BadQuantity>=0),
        CONSTRAINT PK_ImportLotPostingLines PRIMARY KEY(PostingId,ImportDetailId,LotId),
        CONSTRAINT FK_ImportLotPostingLines_Header FOREIGN KEY(PostingId,ImportId,WarehouseId)
            REFERENCES dbo.ImportLotPostings(PostingId,ImportId,WarehouseId),
        CONSTRAINT FK_ImportLotPostingLines_Source FOREIGN KEY(ImportId,ImportDetailId,ProductId)
            REFERENCES dbo.ImportDetails(ImportId,ImportDetailId,ProductId),
        CONSTRAINT FK_ImportLotPostingLines_Lot FOREIGN KEY(LotId,ProductId)
            REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_ImportLotPostingLines_Good FOREIGN KEY(GoodLocationId,WarehouseId)
            REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
        CONSTRAINT FK_ImportLotPostingLines_Bad FOREIGN KEY(QuarantineLocationId,WarehouseId)
            REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
        CONSTRAINT CK_ImportLotPostingLines_Quantity CHECK(GoodQuantity+BadQuantity>0 AND (BadQuantity=0 OR QuarantineLocationId IS NOT NULL))
    );
END;
IF OBJECT_ID('dbo.ImportLotPostingLines','U') IS NULL
    THROW 51503,'Incomplete lot import posting schema; reconcile before retrying.',1;
IF OBJECT_ID('dbo.LotPostingModuleBackups','U') IS NULL
    CREATE TABLE dbo.LotPostingModuleBackups(
        MigrationId varchar(16) NOT NULL PRIMARY KEY,
        DefinitionText nvarchar(max) NOT NULL,
        DefinitionHash binary(32) NOT NULL,
        CapturedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME()
    );
GO
CREATE OR ALTER PROCEDURE dbo.ApplyLotStockPosting
    @PostingId bigint,@DocumentType varchar(20),@DocumentId int,@ImportCheckId int
AS
BEGIN
    SET NOCOUNT ON;
    -- Invoked after aggregate Stock writes, before document status/COMMIT in its caller.
    -- Errors must escape to PostStockDocument's CATCH so BOTH stock levels roll back.
    IF XACT_STATE()<>1 OR @@TRANCOUNT=0
        OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
        OR OBJECT_ID('tempdb..#StockDelta') IS NULL
        THROW 51504,'Lot stock posting requires the owning posting transaction and lock.',1;
    SELECT d.* INTO #TrackedStockDelta FROM #StockDelta d
    JOIN dbo.ProductLotSettings p ON p.ProductId=d.ProductId AND p.TrackingEnabled=1;
    IF NOT EXISTS(SELECT 1 FROM #TrackedStockDelta) RETURN;
    IF @DocumentType<>'IMPORT'
        THROW 51505,'This tracked posting path is not integrated yet; activation remains prohibited.',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.StockPostings WHERE PostingId=@PostingId AND ImportId=@DocumentId AND ImportCheckId=@ImportCheckId)
        OR EXISTS(SELECT 1 FROM dbo.ImportLotPostings WHERE PostingId=@PostingId OR ImportId=@DocumentId)
        THROW 51506,'Lot posting context is invalid or already materialized.',1;
    DECLARE @draft uniqueidentifier,@check int,@warehouse int,@count int;
    SELECT TOP(1) @draft=RequestId,@check=ImportCheckId,@warehouse=WarehouseId,@count=LineCount
    FROM dbo.LotReceiptDrafts WHERE ImportId=@DocumentId ORDER BY Revision DESC;
    IF @draft IS NULL OR @check<>@ImportCheckId
        OR @count<>(SELECT COUNT(*) FROM dbo.LotReceiptDraftLines WHERE RequestId=@draft)
        OR @check<>(SELECT MAX(ImportCheckId) FROM dbo.ImportChecks WHERE ImportId=@DocumentId)
        OR NOT EXISTS(SELECT 1 FROM dbo.ImportReceipts WHERE ImportId=@DocumentId AND WarehouseId=@warehouse AND Status='CHECKING')
        THROW 51507,'A complete current receipt lot draft and inspection are required.',1;

    SELECT a.* INTO #ReceiptLotInput FROM dbo.LotReceiptDraftLines a
    JOIN dbo.ProductLotSettings p ON p.ProductId=a.ProductId AND p.TrackingEnabled=1
    WHERE a.RequestId=@draft;
    IF EXISTS(
        SELECT 1 FROM dbo.ImportDetails d
        JOIN dbo.ProductLotSettings p ON p.ProductId=d.ProductId AND p.TrackingEnabled=1
        LEFT JOIN dbo.ImportCheckDetails c ON c.ImportId=d.ImportId AND c.ImportDetailId=d.ImportDetailId AND c.ImportCheckId=@ImportCheckId
        OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(a.GoodQuantity)) AS Good,CONVERT(decimal(28,2),SUM(a.BadQuantity)) AS Bad FROM #ReceiptLotInput a
            WHERE a.ImportDetailId=d.ImportDetailId AND a.ProductId=d.ProductId) q
        WHERE d.ImportId=@DocumentId AND (c.ImportCheckDetailId IS NULL OR q.Good IS NULL
            OR q.Good<>c.GoodQuantity OR q.Bad<>c.BadQuantity OR q.Good+q.Bad<>d.Quantity)
    ) OR EXISTS(
        SELECT 1 FROM #ReceiptLotInput a
        LEFT JOIN dbo.ImportDetails d ON d.ImportId=@DocumentId AND d.ImportDetailId=a.ImportDetailId AND d.ProductId=a.ProductId
        LEFT JOIN dbo.PurchaseOrderDetails o ON o.PurchaseOrderId=d.PurchaseOrderId AND o.OrderDetailId=d.OrderDetailId AND o.ProductId=d.ProductId
        LEFT JOIN dbo.ImportCheckDetails c ON c.ImportId=d.ImportId AND c.ImportDetailId=d.ImportDetailId AND c.ImportCheckId=@ImportCheckId
        LEFT JOIN dbo.WarehouseLocations g ON g.LocationId=a.GoodLocationId AND g.WarehouseId=a.WarehouseId
        LEFT JOIN dbo.WarehouseLocations b ON b.LocationId=a.QuarantineLocationId AND b.WarehouseId=a.WarehouseId
        JOIN dbo.ProductLotSettings p ON p.ProductId=a.ProductId
        WHERE d.ImportDetailId IS NULL OR o.OrderDetailId IS NULL OR c.ImportCheckDetailId IS NULL
            OR a.ImportId<>@DocumentId OR a.WarehouseId<>@warehouse OR d.WarehouseId<>a.WarehouseId
            OR a.GoodLocationId<>d.LocationId OR a.ApprovedUnitPrice<>o.UnitPrice OR d.UnitCost<>o.UnitPrice
            OR a.UnitFactor<>ISNULL(o.UnitFactor,1) OR g.LocationId IS NULL OR g.IsActive=0 OR g.IsQuarantine=1
            OR (a.BadQuantity>0 AND (b.LocationId IS NULL OR b.IsActive=0 OR b.IsQuarantine=0
                OR c.QuarantineLocationId IS NULL OR a.QuarantineLocationId<>c.QuarantineLocationId))
            OR (p.ExpiryRequired=1 AND a.ExpiryDate IS NULL)
    ) THROW 51508,'Lot draft no longer matches source, quality, location, unit or approved price.',1;

    -- All affected warehouse/SKUs must reconcile BEFORE this posting, including other locations.
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta t WHERE NOT EXISTS(
        SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=t.WarehouseId AND r.ProductId=t.ProductId))
        OR EXISTS(
            SELECT 1 FROM dbo.Stock s
            JOIN (SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta) t ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
            LEFT JOIN #TrackedStockDelta d ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId
            OUTER APPLY(SELECT SUM(b.Quantity) AS Quantity FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
                WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId) q
            WHERE ISNULL(q.Quantity,0)<>s.Quantity+ISNULL(d.OutQty,0)-ISNULL(d.InQty,0)
        ) THROW 51509,'Opening lot balances do not reconcile with aggregate stock before receipt.',1;

    -- SQL collation may identify two strings as one code even when C# does not.
    IF EXISTS(SELECT 1 FROM #ReceiptLotInput a JOIN #ReceiptLotInput b ON b.ProductId=a.ProductId AND b.LotCode=a.LotCode
        WHERE CONVERT(varbinary(160),a.LotCode)<>CONVERT(varbinary(160),b.LotCode)
            OR ISNULL(CONVERT(char(10),a.ManufactureDate,23),'')<>ISNULL(CONVERT(char(10),b.ManufactureDate,23),'')
            OR ISNULL(CONVERT(char(10),a.ExpiryDate,23),'')<>ISNULL(CONVERT(char(10),b.ExpiryDate,23),''))
        OR EXISTS(SELECT 1 FROM #ReceiptLotInput a JOIN dbo.InventoryLots l ON l.ProductId=a.ProductId AND l.LotCode=a.LotCode
            WHERE l.IsVerified=0 OR CONVERT(varbinary(160),l.LotCode)<>CONVERT(varbinary(160),a.LotCode)
                OR ISNULL(CONVERT(char(10),a.ManufactureDate,23),'')<>ISNULL(CONVERT(char(10),l.ManufactureDate,23),'')
                OR ISNULL(CONVERT(char(10),a.ExpiryDate,23),'')<>ISNULL(CONVERT(char(10),l.ExpiryDate,23),'')
                OR (a.ExistingLotId IS NOT NULL AND a.ExistingLotId<>l.LotId))
        OR EXISTS(SELECT 1 FROM #ReceiptLotInput a WHERE a.ExistingLotId IS NOT NULL AND NOT EXISTS(
            SELECT 1 FROM dbo.InventoryLots l WHERE l.LotId=a.ExistingLotId AND l.ProductId=a.ProductId AND l.LotCode=a.LotCode))
        THROW 51510,'Lot identity or manufacture/expiry metadata changed.',1;
    INSERT dbo.InventoryLots(ProductId,LotCode,ManufactureDate,ExpiryDate,IsVerified)
    SELECT DISTINCT a.ProductId,a.LotCode,a.ManufactureDate,a.ExpiryDate,1 FROM #ReceiptLotInput a
    WHERE NOT EXISTS(SELECT 1 FROM dbo.InventoryLots l WHERE l.ProductId=a.ProductId AND l.LotCode=a.LotCode);
    INSERT dbo.ImportLotPostings(PostingId,ImportId,WarehouseId,DraftRequestId) VALUES(@PostingId,@DocumentId,@warehouse,@draft);
    INSERT dbo.ImportLotPostingLines(PostingId,ImportId,WarehouseId,ImportDetailId,ProductId,LotId,
        GoodLocationId,QuarantineLocationId,GoodQuantity,BadQuantity)
    SELECT @PostingId,@DocumentId,a.WarehouseId,a.ImportDetailId,a.ProductId,l.LotId,
        a.GoodLocationId,a.QuarantineLocationId,a.GoodQuantity,a.BadQuantity
    FROM #ReceiptLotInput a JOIN dbo.InventoryLots l ON l.ProductId=a.ProductId AND l.LotCode=a.LotCode;
    -- Bound SUM before addition to an existing decimal(18,2) lot balance; an
    -- unbounded decimal(38,2) operand can reduce the expression to scale 1.
    SELECT WarehouseId,LocationId,ProductId,LotId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity INTO #LotIncoming
    FROM (
        SELECT WarehouseId,GoodLocationId AS LocationId,ProductId,LotId,GoodQuantity AS Quantity FROM dbo.ImportLotPostingLines
            WHERE PostingId=@PostingId AND GoodQuantity>0
        UNION ALL
        SELECT WarehouseId,QuarantineLocationId,ProductId,LotId,BadQuantity FROM dbo.ImportLotPostingLines
            WHERE PostingId=@PostingId AND BadQuantity>0
    ) q GROUP BY WarehouseId,LocationId,ProductId,LotId;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta d FULL JOIN(
        SELECT WarehouseId,LocationId,ProductId,SUM(Quantity) AS Quantity FROM #LotIncoming GROUP BY WarehouseId,LocationId,ProductId
    ) q ON q.WarehouseId=d.WarehouseId AND q.LocationId=d.LocationId AND q.ProductId=d.ProductId
    WHERE d.ProductId IS NULL OR q.ProductId IS NULL OR d.OutQty<>0 OR d.InQty<>q.Quantity)
        THROW 51511,'Lot movements do not match aggregate receipt movements.',1;
    UPDATE b SET Quantity=b.Quantity+q.Quantity FROM dbo.StockLotBalances b
    JOIN #LotIncoming q ON q.WarehouseId=b.WarehouseId AND q.LocationId=b.LocationId AND q.ProductId=b.ProductId AND q.LotId=b.LotId;
    INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
    SELECT q.WarehouseId,q.LocationId,q.ProductId,q.LotId,q.Quantity FROM #LotIncoming q
    WHERE NOT EXISTS(SELECT 1 FROM dbo.StockLotBalances b WHERE b.WarehouseId=q.WarehouseId AND b.LocationId=q.LocationId AND b.ProductId=q.ProductId AND b.LotId=q.LotId);
    IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta) t
        ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.StockLotBalances b
            WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId) q
        WHERE s.Quantity<>ISNULL(q.Quantity,0))
        THROW 51512,'Lot and aggregate stock reconciliation failed after receipt.',1;
END;
GO
CREATE OR ALTER VIEW dbo.LotStockHistory AS
    SELECT l.PostingId,'IMPORT_GOOD' AS ChangeType,l.ImportDetailId AS DetailId,l.ImportId,l.WarehouseId,
        l.GoodLocationId AS LocationId,l.ProductId,l.LotId,l.GoodQuantity AS QuantityChange,p.PostedBy AS ChangedBy,p.PostedAt AS ChangedAt
    FROM dbo.ImportLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId WHERE l.GoodQuantity>0
    UNION ALL
    SELECT l.PostingId,'IMPORT_BAD',l.ImportDetailId,l.ImportId,l.WarehouseId,
        l.QuarantineLocationId,l.ProductId,l.LotId,l.BadQuantity,p.PostedBy,p.PostedAt
    FROM dbo.ImportLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId WHERE l.BadQuantity>0;
GO
-- Preserve the existing procedure body and all earlier paths. Fail closed on missing,
-- repeated or altered anchors instead of replacing it with a reconstructed procedure.
DECLARE @originalDefinition nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument'));
DECLARE @definition nvarchar(max)=REPLACE(@originalDefinition,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @anchor nvarchar(max)=N'        IF @DocumentType = ''IMPORT'''+CHAR(10)
    +N'            UPDATE dbo.ImportReceipts SET Status = ''COMPLETED'' WHERE ImportId = @DocumentId;';
DECLARE @hook nvarchar(max)=N'        -- LOT-HOOK-015: same transaction, after aggregate balances and before status/COMMIT.'+CHAR(10)
    +N'        EXEC dbo.ApplyLotStockPosting @PostingId,@DocumentType,@DocumentId,@ImportCheckId;'+CHAR(10)+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1
    THROW 51513,'Posting procedure drift: unique completion anchor required.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='015')
BEGIN
    IF CHARINDEX(N'LOT-HOOK-015',@definition)>0
        THROW 51514,'Posting hook exists without its original module backup; inspect before retrying.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash)
        VALUES('015',@originalDefinition,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@originalDefinition)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='015'
    AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText)))
    THROW 51514,'Posting module backup failed integrity verification.',1;
IF CHARINDEX(N'LOT-HOOK-015',@definition)=0
    SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-HOOK-015',N'')))/LEN(N'LOT-HOOK-015')<>1
    OR (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
    THROW 51514,'Posting hook differs from the reviewed integration.',1;
DECLARE @start int=CHARINDEX(N'PROCEDURE',UPPER(@definition));
IF @start NOT BETWEEN 1 AND 40 THROW 51515,'Unexpected posting procedure declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));
EXEC sys.sp_executesql @definition;
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
    DENY INSERT,UPDATE,DELETE ON dbo.ImportLotPostings TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.ImportLotPostingLines TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.LotPostingModuleBackups TO warehouse_stock_operator;
    DENY EXECUTE ON dbo.ApplyLotStockPosting TO warehouse_stock_operator;
    GRANT SELECT ON dbo.LotStockHistory TO warehouse_stock_operator;
END;
COMMIT;
