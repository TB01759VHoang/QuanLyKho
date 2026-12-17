SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.DispatchQueue') IS NULL THROW 53700,'Apply 036 before 037.',1;
IF OBJECT_ID('dbo.ReceivingReviews') IS NULL
BEGIN
 CREATE TABLE dbo.ReceivingReviews(RequestId uniqueidentifier PRIMARY KEY, ImportId int NOT NULL REFERENCES dbo.ImportReceipts,
    ImportCheckId int NOT NULL REFERENCES dbo.ImportChecks, Actor int NOT NULL REFERENCES dbo.Users, ReviewedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE TABLE dbo.IncomingEvidence(ImportId int PRIMARY KEY REFERENCES dbo.ImportReceipts,SupplierId int NOT NULL REFERENCES dbo.Suppliers,
    Waybill nvarchar(80) NOT NULL,Reason nvarchar(300) NULL);
 CREATE INDEX IX_IncomingEvidence ON dbo.IncomingEvidence(SupplierId,Waybill);
 CREATE TABLE dbo.PurchaseFollowUps(EntryId int IDENTITY PRIMARY KEY,OrderDetailId int NOT NULL REFERENCES dbo.PurchaseOrderDetails,
    Actor int NOT NULL REFERENCES dbo.Users,Step varchar(16) NOT NULL CHECK(Step IN('CLOSE','PROMISE','EXCESS','SEND_BACK','EXTRA_PO')),
    Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),DueOn date NULL,Note nvarchar(300) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    SupersededBy int NULL REFERENCES dbo.PurchaseFollowUps);
 CREATE UNIQUE INDEX UX_PurchaseClose ON dbo.PurchaseFollowUps(OrderDetailId) WHERE Step='CLOSE';
 CREATE INDEX IX_PurchaseFollowUps ON dbo.PurchaseFollowUps(OrderDetailId,Step);
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_ReviewImportBeforePost ON dbo.StockPostings AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted s JOIN dbo.ReceivingReviews r ON r.RequestId=s.RequestId
            WHERE s.ImportId IS NOT NULL AND (s.ImportId<>r.ImportId OR ISNULL(s.ImportCheckId,0)<>r.ImportCheckId))
   THROW 53701,N'Kết quả kiểm hàng đã thay đổi. Mở lại phiếu để đối chiếu.',1;
 IF EXISTS(SELECT 1 FROM inserted s JOIN dbo.ImportDetails i ON i.ImportId=s.ImportId
    JOIN dbo.PurchaseFollowUps f ON f.OrderDetailId=i.OrderDetailId AND f.Step='CLOSE')
   THROW 53702,N'Phần còn lại của đơn mua đã đóng.',1;
END;
GO
CREATE OR ALTER VIEW dbo.PurchaseProgress AS
SELECT d.PurchaseOrderId,d.OrderDetailId,d.ProductId,d.Quantity,ISNULL(a.Good,0) Good,ISNULL(a.Bad,0) Bad,ISNULL(f.Quantity,0) Closed,
 d.Quantity-ISNULL(a.Good,0)-ISNULL(f.Quantity,0) Remaining,ISNULL(t.Waiting,0) Waiting
FROM dbo.PurchaseOrderDetails d LEFT JOIN (
 SELECT OrderDetailId,SUM(GoodQuantity) Good,SUM(BadQuantity) Bad FROM dbo.ReceiptAllocations GROUP BY OrderDetailId
) a ON a.OrderDetailId=d.OrderDetailId
LEFT JOIN dbo.PurchaseFollowUps f ON f.OrderDetailId=d.OrderDetailId AND f.Step='CLOSE'
LEFT JOIN (SELECT i.OrderDetailId,SUM(i.Quantity) Waiting FROM dbo.ImportDetails i JOIN dbo.ImportReceipts r ON r.ImportId=i.ImportId
 WHERE r.Status='CHECKING' AND NOT EXISTS(SELECT 1 FROM dbo.StockPostings p WHERE p.ImportId=r.ImportId) GROUP BY i.OrderDetailId) t ON t.OrderDetailId=d.OrderDetailId;
GO
COMMIT;
GO
