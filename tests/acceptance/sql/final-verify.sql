SET NOCOUNT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]%' THROW 52700,'Wrong database.',1;
DECLARE @P int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='$(CanonicalCode)'),
 @A int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
 @B int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-B');
IF @P IS NULL THROW 52701,'Missing canonical SKU.',1;
IF (SELECT SUM(Quantity) FROM dbo.Stock WHERE WarehouseId=@A AND ProductId=@P)<>10 OR
 (SELECT SUM(Quantity) FROM dbo.Stock WHERE WarehouseId=@B AND ProductId=@P)<>2 THROW 52702,'Canonical closing stock differs.',1;
IF (SELECT COUNT_BIG(*) FROM dbo.StockHistory WHERE ProductId=@P)<>7 THROW 52703,'Expected 7 canonical ledger legs.',1;
IF EXISTS(SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId
 EXCEPT SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.Stock)
 OR EXISTS(SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.Stock
 EXCEPT SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId)
 THROW 52704,'Stock/ledger mismatch.',1;
IF EXISTS(SELECT 1 FROM dbo.StockHistory h JOIN dbo.StockPostings p ON p.PostingId=h.PostingId WHERE p.TransferId IS NOT NULL GROUP BY p.TransferId,h.ProductId HAVING SUM(QuantityChange)<>0)
 THROW 52705,'Unbalanced transfer.',1;
IF EXISTS(SELECT 1 FROM dbo.Stock WHERE Quantity<0) THROW 52706,'Negative stock.',1;
IF EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseCode='ILLEGAL') OR
 EXISTS(SELECT 1 FROM dbo.PurchaseOrders WHERE OrderCode='CROSS-WAREHOUSE') THROW 52707,'Cross warehouse write persisted.',1;
DECLARE @Recovery int=$(RecoveryCount);
IF (SELECT Status FROM dbo.StockChecks WHERE StockCheckId=@Recovery)<>'CLOSED' THROW 52708,'Recovery count not closed.',1;
IF (SELECT COUNT(*) FROM dbo.StockPostings p JOIN dbo.StockAdjustments a ON a.AdjustmentId=p.AdjustmentId WHERE a.StockCheckId=@Recovery)<>1
 THROW 52709,'Recovery reposted adjustment.',1;
IF EXISTS(SELECT 1 FROM dbo.StockCheckDetails c JOIN dbo.Stock s ON s.WarehouseId=c.WarehouseId AND s.LocationId=c.LocationId AND s.ProductId=c.ProductId
 WHERE c.StockCheckId=@Recovery AND c.ActualQuantity<>s.Quantity) THROW 52710,'Recovery changed final balance.',1;
DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;
IF (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0)<>55 THROW 52711,'Expected 55 business tables.',1;
IF EXISTS(SELECT 1 FROM sys.foreign_keys WHERE is_disabled=1 OR is_not_trusted=1) THROW 52712,'Foreign keys disabled or untrusted.',1;
SELECT DB_NAME() DatabaseName,(SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped=0) Tables,
 (SELECT COUNT(*) FROM sys.foreign_keys) ForeignKeys;
SELECT w.WarehouseCode,s.Quantity FROM dbo.Stock s JOIN dbo.Warehouses w ON w.WarehouseId=s.WarehouseId WHERE s.ProductId=@P;
PRINT 'E2E-01 canonical A=10/B=2, 7 ledger legs; LEDGER-01 zero differences; recovery exactly once; constraints verified.';


