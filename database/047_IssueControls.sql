SET XACT_ABORT ON;
IF OBJECT_ID('dbo.SourceExceptions') IS NULL
 CREATE TABLE dbo.SourceExceptions(
    TransferId int NOT NULL REFERENCES dbo.StockTransfers, ProductId int NOT NULL REFERENCES dbo.Products,
    ApprovedBy int NOT NULL REFERENCES dbo.Users, ApprovedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Reason nvarchar(250) NOT NULL, Minimum decimal(18,2) NOT NULL, AfterShip decimal(18,2) NOT NULL,
    PRIMARY KEY(TransferId,ProductId));
GO
CREATE OR ALTER VIEW dbo.SourceRisks AS
SELECT d.TransferId,d.ProductId,s.ProductCode,s.Minimum,s.Available-d.Quantity AfterShip,s.UnitName,
    CAST(CASE WHEN e.TransferId IS NULL THEN 0 ELSE 1 END AS bit) Approved
FROM (SELECT TransferId,FromWarehouseId,ProductId,SUM(Quantity) Quantity FROM dbo.StockTransferDetails
      WHERE FromWarehouseId<>ToWarehouseId GROUP BY TransferId,FromWarehouseId,ProductId) d
JOIN dbo.WarehouseSupply s ON s.ProductId=d.ProductId AND s.WarehouseId=d.FromWarehouseId
LEFT JOIN dbo.SourceExceptions e ON e.TransferId=d.TransferId AND e.ProductId=d.ProductId
    AND e.Minimum=s.Minimum AND e.AfterShip<=s.Available-d.Quantity
WHERE s.Enabled=1 AND s.Available-d.Quantity<s.Minimum;
GO
-- PostStockDocument inserts the posting before applying its stock deltas.
CREATE OR ALTER TRIGGER dbo.TR_Posting_SourceLimit ON dbo.StockPostings AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.SourceRisks r ON i.TransferId=r.TransferId
           WHERE i.IsTransferDispatch=1 AND r.Approved=0)
 THROW 54701,N'Cần quản lý nguồn xác nhận mức còn sau chuyển.',1;
END;
GO
CREATE OR ALTER VIEW dbo.PendingBuyers AS
SELECT o.WarehouseId,d.ProductId,o.PurchaseOrderId,o.OrderCode,d.Quantity,
    ISNULL(a.UserName,N'Chưa ghi nhận') OwnerName
FROM dbo.PurchaseOrders o JOIN dbo.PurchaseOrderDetails d ON d.PurchaseOrderId=o.PurchaseOrderId
OUTER APPLY(SELECT TOP(1) u.UserName FROM dbo.ActivityLogs l JOIN dbo.Users u ON u.UserId=l.UserId
    WHERE l.ActionName='CREATE_PURCHASE' AND l.TableName='PurchaseOrders' AND l.RecordId=CONVERT(nvarchar(50),o.PurchaseOrderId)
    ORDER BY l.CreatedAt) a
WHERE o.Status='NEW';
GO
