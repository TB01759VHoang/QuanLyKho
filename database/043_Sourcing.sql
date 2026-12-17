SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.BookClosings') IS NULL THROW 54300,'Apply 042 before 043.',1;
IF OBJECT_ID('dbo.SourcingActions') IS NULL
BEGIN
 CREATE TABLE dbo.SourcingActions(ActionId int IDENTITY PRIMARY KEY,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
   ProductId int NOT NULL REFERENCES dbo.Products,Kind varchar(10) NOT NULL CHECK(Kind IN('RULE','SOURCE')),
   Actor int NOT NULL REFERENCES dbo.Users,Reason nvarchar(250) NOT NULL,Minimum decimal(18,2) NOT NULL,Target decimal(18,2) NOT NULL,Enabled bit NOT NULL,
   PreviousMinimum decimal(18,2) NOT NULL,PreviousTarget decimal(18,2) NOT NULL,PreviousEnabled bit NOT NULL,
   CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),DecidedBy int NULL REFERENCES dbo.Users,DecidedAt datetime2 NULL,Accepted bit NULL);
 CREATE UNIQUE INDEX UX_SourcingOpen ON dbo.SourcingActions(WarehouseId,ProductId,Kind) WHERE DecidedAt IS NULL;
END;
IF COL_LENGTH('dbo.PurchaseFollowUps','Delivered') IS NULL ALTER TABLE dbo.PurchaseFollowUps ADD Delivered decimal(18,2) NOT NULL DEFAULT 0;
GO
CREATE OR ALTER VIEW dbo.ConfirmedPurchaseBalance AS
WITH dates AS(
 SELECT OrderDetailId,DueOn,EntryId,Quantity-Delivered Outstanding,
  SUM(Quantity-Delivered) OVER(PARTITION BY OrderDetailId ORDER BY DueOn,EntryId ROWS UNBOUNDED PRECEDING) Running
 FROM dbo.PurchaseFollowUps WHERE Step='PROMISE' AND SupersededBy IS NULL AND Quantity>Delivered)
SELECT o.PurchaseOrderId,o.OrderCode,o.WarehouseId,l.ProductId,COALESCE(q.DueOn,t.ExpectedOn) ExpectedOn,
 CAST(CASE WHEN q.EntryId IS NULL THEN l.Remaining WHEN q.Running>l.Remaining THEN l.Remaining+q.Outstanding-q.Running
 ELSE q.Outstanding END AS decimal(18,2)) Pending
FROM dbo.PurchaseOrders o JOIN dbo.PurchaseProgress l ON l.PurchaseOrderId=o.PurchaseOrderId
LEFT JOIN dbo.PurchaseArrivals t ON t.PurchaseOrderId=o.PurchaseOrderId LEFT JOIN dates q ON q.OrderDetailId=l.OrderDetailId
WHERE o.Status IN ('APPROVED','PARTIAL') AND l.Remaining>0 AND (q.Running-q.Outstanding<l.Remaining OR
 (q.EntryId IS NULL AND t.ExpectedOn IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.PurchaseFollowUps x WHERE x.OrderDetailId=l.OrderDetailId AND x.Step='PROMISE')));
GO
CREATE OR ALTER TRIGGER dbo.TR_Posting_ConsumeSchedule ON dbo.StockPostings AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM inserted WHERE ImportId IS NOT NULL) RETURN;
 ;WITH received AS (
  SELECT l.OrderDetailId,SUM(c.GoodQuantity) Good FROM inserted i JOIN dbo.ImportDetails l ON i.ImportId=l.ImportId
    JOIN dbo.ImportCheckDetails c ON c.ImportCheckId=i.ImportCheckId AND c.ImportDetailId=l.ImportDetailId GROUP BY l.OrderDetailId
 ), portions AS (
  SELECT f.EntryId,f.Quantity-f.Delivered Need,r.Good,
    SUM(f.Quantity-f.Delivered) OVER(PARTITION BY f.OrderDetailId ORDER BY f.DueOn,f.EntryId ROWS UNBOUNDED PRECEDING) Running
  FROM dbo.PurchaseFollowUps f JOIN received r ON r.OrderDetailId=f.OrderDetailId WHERE f.Step='PROMISE' AND f.SupersededBy IS NULL
 )
 UPDATE f SET Delivered=f.Delivered+CASE WHEN p.Good>=p.Running THEN p.Need ELSE p.Good+p.Need-p.Running END
 FROM dbo.PurchaseFollowUps f JOIN portions p ON p.EntryId=f.EntryId WHERE p.Good>p.Running-p.Need;
END;
GO
COMMIT;
GO
