-- Inactive, isolated integration work. Does NOT remove the activation CHECK.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 51800,'Fresh session on isolated lot database required.',1;
IF OBJECT_ID('dbo.LotExportDraftLines','U') IS NULL OR OBJECT_ID('dbo.ApplyLotStockPosting','P') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 51801,'Migrations through 017 and intact activation guard required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51802,'Cannot lock export posting installation.',1;
IF OBJECT_ID('dbo.ExportLotPostings','U') IS NULL
BEGIN
    CREATE TABLE dbo.ExportLotPostings(
        PostingId bigint NOT NULL PRIMARY KEY REFERENCES dbo.StockPostings(PostingId),
        ExportId int NOT NULL UNIQUE,
        WarehouseId int NOT NULL,
        DraftRequestId uniqueidentifier NOT NULL,
        CONSTRAINT UQ_ExportLotPostings_Context UNIQUE(PostingId,ExportId,WarehouseId),
        CONSTRAINT FK_ExportLotPostings_Draft FOREIGN KEY(DraftRequestId,ExportId,WarehouseId)
            REFERENCES dbo.LotExportDrafts(RequestId,ExportId,WarehouseId)
    );
    CREATE TABLE dbo.ExportLotPostingLines(
        PostingId bigint NOT NULL,
        ExportId int NOT NULL,
        WarehouseId int NOT NULL,
        ExportDetailId int NOT NULL,
        ProductId int NOT NULL,
        LotId int NOT NULL,
        LocationId int NOT NULL,
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
        SourceBalanceVersion binary(8) NOT NULL,
        CONSTRAINT PK_ExportLotPostingLines PRIMARY KEY(PostingId,ExportDetailId,LotId),
        CONSTRAINT FK_ExportLotPostingLines_Header FOREIGN KEY(PostingId,ExportId,WarehouseId)
            REFERENCES dbo.ExportLotPostings(PostingId,ExportId,WarehouseId),
        CONSTRAINT FK_ExportLotPostingLines_Source FOREIGN KEY(ExportId,ExportDetailId,ProductId)
            REFERENCES dbo.ExportDetails(ExportId,ExportDetailId,ProductId),
        CONSTRAINT FK_ExportLotPostingLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_ExportLotPostingLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
    );
END;
IF OBJECT_ID('dbo.ExportLotPostingLines','U') IS NULL THROW 51803,'Incomplete export lot posting schema.',1;
GO
CREATE OR ALTER PROCEDURE dbo.ApplyLotExportPosting @PostingId bigint,@ExportId int
AS
BEGIN
    SET NOCOUNT ON;
    IF XACT_STATE()<>1 OR @@TRANCOUNT=0 OR OBJECT_ID('tempdb..#TrackedStockDelta') IS NULL
        OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
        THROW 51804,'Export lots require the owning posting transaction and lock.',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.StockPostings WHERE PostingId=@PostingId AND ExportId=@ExportId)
        OR EXISTS(SELECT 1 FROM dbo.ExportLotPostings WHERE PostingId=@PostingId OR ExportId=@ExportId)
        THROW 51805,'Invalid or already materialized export lot context.',1;
    DECLARE @warehouse int,@order int,@draft uniqueidentifier,@count int,@policyVersion binary(8),@planned date,
        @timezone sysname,@inclusive bit,@openingAllowed bit,@today date,@now datetime2=SYSUTCDATETIME();
    SELECT @warehouse=WarehouseId,@order=SalesOrderId FROM dbo.ExportReceipts WHERE ExportId=@ExportId AND Status='APPROVED';
    SELECT TOP(1) @draft=RequestId,@count=LineCount,@policyVersion=PolicyVersion,@planned=PlannedWarehouseDate
    FROM dbo.LotExportDrafts WHERE ExportId=@ExportId ORDER BY Revision DESC;
    IF @warehouse IS NULL OR @order IS NULL OR @draft IS NULL
        OR NOT EXISTS(SELECT 1 FROM dbo.LotExportDrafts WHERE RequestId=@draft AND WarehouseId=@warehouse AND SalesOrderId=@order)
        OR @count<>(SELECT COUNT(*) FROM dbo.LotExportDraftLines WHERE RequestId=@draft)
        THROW 51807,'A complete current export draft is required.',1;
    SELECT @timezone=z.name,@inclusive=p.ExpiryDayInclusive,@openingAllowed=p.OpeningCohortFifoAllowed
    FROM dbo.WarehouseLotPolicies p WITH(UPDLOCK,HOLDLOCK) JOIN sys.time_zone_info z ON z.name=p.WindowsTimeZoneId
    WHERE p.WarehouseId=@warehouse AND p.PolicyApproved=1 AND p.Version=@policyVersion
        AND NULLIF(LTRIM(RTRIM(p.PolicyEvidence)),N'') IS NOT NULL;
    IF @timezone IS NULL THROW 51806,'Warehouse policy changed or is not approved/valid.',1;
    SET @today=CONVERT(date,@now AT TIME ZONE 'UTC' AT TIME ZONE @timezone);
    IF @planned<>@today THROW 51806,'Warehouse day changed; prepare a fresh export allocation.',1;
    SELECT a.* INTO #ExportLotInput FROM dbo.LotExportDraftLines a
    JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=a.ProductId AND cfg.TrackingEnabled=1 WHERE a.RequestId=@draft;
    IF EXISTS(SELECT 1 FROM dbo.ExportDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM #ExportLotInput a WHERE a.ExportDetailId=d.ExportDetailId AND a.ProductId=d.ProductId) q
        WHERE d.ExportId=@ExportId AND (q.Quantity IS NULL OR q.Quantity<>d.Quantity))
        OR EXISTS(SELECT 1 FROM #ExportLotInput a
            LEFT JOIN dbo.ExportDetails d ON d.ExportId=@ExportId AND d.ExportDetailId=a.ExportDetailId AND d.ProductId=a.ProductId
            LEFT JOIN dbo.SalesOrderDetails o ON o.SalesOrderDetailId=d.SalesOrderDetailId AND o.SalesOrderId=@order AND o.ProductId=d.ProductId
            LEFT JOIN dbo.SalesOrders s ON s.SalesOrderId=o.SalesOrderId
            WHERE d.ExportDetailId IS NULL OR o.SalesOrderDetailId IS NULL OR d.SalesOrderId<>@order
                OR a.WarehouseId<>@warehouse OR a.ExportId<>@ExportId OR d.WarehouseId<>@warehouse
                OR d.LocationId<>a.LocationId OR a.SalesOrderDetailId<>o.SalesOrderDetailId
                OR a.UnitFactor<>ISNULL(o.UnitFactor,1) OR a.ApprovedUnitPrice<>o.UnitPrice
                OR s.Status NOT IN('APPROVED','PREPARING') OR s.WarehouseId<>@warehouse
                OR s.CustomerId<>(SELECT CustomerId FROM dbo.ExportReceipts WHERE ExportId=@ExportId))
        THROW 51807,'Export source, warehouse, unit or approved price changed.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta WHERE WarehouseId<>@warehouse OR InQty<>0 OR OutQty<=0)
        THROW 51812,'Export aggregate movement is invalid.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta d WHERE NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=d.WarehouseId AND r.ProductId=d.ProductId))
        OR EXISTS(SELECT 1 FROM dbo.Stock s
            JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
            LEFT JOIN #TrackedStockDelta d ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId
            OUTER APPLY(SELECT SUM(b.Quantity) AS Quantity FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
                WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
            WHERE ISNULL(q.Quantity,0)<>s.Quantity+ISNULL(d.OutQty,0)-ISNULL(d.InQty,0))
        THROW 51809,'Lot and aggregate balances do not reconcile before export.',1;

    -- Read raw PRE-export lot balances: the availability view intentionally rejects
    -- the intermediate Stock/lot difference after aggregate writes in the caller.
    SELECT b.WarehouseId,b.LocationId,b.ProductId,b.LotId,b.Quantity,b.Version,
        l.ExpiryDate,age.ReceivedAt,cfg.ExpiryRequired INTO #EligibleExportLots
    FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
    JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t ON t.WarehouseId=b.WarehouseId AND t.ProductId=b.ProductId
    JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=b.ProductId AND cfg.TrackingEnabled=1
    JOIN dbo.InventoryLots l ON l.LotId=b.LotId AND l.ProductId=b.ProductId AND l.IsVerified=1
    JOIN dbo.Products p ON p.ProductId=b.ProductId AND p.IsActive=1
    JOIN dbo.Warehouses w ON w.WarehouseId=b.WarehouseId AND w.IsActive=1
    JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId AND loc.IsActive=1 AND loc.IsQuarantine=0
    JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
    WHERE b.Quantity>0 AND (age.HasOpeningCohort=0 OR @openingAllowed=1)
        AND ((l.ExpiryDate IS NULL AND cfg.ExpiryRequired=0) OR l.ExpiryDate>@today OR (@inclusive=1 AND l.ExpiryDate=@today));
    IF EXISTS(SELECT 1 FROM #ExportLotInput a LEFT JOIN #EligibleExportLots b
        ON b.WarehouseId=a.WarehouseId AND b.LocationId=a.LocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
        WHERE b.LotId IS NULL OR b.Version<>a.ExpectedBalanceVersion)
        OR EXISTS(SELECT 1 FROM #ExportLotInput a JOIN #EligibleExportLots b
            ON b.WarehouseId=a.WarehouseId AND b.LocationId=a.LocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId
            GROUP BY a.ProductId,a.LocationId,a.LotId,b.Quantity HAVING SUM(a.Quantity)>b.Quantity)
        THROW 51808,'Lot quantity/version, expiry or eligibility changed; reallocate.',1;
    SELECT WarehouseId,ProductId,CONVERT(decimal(28,2),SUM(OutQty)) AS Quantity INTO #ExportLotDemand
    FROM #TrackedStockDelta GROUP BY WarehouseId,ProductId;
    -- The existing StockPostings trigger has ALREADY consumed this receipt's holds.
    -- Protect ALL remaining holds, including the unspent portion of its own order.
    IF EXISTS(SELECT 1 FROM #ExportLotDemand d
        OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity FROM #EligibleExportLots b WHERE b.WarehouseId=d.WarehouseId AND b.ProductId=d.ProductId)eligible
        OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(r.Held)) AS Quantity FROM dbo.SalesReservations r
            JOIN dbo.SalesOrderDetails line ON line.SalesOrderDetailId=r.SalesOrderDetailId
            JOIN dbo.SalesOrders ord ON ord.SalesOrderId=line.SalesOrderId
            WHERE ord.WarehouseId=d.WarehouseId AND line.ProductId=d.ProductId)held
        WHERE ISNULL(eligible.Quantity,0)-d.Quantity<ISNULL(held.Quantity,0))
        THROW 51810,'Export would consume remaining protected reservations.',1;

    ;WITH ordered AS(
        SELECT b.*,CONVERT(decimal(28,2),SUM(b.Quantity) OVER(PARTITION BY b.WarehouseId,b.ProductId
            ORDER BY CASE WHEN b.ExpiryRequired=1 THEN b.ExpiryDate END,b.ReceivedAt,b.LotId,b.LocationId
            ROWS UNBOUNDED PRECEDING))-b.Quantity AS PriorQuantity FROM #EligibleExportLots b
    )
    SELECT b.WarehouseId,b.LocationId,b.ProductId,b.LotId,
        CONVERT(decimal(18,2),CASE WHEN d.Quantity<=b.PriorQuantity THEN 0
            WHEN d.Quantity>=b.PriorQuantity+b.Quantity THEN b.Quantity ELSE d.Quantity-b.PriorQuantity END) AS Quantity
    INTO #ExpectedExportLots FROM ordered b JOIN #ExportLotDemand d ON d.WarehouseId=b.WarehouseId AND d.ProductId=b.ProductId;
    SELECT WarehouseId,LocationId,ProductId,LotId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity INTO #ActualExportLots
    FROM #ExportLotInput GROUP BY WarehouseId,LocationId,ProductId,LotId;
    IF EXISTS(SELECT 1 FROM #ActualExportLots a FULL JOIN(SELECT * FROM #ExpectedExportLots WHERE Quantity>0)e
        ON e.WarehouseId=a.WarehouseId AND e.LocationId=a.LocationId AND e.ProductId=a.ProductId AND e.LotId=a.LotId
        WHERE a.LotId IS NULL OR e.LotId IS NULL OR a.Quantity<>e.Quantity)
        THROW 51811,'Current global FEFO/FIFO differs from the saved allocation.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta d FULL JOIN(
        SELECT WarehouseId,LocationId,ProductId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity FROM #ActualExportLots GROUP BY WarehouseId,LocationId,ProductId
    )a ON a.WarehouseId=d.WarehouseId AND a.LocationId=d.LocationId AND a.ProductId=d.ProductId
    WHERE a.ProductId IS NULL OR d.ProductId IS NULL OR a.Quantity<>d.OutQty)
        THROW 51812,'Lot export movements differ from aggregate movements.',1;
    INSERT dbo.ExportLotPostings(PostingId,ExportId,WarehouseId,DraftRequestId) VALUES(@PostingId,@ExportId,@warehouse,@draft);
    INSERT dbo.ExportLotPostingLines(PostingId,ExportId,WarehouseId,ExportDetailId,ProductId,LotId,LocationId,Quantity,SourceBalanceVersion)
    SELECT @PostingId,@ExportId,WarehouseId,ExportDetailId,ProductId,LotId,LocationId,Quantity,ExpectedBalanceVersion FROM #ExportLotInput;
    UPDATE b SET Quantity=b.Quantity-a.Quantity FROM dbo.StockLotBalances b JOIN #ActualExportLots a
        ON a.WarehouseId=b.WarehouseId AND a.LocationId=b.LocationId AND a.ProductId=b.ProductId AND a.LotId=b.LotId;
    IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t
        ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.StockLotBalances b
            WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
        WHERE s.Quantity<>ISNULL(q.Quantity,0))
        THROW 51813,'Lot and aggregate stock differ after export.',1;
END;
GO
-- Add the EXPORT branch to the existing 015 dispatcher; preserve its IMPORT body.
DECLARE @original nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'));
DECLARE @definition nvarchar(max)=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @anchor nvarchar(max)=N'    IF @DocumentType<>''IMPORT'''+CHAR(10)
    +N'        THROW 51505,''This tracked posting path is not integrated yet; activation remains prohibited.'',1;';
DECLARE @hook nvarchar(max)=N'    -- LOT-EXPORT-018'+CHAR(10)+N'    IF @DocumentType=''EXPORT'''+CHAR(10)
    +N'    BEGIN'+CHAR(10)+N'        EXEC dbo.ApplyLotExportPosting @PostingId,@DocumentId;'+CHAR(10)+N'        RETURN;'+CHAR(10)+N'    END;'+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1
    THROW 51820,'Dispatcher completion anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='018-DISPATCH')
BEGIN
    IF CHARINDEX(N'LOT-EXPORT-018',@definition)>0 THROW 51820,'Dispatcher lacks original backup.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash)
        VALUES('018-DISPATCH',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='018-DISPATCH'
    AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 51820,'Dispatcher backup integrity failed.',1;
IF CHARINDEX(N'LOT-EXPORT-018',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
    OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-EXPORT-018',N'')))/LEN(N'LOT-EXPORT-018')<>1 THROW 51820,'Dispatcher hook drift.',1;
DECLARE @start int=CHARINDEX(N'PROCEDURE',UPPER(@definition));
IF @start NOT BETWEEN 1 AND 40 THROW 51820,'Unexpected dispatcher declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition)); EXEC sys.sp_executesql @definition;
GO
DECLARE @oldView nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.LotStockHistory'));
DECLARE @view nvarchar(max)=REPLACE(@oldView,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @addition nvarchar(max)=CHAR(10)+N'    UNION ALL /* LOT-EXPORT-HISTORY-018 */'+CHAR(10)
    +N'    SELECT l.PostingId,''EXPORT'',l.ExportDetailId,CAST(NULL AS int),l.WarehouseId,l.LocationId,l.ProductId,l.LotId,-l.Quantity,p.PostedBy,p.PostedAt'+CHAR(10)
    +N'    FROM dbo.ExportLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId';
IF @view IS NULL THROW 51821,'Lot history view unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='018-HISTORY')
BEGIN
    IF CHARINDEX(N'LOT-EXPORT-HISTORY-018',@view)>0 THROW 51821,'History lacks original backup.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash)
        VALUES('018-HISTORY',@oldView,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@oldView)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='018-HISTORY'
    AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 51821,'History backup integrity failed.',1;
IF CHARINDEX(N'LOT-EXPORT-HISTORY-018',@view)=0
BEGIN
    SET @view=RTRIM(REPLACE(@view,CHAR(13)+CHAR(10),CHAR(10)));
    WHILE RIGHT(@view,1) IN(';',CHAR(10),CHAR(13),' ') SET @view=LEFT(@view,LEN(@view+N'#')-2);
    SET @view=@view+@addition+N';';
END
ELSE IF (LEN(@view)-LEN(REPLACE(@view,N'LOT-EXPORT-HISTORY-018',N'')))/LEN(N'LOT-EXPORT-HISTORY-018')<>1
    OR CHARINDEX(@addition+N';',@view)=0
    THROW 51821,'Lot history export branch duplicated.',1;
DECLARE @start int=CHARINDEX(N'VIEW',UPPER(@view));
IF @start NOT BETWEEN 1 AND 40 THROW 51821,'Unexpected history declaration.',1;
SET @view=N'ALTER '+SUBSTRING(@view,@start,LEN(@view)); EXEC sys.sp_executesql @view;
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
    DENY INSERT,UPDATE,DELETE ON dbo.ExportLotPostings TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.ExportLotPostingLines TO warehouse_stock_operator;
    DENY EXECUTE ON dbo.ApplyLotExportPosting TO warehouse_stock_operator;
END;
COMMIT;
