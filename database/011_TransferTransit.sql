SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF OBJECT_ID('dbo.TransferReceipts','U') IS NULL
BEGIN
    CREATE TABLE dbo.TransferReceipts
    (
        TransferReceiptId int IDENTITY PRIMARY KEY,
        TransferId int NOT NULL REFERENCES dbo.StockTransfers(TransferId),
        Note nvarchar(250) NULL,
        CONSTRAINT UQ_TransferReceipts_Context UNIQUE(TransferReceiptId,TransferId)
    );
    CREATE INDEX IX_TransferReceipts_Transfer ON dbo.TransferReceipts(TransferId);
    ALTER TABLE dbo.StockTransferDetails ADD CONSTRAINT UQ_StockTransferDetails_ReceiptContext UNIQUE(TransferDetailId,TransferId);
    CREATE TABLE dbo.TransferReceiptDetails
    (
        TransferReceiptId int NOT NULL,
        TransferId int NOT NULL,
        TransferDetailId int NOT NULL,
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),
        LostQuantity decimal(18,2) NOT NULL CHECK(LostQuantity>=0),
        CONSTRAINT PK_TransferReceiptDetails PRIMARY KEY(TransferReceiptId,TransferDetailId),
        CONSTRAINT FK_TransferReceiptDetails_Receipt FOREIGN KEY(TransferReceiptId,TransferId)
            REFERENCES dbo.TransferReceipts(TransferReceiptId,TransferId),
        CONSTRAINT FK_TransferReceiptDetails_TransferLine FOREIGN KEY(TransferDetailId,TransferId)
            REFERENCES dbo.StockTransferDetails(TransferDetailId,TransferId),
        CONSTRAINT CK_TransferReceiptDetails_Quantity CHECK(Quantity+LostQuantity>0)
    );
    CREATE INDEX IX_TransferReceiptDetails_TransferLine ON dbo.TransferReceiptDetails(TransferDetailId) INCLUDE(Quantity,LostQuantity);
    ALTER TABLE dbo.StockPostings ADD TransferReceiptId int NULL REFERENCES dbo.TransferReceipts(TransferReceiptId),
        IsTransferDispatch bit NOT NULL CONSTRAINT DF_StockPostings_TransferDispatch DEFAULT(0);
    ALTER TABLE dbo.StockPostings DROP CONSTRAINT CK_StockPostings_OneDocument;
    DECLARE @oldCheck sysname=(
        SELECT name FROM sys.check_constraints
        WHERE parent_object_id=OBJECT_ID('dbo.StockTransfers') AND definition LIKE '%APPROVED%' AND definition LIKE '%CANCELLED%'
    );
    IF @oldCheck IS NOT NULL
    BEGIN
        DECLARE @dropCheck nvarchar(400)=N'ALTER TABLE dbo.StockTransfers DROP CONSTRAINT '+QUOTENAME(@oldCheck);
        EXEC sys.sp_executesql @dropCheck;
    END;
    ALTER TABLE dbo.StockTransfers ADD CONSTRAINT CK_StockTransfers_Status CHECK (Status IN ('NEW','APPROVED','IN_TRANSIT','COMPLETED','CANCELLED'));
END;
GO
IF OBJECT_ID('dbo.CK_StockPostings_OneDocument','C') IS NULL
BEGIN
    ALTER TABLE dbo.StockPostings ADD CONSTRAINT CK_StockPostings_OneDocument CHECK (
        (CASE WHEN ImportId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN ExportId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN TransferId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN TransferReceiptId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN AdjustmentId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN SalesReturnId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN PurchaseReturnId IS NULL THEN 0 ELSE 1 END) = 1
    );
    ALTER TABLE dbo.StockPostings ADD CONSTRAINT CK_StockPostings_TransferDispatch CHECK(IsTransferDispatch=0 OR TransferId IS NOT NULL);
    CREATE UNIQUE INDEX UX_StockPostings_TransferReceiptId ON dbo.StockPostings(TransferReceiptId) WHERE TransferReceiptId IS NOT NULL;
END;
GO
CREATE OR ALTER VIEW dbo.TransferLineProgress
AS
    SELECT l.TransferDetailId,l.TransferId,
           CONVERT(decimal(18,2),CASE WHEN p.IsTransferDispatch=0 THEN l.Quantity ELSE COALESCE(a.Quantity,0) END) AS Received,
           CONVERT(decimal(18,2),COALESCE(a.LostQuantity,0)) AS Lost,
           CONVERT(decimal(18,2),CASE WHEN p.IsTransferDispatch=1
               THEN l.Quantity-COALESCE(a.Quantity,0)-COALESCE(a.LostQuantity,0) ELSE 0 END) AS Pending
    FROM dbo.StockTransferDetails l
    LEFT JOIN dbo.StockPostings p ON p.TransferId=l.TransferId
    OUTER APPLY (
        SELECT SUM(r.Quantity) AS Quantity,SUM(r.LostQuantity) AS LostQuantity
        FROM dbo.TransferReceiptDetails r
        JOIN dbo.StockPostings posted ON posted.TransferReceiptId=r.TransferReceiptId
        WHERE r.TransferDetailId=l.TransferDetailId
    ) a;
GO
CREATE OR ALTER TRIGGER dbo.TR_StockTransfers_PostingGuard ON dbo.StockTransfers
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d WHERE d.Status='COMPLETED')
       OR EXISTS (
           SELECT 1 FROM deleted d LEFT JOIN inserted i ON i.TransferId=d.TransferId
           WHERE d.Status='IN_TRANSIT' AND (i.Status IS NULL OR i.Status<>'COMPLETED'
               OR i.FromWarehouseId<>d.FromWarehouseId OR i.ToWarehouseId<>d.ToWarehouseId
               OR i.TransferCode<>d.TransferCode OR i.CreatedBy<>d.CreatedBy OR i.TransferDate<>d.TransferDate)
       )
       OR EXISTS (
           SELECT 1 FROM inserted i LEFT JOIN dbo.StockPostings p ON p.TransferId=i.TransferId
           WHERE (i.Status='IN_TRANSIT' AND (p.PostingId IS NULL OR p.IsTransferDispatch=0))
              OR (i.Status='COMPLETED' AND (p.PostingId IS NULL OR EXISTS (
                  SELECT 1 FROM dbo.TransferLineProgress l WHERE l.TransferId=i.TransferId AND l.Pending>0)))
       )
        THROW 51200,'Transfer is posted and cannot be changed or closed without reconciliation.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_StockTransferDetails_PostingGuard ON dbo.StockTransferDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM (SELECT TransferId FROM inserted UNION SELECT TransferId FROM deleted) a
        JOIN dbo.StockTransfers h WITH (UPDLOCK,HOLDLOCK) ON h.TransferId=a.TransferId
        WHERE h.Status IN ('IN_TRANSIT','COMPLETED')
    )
        THROW 51201,'Dispatched transfer lines cannot be changed.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferReceiptDetails_PostingGuard ON dbo.TransferReceiptDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM (SELECT TransferReceiptId FROM inserted UNION SELECT TransferReceiptId FROM deleted) a
        JOIN dbo.StockPostings p ON p.TransferReceiptId=a.TransferReceiptId
    )
        THROW 51201,'Posted transfer receipt lines cannot be changed.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_TransferReceipts_PostingGuard ON dbo.TransferReceipts
AFTER UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (SELECT 1 FROM deleted d JOIN dbo.StockPostings p ON p.TransferReceiptId=d.TransferReceiptId)
        THROW 51200,'Posted transfer receipts cannot be changed.',1;
END;
GO
CREATE OR ALTER VIEW dbo.StockHistory
AS
    SELECT p.PostingId, 'IMPORT' AS ChangeType, l.ImportDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           a.GoodQuantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.ImportDetails AS l ON l.ImportId = p.ImportId
    JOIN dbo.ReceiptAllocations AS a ON a.ImportDetailId=l.ImportDetailId
    WHERE a.GoodQuantity>0
    UNION ALL
    SELECT p.PostingId, 'IMPORT_QUARANTINE', l.ImportDetailId, l.WarehouseId, a.QuarantineLocationId,
           l.ProductId, a.BadQuantity, p.PostedBy, p.PostedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.ImportDetails AS l ON l.ImportId=p.ImportId
    JOIN dbo.ReceiptAllocations AS a ON a.ImportDetailId=l.ImportDetailId
    WHERE a.BadQuantity>0
    UNION ALL
    SELECT p.PostingId, 'EXPORT' AS ChangeType, l.ExportDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           -l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.ExportDetails AS l ON l.ExportId = p.ExportId
    UNION ALL
    SELECT p.PostingId, 'TRANSFER_OUT' AS ChangeType, l.TransferDetailId AS DetailId,
           l.FromWarehouseId AS WarehouseId, l.FromLocationId AS LocationId, l.ProductId,
           -l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.StockTransferDetails AS l ON l.TransferId = p.TransferId
    UNION ALL
    SELECT p.PostingId, 'TRANSFER_IN' AS ChangeType, l.TransferDetailId AS DetailId,
           l.ToWarehouseId AS WarehouseId, l.ToLocationId AS LocationId, l.ProductId,
           l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.StockTransferDetails AS l ON l.TransferId = p.TransferId
    WHERE p.IsTransferDispatch=0
    UNION ALL
    SELECT p.PostingId,'TRANSFER_IN',d.TransferDetailId,l.ToWarehouseId,l.ToLocationId,l.ProductId,
           d.Quantity,p.PostedBy,p.PostedAt
    FROM dbo.StockPostings p
    JOIN dbo.TransferReceiptDetails d ON d.TransferReceiptId=p.TransferReceiptId
    JOIN dbo.StockTransferDetails l ON l.TransferDetailId=d.TransferDetailId
    WHERE d.Quantity>0
    UNION ALL
    SELECT p.PostingId, 'ADJUST' AS ChangeType, l.AdjustmentDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           l.QuantityChange AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.StockAdjustmentDetails AS l ON l.AdjustmentId = p.AdjustmentId
    UNION ALL
    SELECT p.PostingId, 'SALES_RETURN' AS ChangeType, l.ReturnDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.ReturnDetails AS l ON l.SalesReturnId = p.SalesReturnId
    UNION ALL
    SELECT p.PostingId, 'PURCHASE_RETURN' AS ChangeType, l.PurchaseReturnDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           -l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.PurchaseReturnDetails AS l ON l.PurchaseReturnId = p.PurchaseReturnId;;
GO
CREATE OR ALTER PROCEDURE dbo.PostStockDocument
    @RequestId UNIQUEIDENTIFIER,
    @DocumentType VARCHAR(20),
    @DocumentId INT,
    @EmployeeId INT,
    @TransferLines nvarchar(max)=NULL,
    @TransferNote nvarchar(250)=NULL,
    @MovementWarehouseId int=NULL
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0
        THROW 51100, 'Call PostStockDocument outside an existing transaction.', 1;
    SET IMPLICIT_TRANSACTIONS OFF;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;

    IF @RequestId IS NULL OR @DocumentId IS NULL OR @EmployeeId IS NULL OR @DocumentType IS NULL
        OR @DocumentType NOT IN ('IMPORT','EXPORT','TRANSFER','TRANSFER_SHIP','TRANSFER_RECEIVE','ADJUST','SALES_RETURN','PURCHASE_RETURN')
        THROW 51101, 'A request ID, valid document type, document ID and employee are required.', 1;

    DECLARE @PostingId BIGINT, @Status VARCHAR(20), @LockResult INT, @ImportCheckId INT, @TransferReceiptId INT;
    DECLARE @ExistingType VARCHAR(20), @ExistingId INT, @ExistingEmployee INT;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC @LockResult = sys.sp_getapplock
            @Resource = N'dbo.PostStockDocument', @LockMode = 'Exclusive',
            @LockOwner = 'Transaction', @LockTimeout = 15000;
        IF @LockResult < 0 THROW 51102, 'Posting lock unavailable. Retry with the same request ID.', 1;

        SELECT @PostingId = PostingId, @ExistingEmployee = PostedBy,
               @ExistingType = CASE
                   WHEN ImportId IS NOT NULL THEN 'IMPORT'
                   WHEN ExportId IS NOT NULL THEN 'EXPORT'
                   WHEN IsTransferDispatch=1 THEN 'TRANSFER_SHIP'
                   WHEN TransferId IS NOT NULL THEN 'TRANSFER'
                   WHEN TransferReceiptId IS NOT NULL THEN 'TRANSFER_RECEIVE'
                   WHEN AdjustmentId IS NOT NULL THEN 'ADJUST'
                   WHEN SalesReturnId IS NOT NULL THEN 'SALES_RETURN'
                   WHEN PurchaseReturnId IS NOT NULL THEN 'PURCHASE_RETURN'
               END,
               @ExistingId = COALESCE(ImportId, ExportId, TransferId, AdjustmentId, SalesReturnId, PurchaseReturnId,
                                      (SELECT TransferId FROM dbo.TransferReceipts WHERE TransferReceiptId=p.TransferReceiptId))
        FROM dbo.StockPostings p WHERE RequestId = @RequestId;

        IF @PostingId IS NOT NULL
        BEGIN
            IF @ExistingType <> @DocumentType OR @ExistingId <> @DocumentId OR @ExistingEmployee <> @EmployeeId
                THROW 51103, 'Request ID is already assigned to another posting.', 1;
            COMMIT;
            SELECT @PostingId AS PostingId, CAST(1 AS BIT) AS AlreadyPosted;
            RETURN;
        END;

        IF NOT EXISTS (SELECT 1 FROM dbo.Employees WHERE EmployeeId = @EmployeeId AND IsActive = 1)
            THROW 51104, 'Posting employee must be active.', 1;

        IF @DocumentType = 'IMPORT'
            SELECT @Status = Status FROM dbo.ImportReceipts WITH (UPDLOCK, HOLDLOCK) WHERE ImportId = @DocumentId;
        ELSE IF @DocumentType = 'EXPORT'
            SELECT @Status = Status FROM dbo.ExportReceipts WITH (UPDLOCK, HOLDLOCK) WHERE ExportId = @DocumentId;
        ELSE IF @DocumentType IN ('TRANSFER','TRANSFER_SHIP','TRANSFER_RECEIVE')
            SELECT @Status = Status FROM dbo.StockTransfers WITH (UPDLOCK, HOLDLOCK) WHERE TransferId = @DocumentId;
        ELSE IF @DocumentType = 'ADJUST'
            SELECT @Status = Status FROM dbo.StockAdjustments WITH (UPDLOCK, HOLDLOCK) WHERE AdjustmentId = @DocumentId;
        ELSE IF @DocumentType = 'SALES_RETURN'
            SELECT @Status = Status FROM dbo.SalesReturns WITH (UPDLOCK, HOLDLOCK) WHERE SalesReturnId = @DocumentId;
        ELSE IF @DocumentType = 'PURCHASE_RETURN'
            SELECT @Status = Status FROM dbo.PurchaseReturns WITH (UPDLOCK, HOLDLOCK) WHERE PurchaseReturnId = @DocumentId;
        IF @Status IS NULL OR (@DocumentType = 'IMPORT' AND @Status <> 'CHECKING')
            OR (@DocumentType = 'TRANSFER_RECEIVE' AND @Status <> 'IN_TRANSIT')
            OR (@DocumentType NOT IN ('IMPORT','TRANSFER_RECEIVE') AND @Status <> 'APPROVED')
            THROW 51105, 'Document does not exist or is not ready to post.', 1;

        IF @DocumentType IN ('TRANSFER_SHIP','TRANSFER_RECEIVE') AND NOT EXISTS (
            SELECT 1 FROM dbo.StockTransfers WHERE TransferId=@DocumentId AND
                (CASE WHEN @DocumentType='TRANSFER_SHIP' THEN FromWarehouseId ELSE ToWarehouseId END)=@MovementWarehouseId
        )
            THROW 51130,'Transfer warehouse changed before confirmation.',1;

        IF @DocumentType='TRANSFER' AND EXISTS (
            SELECT 1 FROM dbo.StockTransfers WHERE TransferId=@DocumentId AND FromWarehouseId<>ToWarehouseId
        )
            THROW 51127,'Transfers between warehouses require separate dispatch and receipt.',1;

        IF @DocumentType='TRANSFER' AND EXISTS (
            SELECT 1 FROM dbo.StockTransferDetails d
            JOIN dbo.WarehouseLocations l ON l.LocationId=d.FromLocationId
            JOIN dbo.WarehouseLocations q ON q.LocationId=d.ToLocationId
            WHERE d.TransferId=@DocumentId AND l.IsQuarantine=1 AND q.IsQuarantine=0
        )
            THROW 51107,'Goods in quarantine cannot be moved to saleable locations.',1;

        IF @DocumentType='TRANSFER_SHIP' AND EXISTS (
            SELECT 1 FROM dbo.StockTransferDetails d
            JOIN dbo.WarehouseLocations l ON l.LocationId=d.FromLocationId
            JOIN dbo.WarehouseLocations q ON q.LocationId=d.ToLocationId
            JOIN dbo.Warehouses w ON w.WarehouseId=d.ToWarehouseId
            WHERE d.TransferId=@DocumentId AND (l.IsQuarantine=1 OR q.IsQuarantine=1 OR q.IsActive=0 OR w.IsActive=0)
        )
            THROW 51107,'Interwarehouse transfer requires saleable source and destination locations.',1;

        IF @DocumentType='TRANSFER_RECEIVE'
        BEGIN
            IF ISNULL(ISJSON(@TransferLines),0)<>1 OR LEFT(LTRIM(@TransferLines),1)<>'['
                THROW 51128,'A transfer receipt requires valid line quantities.',1;

            DECLARE @arrived TABLE (LineId int, Quantity decimal(18,2), LostQuantity decimal(18,2));
            INSERT @arrived(LineId,Quantity,LostQuantity)
            SELECT LineId,Quantity,LostQuantity FROM OPENJSON(@TransferLines)
            WITH (LineId int, Quantity decimal(18,2), LostQuantity decimal(18,2));

            IF (SELECT COUNT(*) FROM @arrived) NOT BETWEEN 1 AND 50
                OR EXISTS (SELECT LineId FROM @arrived GROUP BY LineId HAVING COUNT(*)>1)
                OR EXISTS (
                    SELECT 1 FROM @arrived a
                    LEFT JOIN dbo.TransferLineProgress d ON d.TransferDetailId=a.LineId AND d.TransferId=@DocumentId
                    WHERE d.TransferDetailId IS NULL OR a.Quantity IS NULL OR a.LostQuantity IS NULL
                        OR a.Quantity<0 OR a.LostQuantity<0 OR a.Quantity+a.LostQuantity<=0
                        OR a.Quantity+a.LostQuantity>d.Pending
                )
                THROW 51128,'Invalid or excessive transfer receipt quantity.',1;
            IF EXISTS (
                SELECT 1 FROM dbo.TransferLineProgress d LEFT JOIN @arrived a ON a.LineId=d.TransferDetailId
                WHERE d.TransferId=@DocumentId AND
                    (d.Pending>ISNULL(a.Quantity,0) OR ISNULL(a.LostQuantity,0)>0)
            ) AND NULLIF(LTRIM(RTRIM(@TransferNote)),N'') IS NULL
                THROW 51129,'A discrepancy requires an explanation.',1;

            INSERT dbo.TransferReceipts(TransferId,Note) VALUES(@DocumentId,@TransferNote);
            SET @TransferReceiptId=CONVERT(int,SCOPE_IDENTITY());
            INSERT dbo.TransferReceiptDetails(TransferReceiptId,TransferId,TransferDetailId,Quantity,LostQuantity)
            SELECT @TransferReceiptId,@DocumentId,LineId,Quantity,LostQuantity FROM @arrived;
        END;

        IF @DocumentType = 'IMPORT'
        BEGIN
            SELECT TOP (1) @ImportCheckId=ImportCheckId
            FROM dbo.ImportChecks WHERE ImportId=@DocumentId ORDER BY ImportCheckId DESC;
            IF @ImportCheckId IS NULL OR EXISTS (
                SELECT 1 FROM dbo.ImportDetails AS l
                LEFT JOIN dbo.ImportCheckDetails AS c ON c.ImportDetailId=l.ImportDetailId AND c.ImportCheckId=@ImportCheckId
                JOIN dbo.WarehouseLocations AS loc ON loc.LocationId=l.LocationId
                LEFT JOIN dbo.WarehouseLocations AS q ON q.LocationId=c.QuarantineLocationId AND q.WarehouseId=l.WarehouseId
                WHERE l.ImportId=@DocumentId AND
                    (c.ImportCheckDetailId IS NULL OR c.GoodQuantity+c.BadQuantity<>l.Quantity
                     OR (loc.IsQuarantine=1 AND c.GoodQuantity>0)
                     OR (c.BadQuantity>0 AND (q.LocationId IS NULL OR q.IsQuarantine=0 OR q.IsActive=0)))
            )
                THROW 51110, 'The latest inspection must cover every unit; rejected items require active local quarantine.', 1;

            IF EXISTS (
                SELECT 1 FROM dbo.ImportDetails AS l
                JOIN dbo.ImportReceipts AS r ON r.ImportId=l.ImportId
                LEFT JOIN dbo.PurchaseOrders AS o ON o.PurchaseOrderId=r.PurchaseOrderId
                WHERE l.ImportId=@DocumentId AND r.PurchaseOrderId IS NOT NULL
                  AND (l.PurchaseOrderId IS NULL OR l.OrderDetailId IS NULL OR o.Status NOT IN ('APPROVED','PARTIAL'))
            )
                THROW 51108, 'Import lines must match an approved or partially received purchase order.', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.PurchaseOrderDetails AS o
                JOIN dbo.ImportDetails AS l ON l.OrderDetailId=o.OrderDetailId
                LEFT JOIN dbo.ReceiptAllocations AS a ON a.ImportDetailId=l.ImportDetailId
                WHERE (a.ImportDetailId IS NOT NULL OR l.ImportId=@DocumentId)
                  AND o.OrderDetailId IN (SELECT OrderDetailId FROM dbo.ImportDetails WHERE ImportId=@DocumentId)
                GROUP BY o.OrderDetailId,o.Quantity
                HAVING SUM(CASE WHEN l.ImportId=@DocumentId THEN l.Quantity ELSE a.GoodQuantity END)>o.Quantity
            )
                THROW 51109, 'Receipt exceeds the eligible quantity still due on the order.', 1;
        END;

        INSERT dbo.StockPostings
            (RequestId, PostedBy, ImportId, ExportId, TransferId, AdjustmentId, SalesReturnId, PurchaseReturnId, ImportCheckId, IsTransferDispatch, TransferReceiptId)
        VALUES
            (@RequestId, @EmployeeId,
             CASE WHEN @DocumentType = 'IMPORT' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'EXPORT' THEN @DocumentId END,
             CASE WHEN @DocumentType IN ('TRANSFER','TRANSFER_SHIP') THEN @DocumentId END,
             CASE WHEN @DocumentType = 'ADJUST' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'SALES_RETURN' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'PURCHASE_RETURN' THEN @DocumentId END, @ImportCheckId,
             CASE WHEN @DocumentType='TRANSFER_SHIP' THEN 1 ELSE 0 END, @TransferReceiptId);
        SET @PostingId = CONVERT(BIGINT, SCOPE_IDENTITY());

        SELECT h.WarehouseId, h.LocationId, h.ProductId,
               CONVERT(DECIMAL(28,2), SUM(CASE WHEN h.QuantityChange < 0 THEN -h.QuantityChange ELSE 0 END)) AS OutQty,
               CONVERT(DECIMAL(28,2), SUM(CASE WHEN h.QuantityChange > 0 THEN h.QuantityChange ELSE 0 END)) AS InQty
        INTO #StockDelta
        FROM dbo.StockHistory AS h
        WHERE h.PostingId = @PostingId
        GROUP BY h.WarehouseId, h.LocationId, h.ProductId;

        IF @DocumentType<>'TRANSFER_RECEIVE' AND NOT EXISTS (SELECT 1 FROM #StockDelta)
            THROW 51106, 'At least one document line is required.', 1;
        IF EXISTS (
            SELECT 1 FROM #StockDelta AS d
            JOIN dbo.WarehouseLocations AS l ON l.LocationId = d.LocationId
            JOIN dbo.Warehouses AS w ON w.WarehouseId = d.WarehouseId
            JOIN dbo.Products AS p ON p.ProductId = d.ProductId
            WHERE l.IsActive = 0 OR w.IsActive = 0 OR p.IsActive = 0
               OR (@DocumentType IN ('EXPORT','TRANSFER_SHIP','TRANSFER_RECEIVE') AND l.IsQuarantine = 1)
        )
            THROW 51107, 'Inactive product, warehouse or location, or export from quarantine.', 1;

        IF @DocumentType = 'EXPORT'
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.ExportDetails AS l
                JOIN dbo.ExportReceipts AS r ON r.ExportId = l.ExportId
                LEFT JOIN dbo.SalesOrders AS o ON o.SalesOrderId = r.SalesOrderId
                WHERE l.ExportId = @DocumentId AND r.SalesOrderId IS NOT NULL
                  AND (l.SalesOrderId IS NULL OR o.Status NOT IN ('APPROVED','PREPARING'))
            )
                THROW 51111, 'Export lines must match an approved or preparing sales order.', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.SalesOrderDetails AS o
                JOIN dbo.ExportDetails AS l ON l.SalesOrderDetailId = o.SalesOrderDetailId
                JOIN dbo.StockPostings AS p ON p.ExportId = l.ExportId
                WHERE o.SalesOrderDetailId IN (SELECT SalesOrderDetailId FROM dbo.ExportDetails WHERE ExportId = @DocumentId)
                GROUP BY o.SalesOrderDetailId, o.Quantity
                HAVING SUM(l.Quantity) > o.Quantity
            )
                THROW 51112, 'Cumulative exports exceed the sales order line.', 1;
        END;

        IF @DocumentType = 'SALES_RETURN'
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.ReturnDetails AS l
                JOIN dbo.WarehouseLocations AS loc ON loc.LocationId = l.LocationId
                WHERE l.SalesReturnId = @DocumentId AND
                    (NOT EXISTS (SELECT 1 FROM dbo.StockPostings WHERE ExportId = l.ExportId)
                     OR (l.Condition = 'DAMAGED' AND loc.IsQuarantine = 0))
            )
                THROW 51113, 'Return needs a posted shipment and damaged units require quarantine.', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.ExportDetails AS o
                JOIN dbo.ReturnDetails AS l ON l.ExportDetailId = o.ExportDetailId
                JOIN dbo.StockPostings AS p ON p.SalesReturnId = l.SalesReturnId
                WHERE o.ExportDetailId IN (SELECT ExportDetailId FROM dbo.ReturnDetails WHERE SalesReturnId = @DocumentId)
                GROUP BY o.ExportDetailId, o.Quantity
                HAVING SUM(l.Quantity) > o.Quantity
            )
                THROW 51114, 'Cumulative customer returns exceed the original export line.', 1;
        END;

        IF @DocumentType = 'PURCHASE_RETURN'
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.PurchaseReturns AS r WHERE r.PurchaseReturnId = @DocumentId
                  AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings WHERE ImportId = r.ImportId)
            )
                THROW 51115, 'Supplier return requires a posted receipt.', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.PurchaseReturnDetails AS l
                JOIN dbo.ReceiptAllocations AS a ON a.ImportDetailId=l.ImportDetailId
                WHERE l.PurchaseReturnId=@DocumentId AND a.BadQuantity>0 AND l.LocationId<>a.QuarantineLocationId
            )
                THROW 51126, 'Rejected goods must be returned from their original quarantine location.', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.ImportDetails AS o
                JOIN dbo.ReceiptAllocations AS a ON a.ImportDetailId=o.ImportDetailId
                JOIN dbo.PurchaseReturnDetails AS l ON l.ImportDetailId = o.ImportDetailId
                JOIN dbo.StockPostings AS p ON p.PurchaseReturnId = l.PurchaseReturnId
                WHERE o.ImportDetailId IN (SELECT ImportDetailId FROM dbo.PurchaseReturnDetails WHERE PurchaseReturnId = @DocumentId)
                GROUP BY o.ImportDetailId, o.Quantity, a.BadQuantity
                HAVING SUM(l.Quantity) > COALESCE(NULLIF(a.BadQuantity,0),o.Quantity)
            )
                THROW 51116, 'Cumulative supplier returns exceed the original import line.', 1;
        END;

        IF @DocumentType = 'ADJUST' AND EXISTS (
            SELECT 1
            FROM dbo.StockAdjustments AS a
            JOIN dbo.StockAdjustmentDetails AS l ON l.AdjustmentId = a.AdjustmentId
            LEFT JOIN dbo.StockChecks AS c ON c.StockCheckId = a.StockCheckId
            LEFT JOIN dbo.StockCheckDetails AS cl ON cl.StockCheckDetailId = l.StockCheckDetailId
            LEFT JOIN dbo.Stock AS s ON s.WarehouseId = l.WarehouseId AND s.LocationId = l.LocationId AND s.ProductId = l.ProductId
            WHERE a.AdjustmentId = @DocumentId AND a.StockCheckId IS NOT NULL
              AND (c.Status <> 'APPROVED' OR cl.ActualQuantity IS NULL
                   OR cl.ActualQuantity - cl.SystemQuantity <> l.QuantityChange
                   OR COALESCE(s.Quantity, 0) <> cl.SystemQuantity)
        )
            THROW 51117, 'Count adjustment must match an approved count line and current balance.', 1;

        IF @DocumentType = 'ADJUST' AND EXISTS (
            SELECT 1 FROM dbo.StockAdjustments AS a
            JOIN dbo.StockCheckDetails AS cl ON cl.StockCheckId = a.StockCheckId
            WHERE a.AdjustmentId = @DocumentId
              AND (cl.ActualQuantity IS NULL OR
                  (cl.ActualQuantity <> cl.SystemQuantity AND NOT EXISTS (
                      SELECT 1 FROM dbo.StockAdjustmentDetails AS l
                      WHERE l.AdjustmentId = a.AdjustmentId AND l.StockCheckDetailId = cl.StockCheckDetailId
                  )))
        )
            THROW 51119, 'Every count line must be counted and each variance must be included.', 1;

        IF EXISTS (
            SELECT 1 FROM #StockDelta AS d
            LEFT JOIN dbo.Stock AS s ON s.WarehouseId = d.WarehouseId AND s.LocationId = d.LocationId AND s.ProductId = d.ProductId
            WHERE COALESCE(s.Quantity, 0) < d.OutQty
        )
            THROW 51118, 'Insufficient stock at source location.', 1;

        UPDATE s
        SET Quantity = s.Quantity - d.OutQty + d.InQty, UpdatedAt = SYSUTCDATETIME()
        FROM dbo.Stock AS s
        JOIN #StockDelta AS d ON d.WarehouseId = s.WarehouseId AND d.LocationId = s.LocationId AND d.ProductId = s.ProductId;

        INSERT dbo.Stock (WarehouseId, LocationId, ProductId, Quantity)
        SELECT d.WarehouseId, d.LocationId, d.ProductId, d.InQty
        FROM #StockDelta AS d
        WHERE NOT EXISTS (
            SELECT 1 FROM dbo.Stock AS s
            WHERE s.WarehouseId = d.WarehouseId AND s.LocationId = d.LocationId AND s.ProductId = d.ProductId
        );

        IF @DocumentType = 'IMPORT'
            UPDATE dbo.ImportReceipts SET Status = 'COMPLETED' WHERE ImportId = @DocumentId;
        ELSE IF @DocumentType = 'EXPORT'
            UPDATE dbo.ExportReceipts SET Status = 'COMPLETED' WHERE ExportId = @DocumentId;
        ELSE IF @DocumentType = 'TRANSFER'
            UPDATE dbo.StockTransfers SET Status = 'COMPLETED' WHERE TransferId = @DocumentId;
        ELSE IF @DocumentType='TRANSFER_SHIP'
            UPDATE dbo.StockTransfers SET Status='IN_TRANSIT' WHERE TransferId=@DocumentId;
        ELSE IF @DocumentType='TRANSFER_RECEIVE' AND NOT EXISTS (
            SELECT 1 FROM dbo.TransferLineProgress WHERE TransferId=@DocumentId AND Pending>0
        )
            UPDATE dbo.StockTransfers SET Status='COMPLETED' WHERE TransferId=@DocumentId;
        ELSE IF @DocumentType = 'ADJUST'
            UPDATE dbo.StockAdjustments SET Status = 'COMPLETED' WHERE AdjustmentId = @DocumentId;
        ELSE IF @DocumentType = 'SALES_RETURN'
            UPDATE dbo.SalesReturns SET Status = 'COMPLETED' WHERE SalesReturnId = @DocumentId;
        ELSE IF @DocumentType = 'PURCHASE_RETURN'
            UPDATE dbo.PurchaseReturns SET Status = 'COMPLETED' WHERE PurchaseReturnId = @DocumentId;
        COMMIT;
        SELECT @PostingId AS PostingId, CAST(0 AS BIT) AS AlreadyPosted;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK;
        THROW;
    END CATCH;
END;;
GO
COMMIT;

