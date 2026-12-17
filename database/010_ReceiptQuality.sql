SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.ImportCheckDetails','QuarantineLocationId') IS NULL
    ALTER TABLE dbo.ImportCheckDetails ADD QuarantineLocationId int NULL REFERENCES dbo.WarehouseLocations(LocationId);

IF COL_LENGTH('dbo.StockPostings','ImportCheckId') IS NULL
    ALTER TABLE dbo.StockPostings ADD ImportCheckId int NULL,
        CONSTRAINT FK_StockPostings_ImportCheck FOREIGN KEY (ImportCheckId,ImportId)
            REFERENCES dbo.ImportChecks(ImportCheckId,ImportId),
        CONSTRAINT CK_StockPostings_ImportCheck CHECK (ImportCheckId IS NULL OR ImportId IS NOT NULL);
GO
CREATE OR ALTER VIEW dbo.ReceiptAllocations
AS
    SELECT l.ImportDetailId,l.OrderDetailId,l.ImportId,
        COALESCE(c.GoodQuantity,l.Quantity) AS GoodQuantity,
        COALESCE(c.BadQuantity,CONVERT(decimal(18,2),0)) AS BadQuantity,
        c.QuarantineLocationId,
        COALESCE(r.Returned,CONVERT(decimal(18,2),0)) AS Returned
    FROM dbo.StockPostings p
    JOIN dbo.ImportDetails l ON l.ImportId=p.ImportId
    LEFT JOIN dbo.ImportCheckDetails c ON c.ImportCheckId=p.ImportCheckId AND c.ImportDetailId=l.ImportDetailId
    OUTER APPLY (
        SELECT CONVERT(decimal(18,2),SUM(d.Quantity)) AS Returned
        FROM dbo.PurchaseReturnDetails d
        JOIN dbo.StockPostings q ON q.PurchaseReturnId=d.PurchaseReturnId
        WHERE d.ImportDetailId=l.ImportDetailId
    ) r;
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
    @EmployeeId INT
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0
        THROW 51100, 'Call PostStockDocument outside an existing transaction.', 1;
    SET IMPLICIT_TRANSACTIONS OFF;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;

    IF @RequestId IS NULL OR @DocumentId IS NULL OR @EmployeeId IS NULL OR @DocumentType IS NULL
        OR @DocumentType NOT IN ('IMPORT','EXPORT','TRANSFER','ADJUST','SALES_RETURN','PURCHASE_RETURN')
        THROW 51101, 'A request ID, valid document type, document ID and employee are required.', 1;

    DECLARE @PostingId BIGINT, @Status VARCHAR(20), @LockResult INT, @ImportCheckId INT;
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
                   WHEN TransferId IS NOT NULL THEN 'TRANSFER'
                   WHEN AdjustmentId IS NOT NULL THEN 'ADJUST'
                   WHEN SalesReturnId IS NOT NULL THEN 'SALES_RETURN'
                   WHEN PurchaseReturnId IS NOT NULL THEN 'PURCHASE_RETURN'
               END,
               @ExistingId = COALESCE(ImportId, ExportId, TransferId, AdjustmentId, SalesReturnId, PurchaseReturnId)
        FROM dbo.StockPostings WHERE RequestId = @RequestId;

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
        ELSE IF @DocumentType = 'TRANSFER'
            SELECT @Status = Status FROM dbo.StockTransfers WITH (UPDLOCK, HOLDLOCK) WHERE TransferId = @DocumentId;
        ELSE IF @DocumentType = 'ADJUST'
            SELECT @Status = Status FROM dbo.StockAdjustments WITH (UPDLOCK, HOLDLOCK) WHERE AdjustmentId = @DocumentId;
        ELSE IF @DocumentType = 'SALES_RETURN'
            SELECT @Status = Status FROM dbo.SalesReturns WITH (UPDLOCK, HOLDLOCK) WHERE SalesReturnId = @DocumentId;
        ELSE IF @DocumentType = 'PURCHASE_RETURN'
            SELECT @Status = Status FROM dbo.PurchaseReturns WITH (UPDLOCK, HOLDLOCK) WHERE PurchaseReturnId = @DocumentId;
        IF @Status IS NULL OR (@DocumentType = 'IMPORT' AND @Status <> 'CHECKING')
            OR (@DocumentType <> 'IMPORT' AND @Status <> 'APPROVED')
            THROW 51105, 'Document does not exist or is not ready to post.', 1;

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
            (RequestId, PostedBy, ImportId, ExportId, TransferId, AdjustmentId, SalesReturnId, PurchaseReturnId, ImportCheckId)
        VALUES
            (@RequestId, @EmployeeId,
             CASE WHEN @DocumentType = 'IMPORT' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'EXPORT' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'TRANSFER' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'ADJUST' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'SALES_RETURN' THEN @DocumentId END,
             CASE WHEN @DocumentType = 'PURCHASE_RETURN' THEN @DocumentId END, @ImportCheckId);
        SET @PostingId = CONVERT(BIGINT, SCOPE_IDENTITY());

        SELECT h.WarehouseId, h.LocationId, h.ProductId,
               CONVERT(DECIMAL(28,2), SUM(CASE WHEN h.QuantityChange < 0 THEN -h.QuantityChange ELSE 0 END)) AS OutQty,
               CONVERT(DECIMAL(28,2), SUM(CASE WHEN h.QuantityChange > 0 THEN h.QuantityChange ELSE 0 END)) AS InQty
        INTO #StockDelta
        FROM dbo.StockHistory AS h
        WHERE h.PostingId = @PostingId
        GROUP BY h.WarehouseId, h.LocationId, h.ProductId;

        IF NOT EXISTS (SELECT 1 FROM #StockDelta)
            THROW 51106, 'At least one document line is required.', 1;
        IF EXISTS (
            SELECT 1 FROM #StockDelta AS d
            JOIN dbo.WarehouseLocations AS l ON l.LocationId = d.LocationId
            JOIN dbo.Warehouses AS w ON w.WarehouseId = d.WarehouseId
            JOIN dbo.Products AS p ON p.ProductId = d.ProductId
            WHERE l.IsActive = 0 OR w.IsActive = 0 OR p.IsActive = 0
               OR (@DocumentType = 'EXPORT' AND l.IsQuarantine = 1)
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

