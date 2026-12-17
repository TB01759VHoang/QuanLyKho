IF OBJECT_ID('dbo.CostReviews') IS NULL
BEGIN
 CREATE TABLE dbo.CostReviews(
    ReviewId int IDENTITY PRIMARY KEY,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
    ProposedBy int NOT NULL REFERENCES dbo.Users,ProposedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    MethodCode varchar(25) NOT NULL CHECK(MethodCode='RECEIPT_WEIGHTED_V1'),
    Basis nvarchar(300) NOT NULL,ReviewedBy int REFERENCES dbo.Users,ReviewedAt datetime2,
    Accepted bit,SampleCost decimal(18,2),Evidence nvarchar(300),RetiredAt datetime2,
    CHECK(ReviewedBy IS NULL OR ReviewedBy<>ProposedBy));
 CREATE UNIQUE INDEX UX_CostReviews_Current ON dbo.CostReviews(WarehouseId) WHERE RetiredAt IS NULL;
END;
GO
CREATE OR ALTER VIEW dbo.ReferenceValues AS
WITH q AS (
 SELECT s.WarehouseId,s.ProductId,CASE WHEN b.IsQuarantine=1 THEN 'ISOLATED' ELSE 'LOCAL' END Bucket,s.Quantity
 FROM dbo.Stock s JOIN dbo.WarehouseLocations b ON s.LocationId=b.LocationId
 WHERE s.Quantity>0
 UNION ALL
 SELECT d.FromWarehouseId,d.ProductId,'TRANSIT',p.Pending
 FROM dbo.TransferLineProgress p JOIN dbo.StockTransferDetails d ON p.TransferDetailId=d.TransferDetailId
 JOIN dbo.StockTransfers t ON d.TransferId=t.TransferId WHERE p.Pending>0 AND t.Status='IN_TRANSIT'
), amounts AS(
 SELECT WarehouseId,ProductId,Bucket,SUM(Quantity) Quantity FROM q GROUP BY WarehouseId,ProductId,Bucket
), receipts AS(
 SELECT i.WarehouseId,i.ProductId,SUM(i.Quantity) BaseQuantity,
   SUM(CONVERT(decimal(28,6),i.Quantity*i.UnitCost/NULLIF(COALESCE(l.UnitFactor,1),0))) Paid,
   MIN(CASE WHEN i.UnitCost>0 AND ISNULL(l.UnitFactor,1)>0 THEN 1 ELSE 0 END) Complete
 FROM dbo.ImportDetails i JOIN dbo.StockPostings p ON p.ImportId=i.ImportId
 JOIN dbo.PurchaseOrderDetails l ON l.OrderDetailId=i.OrderDetailId
 GROUP BY i.WarehouseId,i.ProductId
)
SELECT a.WarehouseId,a.ProductId,p.ProductCode,p.ProductName,u.UnitName,a.Bucket,a.Quantity,
    CASE WHEN r.Complete=1 THEN r.BaseQuantity END BaseQuantity,
    CASE WHEN r.Complete=1 THEN r.Paid END Paid
FROM amounts a JOIN dbo.Products p ON p.ProductId=a.ProductId JOIN dbo.Units u ON u.UnitId=p.UnitId
LEFT JOIN receipts r ON r.WarehouseId=a.WarehouseId AND r.ProductId=a.ProductId;
GO
