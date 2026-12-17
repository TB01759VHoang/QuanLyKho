-- Reject new stock cells added while a full warehouse count is in progress.
-- Snapshot version distinguishes full versioned counts from historical counts.
SET XACT_ABORT ON;
GO
CREATE OR ALTER TRIGGER dbo.TR_StockPostings_CountCoverage ON dbo.StockPostings AFTER INSERT AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.StockAdjustments a ON a.AdjustmentId=i.AdjustmentId
        JOIN dbo.Stock s ON s.WarehouseId=a.WarehouseId
        WHERE EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId=a.StockCheckId AND d.SnapshotStockVersion IS NOT NULL)
          AND NOT EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId=a.StockCheckId AND d.SnapshotStockVersion IS NULL)
          AND NOT EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId=a.StockCheckId
                         AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId)
    )
        THROW 51117,N'Tồn đã biến động từ khi bắt đầu kiểm kê.',1;
END;
GO
