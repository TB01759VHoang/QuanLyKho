-- Customer returns only. Isolated, inactive integration; activation CHECK remains.
SET NOCOUNT ON;SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 51900,'Fresh session on isolated lot database required.',1;
IF OBJECT_ID('dbo.ExportLotPostingLines','U') IS NULL OR OBJECT_ID('dbo.ApplyLotExportPosting','P') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 51901,'Migrations through 018 and intact activation guard required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51902,'Cannot lock customer lot return installation.',1;
IF OBJECT_ID('dbo.SalesReturnLotDrafts','U') IS NULL
BEGIN
    CREATE TABLE dbo.SalesReturnLotDrafts(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY,
        SalesReturnId int NOT NULL,WarehouseId int NOT NULL,SourceExportId int NOT NULL,
        Revision int NOT NULL CHECK(Revision>0),ExpectedRevision int NOT NULL CHECK(ExpectedRevision>=0),
        EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),SourceVersion char(64) NOT NULL,RequestHash char(64) NOT NULL,
        LineCount int NOT NULL CHECK(LineCount BETWEEN 1 AND 500),CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_SalesReturnLotDrafts_Revision CHECK(Revision=ExpectedRevision+1),
        CONSTRAINT UQ_SalesReturnLotDrafts_Revision UNIQUE(SalesReturnId,Revision),
        CONSTRAINT UQ_SalesReturnLotDrafts_Context UNIQUE(RequestId,SalesReturnId,WarehouseId,SourceExportId),
        CONSTRAINT FK_SalesReturnLotDrafts_Return FOREIGN KEY(SalesReturnId,WarehouseId,SourceExportId)
            REFERENCES dbo.SalesReturns(SalesReturnId,WarehouseId,ExportId)
    );
    CREATE TABLE dbo.SalesReturnLotDraftLines(
        RequestId uniqueidentifier NOT NULL,SalesReturnId int NOT NULL,WarehouseId int NOT NULL,SourceExportId int NOT NULL,
        ReturnDetailId int NOT NULL,ProductId int NOT NULL,LotId int NOT NULL,
        SourcePostingId bigint NOT NULL,SourceExportDetailId int NOT NULL,LocationId int NOT NULL,
        Condition varchar(20) NOT NULL CHECK(Condition IN('GOOD','DAMAGED')),
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
        CONSTRAINT PK_SalesReturnLotDraftLines PRIMARY KEY(RequestId,ReturnDetailId,SourcePostingId,LotId),
        CONSTRAINT FK_SalesReturnLotDraftLines_Header FOREIGN KEY(RequestId,SalesReturnId,WarehouseId,SourceExportId)
            REFERENCES dbo.SalesReturnLotDrafts(RequestId,SalesReturnId,WarehouseId,SourceExportId),
        CONSTRAINT FK_SalesReturnLotDraftLines_Origin FOREIGN KEY(SourcePostingId,SourceExportDetailId,LotId)
            REFERENCES dbo.ExportLotPostingLines(PostingId,ExportDetailId,LotId),
        CONSTRAINT FK_SalesReturnLotDraftLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_SalesReturnLotDraftLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
    );
    CREATE TABLE dbo.SalesReturnLotPostings(
        PostingId bigint NOT NULL PRIMARY KEY REFERENCES dbo.StockPostings(PostingId),SalesReturnId int NOT NULL UNIQUE,
        WarehouseId int NOT NULL,SourceExportId int NOT NULL,DraftRequestId uniqueidentifier NOT NULL,
        CONSTRAINT UQ_SalesReturnLotPostings_Context UNIQUE(PostingId,SalesReturnId,WarehouseId,SourceExportId),
        CONSTRAINT FK_SalesReturnLotPostings_Draft FOREIGN KEY(DraftRequestId,SalesReturnId,WarehouseId,SourceExportId)
            REFERENCES dbo.SalesReturnLotDrafts(RequestId,SalesReturnId,WarehouseId,SourceExportId)
    );
    CREATE TABLE dbo.SalesReturnLotPostingLines(
        PostingId bigint NOT NULL,SalesReturnId int NOT NULL,WarehouseId int NOT NULL,SourceExportId int NOT NULL,
        ReturnDetailId int NOT NULL REFERENCES dbo.ReturnDetails(ReturnDetailId),ProductId int NOT NULL,LotId int NOT NULL,
        SourcePostingId bigint NOT NULL,SourceExportDetailId int NOT NULL,LocationId int NOT NULL,
        Condition varchar(20) NOT NULL CHECK(Condition IN('GOOD','DAMAGED')),Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
        CONSTRAINT PK_SalesReturnLotPostingLines PRIMARY KEY(PostingId,ReturnDetailId,SourcePostingId,LotId),
        CONSTRAINT FK_SalesReturnLotPostingLines_Header FOREIGN KEY(PostingId,SalesReturnId,WarehouseId,SourceExportId)
            REFERENCES dbo.SalesReturnLotPostings(PostingId,SalesReturnId,WarehouseId,SourceExportId),
        CONSTRAINT FK_SalesReturnLotPostingLines_Origin FOREIGN KEY(SourcePostingId,SourceExportDetailId,LotId)
            REFERENCES dbo.ExportLotPostingLines(PostingId,ExportDetailId,LotId),
        CONSTRAINT FK_SalesReturnLotPostingLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_SalesReturnLotPostingLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
    );
END;
IF OBJECT_ID('dbo.SalesReturnLotDraftLines','U') IS NULL OR OBJECT_ID('dbo.SalesReturnLotPostings','U') IS NULL OR OBJECT_ID('dbo.SalesReturnLotPostingLines','U') IS NULL
    THROW 51903,'Incomplete customer lot return schema; inspect before retrying.',1;
GO
CREATE OR ALTER PROCEDURE dbo.ApplyLotCustomerReturn @PostingId bigint,@SalesReturnId int
AS
BEGIN
    SET NOCOUNT ON;
    IF XACT_STATE()<>1 OR @@TRANCOUNT=0 OR OBJECT_ID('tempdb..#TrackedStockDelta') IS NULL
        OR ISNULL(APPLOCK_MODE('public',N'dbo.PostStockDocument','Transaction'),'NoLock')<>'Exclusive'
        THROW 51904,'Customer lot returns require the owning posting transaction and lock.',1;
    IF NOT EXISTS(SELECT 1 FROM dbo.StockPostings WHERE PostingId=@PostingId AND SalesReturnId=@SalesReturnId)
        OR EXISTS(SELECT 1 FROM dbo.SalesReturnLotPostings WHERE PostingId=@PostingId OR SalesReturnId=@SalesReturnId)
        THROW 51905,'Customer return posting context invalid or already materialized.',1;
    DECLARE @warehouse int,@export int,@draft uniqueidentifier,@count int;
    SELECT @warehouse=WarehouseId,@export=ExportId FROM dbo.SalesReturns WHERE SalesReturnId=@SalesReturnId AND Status='APPROVED';
    SELECT TOP(1) @draft=RequestId,@count=LineCount FROM dbo.SalesReturnLotDrafts WHERE SalesReturnId=@SalesReturnId ORDER BY Revision DESC;
    IF @warehouse IS NULL OR @export IS NULL OR @draft IS NULL
        OR NOT EXISTS(SELECT 1 FROM dbo.SalesReturnLotDrafts WHERE RequestId=@draft AND WarehouseId=@warehouse AND SourceExportId=@export)
        OR @count<>(SELECT COUNT(*) FROM dbo.SalesReturnLotDraftLines WHERE RequestId=@draft)
        THROW 51906,'Complete current customer lot return allocation required.',1;
    SELECT a.* INTO #CustomerReturnLots FROM dbo.SalesReturnLotDraftLines a
    JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=a.ProductId AND cfg.TrackingEnabled=1 WHERE a.RequestId=@draft;
    IF EXISTS(SELECT 1 FROM dbo.ReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM #CustomerReturnLots a WHERE a.ReturnDetailId=d.ReturnDetailId AND a.ProductId=d.ProductId)q
        WHERE d.SalesReturnId=@SalesReturnId AND (q.Quantity IS NULL OR q.Quantity<>d.Quantity))
        OR EXISTS(SELECT 1 FROM #CustomerReturnLots a
            LEFT JOIN dbo.ReturnDetails d ON d.SalesReturnId=@SalesReturnId AND d.ReturnDetailId=a.ReturnDetailId AND d.ProductId=a.ProductId
            LEFT JOIN dbo.ExportLotPostingLines origin ON origin.PostingId=a.SourcePostingId AND origin.ExportDetailId=a.SourceExportDetailId AND origin.LotId=a.LotId
            LEFT JOIN dbo.StockPostings p ON p.PostingId=origin.PostingId
            LEFT JOIN dbo.WarehouseLocations loc ON loc.LocationId=a.LocationId AND loc.WarehouseId=a.WarehouseId
            LEFT JOIN dbo.InventoryLots l ON l.LotId=a.LotId AND l.ProductId=a.ProductId
            WHERE d.ReturnDetailId IS NULL OR origin.PostingId IS NULL OR p.ExportId IS NULL OR p.ExportId<>@export OR origin.ExportId<>@export
                OR origin.ProductId<>a.ProductId OR origin.WarehouseId<>@warehouse OR d.ExportId<>@export
                OR d.ExportDetailId<>a.SourceExportDetailId OR a.SourceExportId<>@export
                OR a.SalesReturnId<>@SalesReturnId OR a.WarehouseId<>@warehouse OR d.WarehouseId<>@warehouse
                OR d.LocationId<>a.LocationId OR loc.LocationId IS NULL OR loc.IsActive=0 OR l.LotId IS NULL OR l.IsVerified=0
                OR d.Condition<>a.Condition OR d.Condition NOT IN('GOOD','DAMAGED') OR (d.Condition='DAMAGED' AND loc.IsQuarantine=0))
        THROW 51907,'Customer return must use the original exported lot, source line and valid local destination.',1;
    -- A legacy posted return without per-lot provenance must be reconciled, never
    -- silently treated as zero usage of every original lot.
    IF EXISTS(SELECT 1 FROM dbo.ReturnDetails old JOIN dbo.StockPostings p ON p.SalesReturnId=old.SalesReturnId
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.SalesReturnLotPostingLines frozen
            WHERE frozen.PostingId=p.PostingId AND frozen.ReturnDetailId=old.ReturnDetailId
                AND frozen.SalesReturnId=old.SalesReturnId AND frozen.WarehouseId=old.WarehouseId
                AND frozen.SourceExportId=old.ExportId AND frozen.SourceExportDetailId=old.ExportDetailId
                AND frozen.ProductId=old.ProductId AND frozen.LocationId=old.LocationId AND frozen.Condition=old.Condition)q
        WHERE p.PostingId<>@PostingId AND ISNULL(q.Quantity,0)<>old.Quantity
            AND (EXISTS(SELECT 1 FROM #CustomerReturnLots a WHERE a.SourceExportDetailId=old.ExportDetailId)
                OR EXISTS(SELECT 1 FROM dbo.SalesReturnLotPostingLines frozen JOIN #CustomerReturnLots a ON a.SourceExportDetailId=frozen.SourceExportDetailId
                    WHERE frozen.PostingId=p.PostingId AND frozen.ReturnDetailId=old.ReturnDetailId)))
        OR EXISTS(SELECT 1 FROM(
            SELECT SourcePostingId,SourceExportDetailId,LotId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity
            FROM #CustomerReturnLots GROUP BY SourcePostingId,SourceExportDetailId,LotId
        )a JOIN dbo.ExportLotPostingLines origin ON origin.PostingId=a.SourcePostingId AND origin.ExportDetailId=a.SourceExportDetailId AND origin.LotId=a.LotId
        OUTER APPLY(SELECT CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity FROM dbo.SalesReturnLotPostingLines prior
            WHERE prior.SourcePostingId=a.SourcePostingId AND prior.SourceExportDetailId=a.SourceExportDetailId AND prior.LotId=a.LotId)q
        WHERE a.Quantity+ISNULL(q.Quantity,0)>origin.Quantity)
        THROW 51908,'Return exceeds the remaining original lot quantity or legacy return provenance is incomplete.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta WHERE WarehouseId<>@warehouse OR OutQty<>0 OR InQty<=0)
        THROW 51910,'Customer return aggregate movement invalid.',1;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta d WHERE NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=d.WarehouseId AND r.ProductId=d.ProductId))
        OR EXISTS(SELECT 1 FROM dbo.Stock s JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t
            ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
            LEFT JOIN #TrackedStockDelta d ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
                WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
            WHERE ISNULL(q.Quantity,0)<>s.Quantity+ISNULL(d.OutQty,0)-ISNULL(d.InQty,0))
        THROW 51909,'Lot and aggregate balances do not reconcile before customer return.',1;
    SELECT WarehouseId,LocationId,ProductId,LotId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity INTO #CustomerLotIncoming
    FROM #CustomerReturnLots GROUP BY WarehouseId,LocationId,ProductId,LotId;
    IF EXISTS(SELECT 1 FROM #TrackedStockDelta d FULL JOIN(
        SELECT WarehouseId,LocationId,ProductId,CONVERT(decimal(28,2),SUM(Quantity)) AS Quantity FROM #CustomerLotIncoming GROUP BY WarehouseId,LocationId,ProductId
    )a ON a.WarehouseId=d.WarehouseId AND a.LocationId=d.LocationId AND a.ProductId=d.ProductId
    WHERE d.ProductId IS NULL OR a.ProductId IS NULL OR d.InQty<>a.Quantity)
        THROW 51910,'Customer lot returns differ from aggregate movements.',1;
    INSERT dbo.SalesReturnLotPostings(PostingId,SalesReturnId,WarehouseId,SourceExportId,DraftRequestId)
        VALUES(@PostingId,@SalesReturnId,@warehouse,@export,@draft);
    INSERT dbo.SalesReturnLotPostingLines(PostingId,SalesReturnId,WarehouseId,SourceExportId,ReturnDetailId,ProductId,LotId,SourcePostingId,SourceExportDetailId,LocationId,Condition,Quantity)
    SELECT @PostingId,@SalesReturnId,WarehouseId,SourceExportId,ReturnDetailId,ProductId,LotId,SourcePostingId,SourceExportDetailId,LocationId,Condition,Quantity FROM #CustomerReturnLots;
    UPDATE b SET Quantity=b.Quantity+a.Quantity FROM dbo.StockLotBalances b JOIN #CustomerLotIncoming a
        ON a.WarehouseId=b.WarehouseId AND a.LocationId=b.LocationId AND a.ProductId=b.ProductId AND a.LotId=b.LotId;
    INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
    SELECT a.WarehouseId,a.LocationId,a.ProductId,a.LotId,a.Quantity FROM #CustomerLotIncoming a WHERE NOT EXISTS(
        SELECT 1 FROM dbo.StockLotBalances b WHERE b.WarehouseId=a.WarehouseId AND b.LocationId=a.LocationId AND b.ProductId=a.ProductId AND b.LotId=a.LotId);
    IF EXISTS(SELECT 1 FROM dbo.Stock s JOIN(SELECT DISTINCT WarehouseId,ProductId FROM #TrackedStockDelta)t ON t.WarehouseId=s.WarehouseId AND t.ProductId=s.ProductId
        OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
        WHERE s.Quantity<>ISNULL(q.Quantity,0)) THROW 51911,'Lot and aggregate balances differ after customer return.',1;
END;
GO
DECLARE @original nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting'));
DECLARE @definition nvarchar(max)=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @anchor nvarchar(max)=N'    IF @DocumentType<>''IMPORT'''+CHAR(10)+N'        THROW 51505,''This tracked posting path is not integrated yet; activation remains prohibited.'',1;';
DECLARE @hook nvarchar(max)=N'    -- LOT-CUSTOMER-RETURN-019'+CHAR(10)+N'    IF @DocumentType=''SALES_RETURN'''+CHAR(10)+N'    BEGIN'+CHAR(10)
    +N'        EXEC dbo.ApplyLotCustomerReturn @PostingId,@DocumentId;'+CHAR(10)+N'        RETURN;'+CHAR(10)+N'    END;'+CHAR(10);
IF @definition IS NULL OR (LEN(@definition)-LEN(REPLACE(@definition,@anchor,N'')))/LEN(@anchor)<>1 THROW 51920,'Dispatcher anchor drift.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='019-DISPATCH')
BEGIN
    IF CHARINDEX(N'LOT-CUSTOMER-RETURN-019',@definition)>0 THROW 51920,'Dispatcher backup missing.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('019-DISPATCH',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='019-DISPATCH' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 51920,'Dispatcher backup integrity failed.',1;
IF CHARINDEX(N'LOT-CUSTOMER-RETURN-019',@definition)=0 SET @definition=REPLACE(@definition,@anchor,@hook+@anchor);
ELSE IF (LEN(@definition)-LEN(REPLACE(@definition,@hook+@anchor,N'')))/LEN(@hook+@anchor)<>1
    OR (LEN(@definition)-LEN(REPLACE(@definition,N'LOT-CUSTOMER-RETURN-019',N'')))/LEN(N'LOT-CUSTOMER-RETURN-019')<>1 THROW 51920,'Customer return hook drift.',1;
DECLARE @start int=CHARINDEX(N'PROCEDURE',UPPER(@definition));IF @start NOT BETWEEN 1 AND 40 THROW 51920,'Unexpected dispatcher declaration.',1;
SET @definition=N'ALTER '+SUBSTRING(@definition,@start,LEN(@definition));EXEC sys.sp_executesql @definition;
GO
DECLARE @original nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.LotStockHistory'));
DECLARE @view nvarchar(max)=REPLACE(@original,CHAR(13)+CHAR(10),CHAR(10));
DECLARE @addition nvarchar(max)=CHAR(10)+N'    UNION ALL /* LOT-CUSTOMER-HISTORY-019 */'+CHAR(10)
    +N'    SELECT l.PostingId,''SALES_RETURN'',l.ReturnDetailId,CAST(NULL AS int),l.WarehouseId,l.LocationId,l.ProductId,l.LotId,l.Quantity,p.PostedBy,p.PostedAt'+CHAR(10)
    +N'    FROM dbo.SalesReturnLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId';
IF @view IS NULL THROW 51921,'Lot history unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='019-HISTORY')
BEGIN
    IF CHARINDEX(N'LOT-CUSTOMER-HISTORY-019',@view)>0 THROW 51921,'History backup missing.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash) VALUES('019-HISTORY',@original,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@original)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='019-HISTORY' AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText))) THROW 51921,'History backup integrity failed.',1;
IF CHARINDEX(N'LOT-CUSTOMER-HISTORY-019',@view)=0
BEGIN
    WHILE RIGHT(@view,1) IN(';',CHAR(10),CHAR(13),' ') SET @view=LEFT(@view,LEN(@view+N'#')-2);
    SET @view=@view+@addition+N';';
END
ELSE IF (LEN(@view)-LEN(REPLACE(@view,N'LOT-CUSTOMER-HISTORY-019',N'')))/LEN(N'LOT-CUSTOMER-HISTORY-019')<>1 OR CHARINDEX(@addition+N';',@view)=0 THROW 51921,'Customer history branch drift.',1;
DECLARE @start int=CHARINDEX(N'VIEW',UPPER(@view));IF @start NOT BETWEEN 1 AND 40 THROW 51921,'Unexpected history declaration.',1;
SET @view=N'ALTER '+SUBSTRING(@view,@start,LEN(@view));EXEC sys.sp_executesql @view;
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
    DENY INSERT,UPDATE,DELETE ON dbo.SalesReturnLotPostings TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.SalesReturnLotPostingLines TO warehouse_stock_operator;
    DENY EXECUTE ON dbo.ApplyLotCustomerReturn TO warehouse_stock_operator;
END;
COMMIT;
