-- Planning is read-only with respect to inventory and sales holds.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.DepartmentHandoffs','U') IS NULL
    THROW 53100,'Apply migration 030 in a separate session before planning.',1;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.WarehouseSupplyRules','U') IS NULL
CREATE TABLE dbo.WarehouseSupplyRules(
    WarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),
    ProductId int NOT NULL REFERENCES dbo.Products(ProductId),
    Minimum decimal(18,2) NOT NULL, Target decimal(18,2) NOT NULL,
    Enabled bit NOT NULL, UpdatedBy int NOT NULL REFERENCES dbo.Users(UserId),
    UpdatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    PRIMARY KEY(WarehouseId,ProductId),
    CHECK(Minimum>=0 AND Target>=Minimum));
IF OBJECT_ID('dbo.PurchaseArrivals','U') IS NULL
CREATE TABLE dbo.PurchaseArrivals(
    PurchaseOrderId int NOT NULL PRIMARY KEY REFERENCES dbo.PurchaseOrders(PurchaseOrderId),
    ExpectedOn date NOT NULL, ConfirmedBy int NOT NULL REFERENCES dbo.Users(UserId),
    ConfirmedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
GO
CREATE OR ALTER VIEW dbo.WarehouseSupply AS
SELECT w.WarehouseId,w.WarehouseCode,p.ProductId,p.ProductCode,p.ProductName,u.UnitName,
    ISNULL(b.Enabled,CONVERT(bit,1)) Enabled,COALESCE(b.Minimum,p.MinStock,0) Minimum,COALESCE(b.Target,p.MinStock,0) Target,
    COALESCE(a.Eligible,0) Eligible,COALESCE(a.Held,0) Held,COALESCE(a.Available,0) Available,
    COALESCE(s.Demand,0) SalesDemand,COALESCE(d.Demand,0) DepartmentDemand
FROM dbo.Warehouses w CROSS JOIN dbo.Products p
JOIN dbo.Units u ON u.UnitId=p.UnitId
LEFT JOIN dbo.WarehouseSupplyRules b ON b.WarehouseId=w.WarehouseId AND b.ProductId=p.ProductId
LEFT JOIN dbo.SalesAvailability a ON a.WarehouseId=w.WarehouseId AND a.ProductId=p.ProductId
LEFT JOIN (SELECT WarehouseId,ProductId,SUM(Pending) Demand FROM dbo.SalesUnreservedLines GROUP BY WarehouseId,ProductId) s
    ON s.WarehouseId=w.WarehouseId AND s.ProductId=p.ProductId
LEFT JOIN (
    SELECT r.WarehouseId,l.ProductId,SUM(l.Quantity-COALESCE(i.Issued,0)) Demand
    FROM dbo.DepartmentRequests r JOIN dbo.DepartmentRequestLines l ON l.RequestId=r.RequestId
    LEFT JOIN (SELECT il.RequestLineId,SUM(il.Quantity) Issued FROM dbo.DepartmentIssueLines il
        JOIN dbo.StockPostings sp ON sp.DepartmentIssueId=il.IssueId GROUP BY il.RequestLineId)i ON i.RequestLineId=l.LineId
    WHERE r.Status IN('APPROVED','PARTIALLY_ISSUED') GROUP BY r.WarehouseId,l.ProductId
) d ON d.WarehouseId=w.WarehouseId AND d.ProductId=p.ProductId
WHERE w.IsActive=1 AND p.IsActive=1;
GO
CREATE OR ALTER VIEW dbo.ConfirmedPurchaseBalance AS
SELECT o.PurchaseOrderId,o.OrderCode,o.WarehouseId,l.ProductId,t.ExpectedOn,
    l.Quantity-COALESCE(a.Good,0) Pending
FROM dbo.PurchaseOrders o JOIN dbo.PurchaseOrderDetails l ON o.PurchaseOrderId=l.PurchaseOrderId
JOIN dbo.PurchaseArrivals t ON t.PurchaseOrderId=o.PurchaseOrderId
LEFT JOIN (SELECT ra.OrderDetailId,SUM(ra.GoodQuantity) Good FROM dbo.ReceiptAllocations ra
    JOIN dbo.StockPostings p ON p.ImportId=ra.ImportId GROUP BY ra.OrderDetailId) a ON a.OrderDetailId=l.OrderDetailId
WHERE o.Status IN ('APPROVED','PARTIAL') AND l.Quantity>COALESCE(a.Good,0);
GO
COMMIT;
