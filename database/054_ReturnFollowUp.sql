SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID('dbo.CK_StockBands','C') IS NULL THROW 55401,'Apply 053 before 054.',1;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.ReturnRefunds','U') IS NULL
BEGIN
 CREATE TABLE dbo.ReturnRefunds(
  RefundId int IDENTITY PRIMARY KEY, RequestKey uniqueidentifier NOT NULL UNIQUE,
  ReturnDetailId int NULL REFERENCES dbo.ReturnDetails,
  PurchaseReturnDetailId int NULL REFERENCES dbo.PurchaseReturnDetails,
  Quantity decimal(18,2) NOT NULL CHECK(Quantity>0 AND Quantity=FLOOR(Quantity)),
  Amount bigint NOT NULL CHECK(Amount>0), Reason nvarchar(250) NOT NULL,
  Actor int NOT NULL REFERENCES dbo.Users, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  State varchar(10) NOT NULL DEFAULT 'PENDING' CHECK(State IN ('PENDING','PAID','CANCELLED')),
  ClosedBy int NULL REFERENCES dbo.Users, ClosedAt datetime2 NULL, Evidence nvarchar(150) NULL,
  CHECK((ReturnDetailId IS NULL AND PurchaseReturnDetailId IS NOT NULL) OR
        (ReturnDetailId IS NOT NULL AND PurchaseReturnDetailId IS NULL)),
  CHECK((State='PENDING' AND ClosedBy IS NULL AND ClosedAt IS NULL AND Evidence IS NULL) OR
        (State<>'PENDING' AND ClosedBy IS NOT NULL AND ClosedAt IS NOT NULL AND Evidence IS NOT NULL))
 );
 CREATE INDEX IX_RefundCustomer ON dbo.ReturnRefunds(ReturnDetailId,State) INCLUDE(Quantity);
 CREATE INDEX IX_RefundSupplier ON dbo.ReturnRefunds(PurchaseReturnDetailId,State) INCLUDE(Quantity);
 CREATE TABLE dbo.SupplierReplacementReceipts(
  ReceiptLinkId int IDENTITY PRIMARY KEY, RequestKey uniqueidentifier NOT NULL UNIQUE,
  EntryId int NOT NULL REFERENCES dbo.SupplierExchanges,
  ImportDetailId int NOT NULL REFERENCES dbo.ImportDetails,
  Quantity decimal(18,2) NOT NULL CHECK(Quantity>0 AND Quantity=FLOOR(Quantity)),
  Actor int NOT NULL REFERENCES dbo.Users, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE INDEX IX_ReplacementEntry ON dbo.SupplierReplacementReceipts(EntryId) INCLUDE(Quantity);
 CREATE INDEX IX_ReplacementImport ON dbo.SupplierReplacementReceipts(ImportDetailId) INCLUDE(Quantity);
 CREATE TABLE dbo.ReturnDamageLinks(
  LinkId int IDENTITY PRIMARY KEY, RequestKey uniqueidentifier NOT NULL UNIQUE,
  ReturnDetailId int NOT NULL REFERENCES dbo.ReturnDetails,
  PurchaseReturnDetailId int NOT NULL REFERENCES dbo.PurchaseReturnDetails,
  Quantity decimal(18,2) NOT NULL CHECK(Quantity>0 AND Quantity=FLOOR(Quantity)),
  Actor int NOT NULL REFERENCES dbo.Users, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE INDEX IX_DamageCustomer ON dbo.ReturnDamageLinks(ReturnDetailId) INCLUDE(Quantity);
 CREATE INDEX IX_DamageSupplier ON dbo.ReturnDamageLinks(PurchaseReturnDetailId) INCLUDE(Quantity);
END;
GO
IF OBJECT_ID('dbo.SupplierExchangeStops','U') IS NULL
 CREATE TABLE dbo.SupplierExchangeStops(
  EntryId int PRIMARY KEY REFERENCES dbo.SupplierExchanges,
  Actor int NOT NULL REFERENCES dbo.Users, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  Reason nvarchar(250) NOT NULL, Quantity decimal(18,2) NOT NULL CHECK(Quantity>0));
GO
-- One row per posted return line. Linking a defect is independent of the customer's settlement.
CREATE OR ALTER VIEW dbo.ReturnFollowLines AS
SELECT 'customer' Kind,r.SalesReturnId DocumentId,r.ReturnCode,d.ReturnDetailId LineId,d.WarehouseId,d.ProductId,d.LocationId,
 s.PostingId,d.Quantity,CAST(CASE WHEN d.Condition='DAMAGED' THEN 1 ELSE 0 END AS bit) Damaged,
 CAST(ISNULL(f.Pending,0) AS decimal(18,2)) RefundOpen,CAST(ISNULL(f.Paid,0) AS decimal(18,2)) Refunded,
 CAST(ISNULL(x.Pending,0) AS decimal(18,2)) ExchangeOpen,CAST(ISNULL(x.Done,0) AS decimal(18,2)) Exchanged,
 CAST(ISNULL(k.Linked,0) AS decimal(18,2)) Linked
FROM dbo.ReturnDetails d JOIN dbo.SalesReturns r ON r.SalesReturnId=d.SalesReturnId
JOIN dbo.StockPostings s ON s.SalesReturnId=r.SalesReturnId
OUTER APPLY (SELECT SUM(CASE WHEN State='PENDING' THEN Quantity END) Pending,SUM(CASE WHEN State='PAID' THEN Quantity END) Paid
 FROM dbo.ReturnRefunds WHERE ReturnDetailId=d.ReturnDetailId) f
OUTER APPLY (SELECT SUM(CASE WHEN t.PostingId IS NULL THEN e.Quantity END) Pending,
 SUM(CASE WHEN t.PostingId IS NOT NULL THEN e.Quantity END) Done
 FROM dbo.ExchangeOrders e JOIN dbo.ExportReceipts h ON h.ExportId=e.ExportId
 LEFT JOIN dbo.StockPostings t ON t.ExportId=h.ExportId WHERE e.ReturnDetailId=d.ReturnDetailId AND h.Status<>'CANCELLED') x
OUTER APPLY (SELECT SUM(Quantity) Linked FROM dbo.ReturnDamageLinks WHERE ReturnDetailId=d.ReturnDetailId) k
UNION ALL
SELECT 'supplier',r.PurchaseReturnId,r.ReturnCode,d.PurchaseReturnDetailId,d.WarehouseId,d.ProductId,d.LocationId,
 s.PostingId,d.Quantity,CAST(0 AS bit),ISNULL(f.Pending,0),ISNULL(f.Paid,0),
 ISNULL(x.Planned,0)-ISNULL(x.Done,0),ISNULL(x.Done,0),ISNULL(k.Linked,0)
FROM dbo.PurchaseReturnDetails d JOIN dbo.PurchaseReturns r ON r.PurchaseReturnId=d.PurchaseReturnId
JOIN dbo.StockPostings s ON s.PurchaseReturnId=r.PurchaseReturnId
OUTER APPLY (SELECT SUM(CASE WHEN State='PENDING' THEN Quantity END) Pending,SUM(CASE WHEN State='PAID' THEN Quantity END) Paid
 FROM dbo.ReturnRefunds WHERE PurchaseReturnDetailId=d.PurchaseReturnDetailId) f
OUTER APPLY (SELECT SUM(e.Quantity-ISNULL(stop.Quantity,0)) Planned,SUM(t.Done) Done FROM dbo.SupplierExchanges e
 LEFT JOIN dbo.SupplierExchangeStops stop ON stop.EntryId=e.EntryId
 OUTER APPLY (SELECT SUM(Quantity) Done FROM dbo.SupplierReplacementReceipts WHERE EntryId=e.EntryId) t
 WHERE e.PurchaseReturnDetailId=d.PurchaseReturnDetailId) x
OUTER APPLY (SELECT SUM(Quantity) Linked FROM dbo.ReturnDamageLinks WHERE PurchaseReturnDetailId=d.PurchaseReturnDetailId) k;
GO
-- Only quarantine stock that came in before the supplier return went out.
CREATE OR ALTER VIEW dbo.ReturnDamagePairs AS
SELECT c.DocumentId CustomerId,c.LineId CustomerLine,c.ReturnCode CustomerCode,
 v.DocumentId SupplierId,v.LineId SupplierLine,v.ReturnCode SupplierCode,
 c.Quantity-c.Linked CustomerLeft,v.Quantity-v.Linked SupplierLeft
FROM dbo.ReturnFollowLines c JOIN dbo.ReturnFollowLines v
 ON v.WarehouseId=c.WarehouseId AND v.ProductId=c.ProductId AND v.LocationId=c.LocationId AND v.PostingId>c.PostingId
WHERE c.Kind='customer' AND c.Damaged=1 AND v.Kind='supplier' AND c.Quantity>c.Linked AND v.Quantity>v.Linked;
GO
CREATE OR ALTER VIEW dbo.ReplacementCandidates AS
SELECT r.PurchaseReturnId DocumentId,x.EntryId,i.ImportId,i.ImportCode,b.ImportDetailId,
 x.Quantity-ISNULL(u.Used,0) Remaining,a.GoodQuantity-ISNULL(v.Used,0) Available
FROM dbo.SupplierExchanges x JOIN dbo.PurchaseReturnDetails d ON d.PurchaseReturnDetailId=x.PurchaseReturnDetailId
JOIN dbo.PurchaseReturns r ON r.PurchaseReturnId=d.PurchaseReturnId
JOIN dbo.StockPostings p ON p.PurchaseReturnId=r.PurchaseReturnId
JOIN dbo.ImportReceipts i ON i.SupplierId=r.SupplierId AND i.WarehouseId=r.WarehouseId AND i.ImportId<>r.ImportId
JOIN dbo.StockPostings t ON t.ImportId=i.ImportId AND t.PostingId>p.PostingId
JOIN dbo.ImportDetails b ON b.ImportId=i.ImportId AND b.ProductId=d.ProductId
JOIN dbo.ReceiptAllocations a ON a.ImportDetailId=b.ImportDetailId
OUTER APPLY (SELECT CAST(SUM(Quantity) AS decimal(18,2)) Used FROM dbo.SupplierReplacementReceipts WHERE EntryId=x.EntryId) u
OUTER APPLY (SELECT CAST(SUM(Quantity) AS decimal(18,2)) Used FROM dbo.SupplierReplacementReceipts WHERE ImportDetailId=b.ImportDetailId) v
WHERE NOT EXISTS(SELECT 1 FROM dbo.SupplierExchangeStops stop WHERE stop.EntryId=x.EntryId)
 AND i.Status='COMPLETED' AND x.Quantity>ISNULL(u.Used,0) AND a.GoodQuantity>ISNULL(v.Used,0);
GO
COMMIT;
GO
