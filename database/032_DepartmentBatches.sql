-- After 030. Reservations are short-lived and never create a posting.
SET XACT_ABORT ON;
SET NOCOUNT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.DepartmentLineUnits') IS NULL THROW 53200,'Apply 030 before 032.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 53200,'Stock busy.',1;
IF OBJECT_ID('dbo.DepartmentBatches') IS NULL
BEGIN
 CREATE TABLE dbo.DepartmentBatches(
   BatchId uniqueidentifier PRIMARY KEY,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
   ActorId int NOT NULL REFERENCES dbo.Users,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
   ExpiresAt datetime2 NOT NULL,FinishedAt datetime2 NULL,
   State varchar(12) NOT NULL CHECK(State IN('PICKING','POSTED','CANCELLED')),
   PlanJson nvarchar(max) NOT NULL CHECK(ISJSON(PlanJson)=1),PlanHash char(64) NOT NULL);
 CREATE INDEX IX_DepartmentBatches_Active ON dbo.DepartmentBatches(WarehouseId,State,ExpiresAt);
 CREATE TABLE dbo.DepartmentBatchPicks(
   BatchId uniqueidentifier NOT NULL REFERENCES dbo.DepartmentBatches,RequestId int NOT NULL,
   LineId int NOT NULL,ProductId int NOT NULL,LocationId int NOT NULL REFERENCES dbo.WarehouseLocations,
   Quantity decimal(18,2) NOT NULL CHECK(Quantity>0 AND Quantity=FLOOR(Quantity)),
   IssueKey uniqueidentifier NOT NULL,
   PRIMARY KEY(BatchId,LineId,LocationId),
   FOREIGN KEY(RequestId) REFERENCES dbo.DepartmentRequests(RequestId));
 CREATE INDEX IX_DepartmentBatchPicks_Bin ON dbo.DepartmentBatchPicks(LocationId,ProductId) INCLUDE(Quantity);
 CREATE TABLE dbo.DepartmentPriorities(
   PriorityId bigint IDENTITY PRIMARY KEY,RequestId int NOT NULL REFERENCES dbo.DepartmentRequests,
   ActorId int NOT NULL REFERENCES dbo.Users,Reason nvarchar(300) NOT NULL,UntilUtc datetime2 NOT NULL,
   CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE TABLE dbo.DepartmentQueueParts(
   RequestId int NOT NULL REFERENCES dbo.DepartmentRequests,ProductId int NOT NULL REFERENCES dbo.Products,
   SentEventId bigint NOT NULL REFERENCES dbo.DepartmentRequestEvents,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
   PRIMARY KEY(RequestId,ProductId,SentEventId));
END;
GO
CREATE OR ALTER VIEW dbo.DepartmentPickHolds AS
SELECT b.WarehouseId,p.LocationId,p.ProductId,SUM(p.Quantity) Quantity
FROM dbo.DepartmentBatchPicks p JOIN dbo.DepartmentBatches b ON p.BatchId=b.BatchId
WHERE b.State='PICKING' AND b.ExpiresAt>SYSUTCDATETIME()
GROUP BY b.WarehouseId,p.LocationId,p.ProductId;
GO
-- Preserve the meaning of Held (sales). Remove picked units from eligible supply.
CREATE OR ALTER VIEW dbo.SalesAvailability AS
SELECT WarehouseId,ProductId,CAST(SUM(Eligible) AS decimal(28,2)) Eligible,
 CAST(SUM(Held) AS decimal(28,2)) Held,CAST(SUM(Eligible-Held) AS decimal(28,2)) Available
FROM (
 SELECT s.WarehouseId,s.ProductId,s.Quantity-COALESCE(CONVERT(decimal(18,2),h.Quantity),0) Eligible,CAST(0 AS decimal(18,2)) Held
 FROM dbo.Stock s JOIN dbo.WarehouseLocations l ON s.LocationId=l.LocationId
 JOIN dbo.Products p ON s.ProductId=p.ProductId JOIN dbo.Warehouses w ON w.WarehouseId=s.WarehouseId
 LEFT JOIN dbo.DepartmentPickHolds h ON h.WarehouseId=s.WarehouseId AND h.LocationId=s.LocationId AND h.ProductId=s.ProductId
 WHERE l.IsActive=1 AND l.IsQuarantine=0 AND p.IsActive=1 AND w.IsActive=1
 UNION ALL
 SELECT o.WarehouseId,d.ProductId,0,r.Held FROM dbo.SalesReservations r
 JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId
 JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId WHERE r.Held>0
) items GROUP BY WarehouseId,ProductId;
GO
CREATE OR ALTER TRIGGER dbo.TR_Stock_ProtectPicks ON dbo.Stock AFTER UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted d JOIN dbo.DepartmentPickHolds h
    ON h.WarehouseId=d.WarehouseId AND h.ProductId=d.ProductId AND h.LocationId=d.LocationId
    LEFT JOIN inserted i ON i.WarehouseId=d.WarehouseId AND i.ProductId=d.ProductId AND i.LocationId=d.LocationId
    WHERE COALESCE(i.Quantity,0)<h.Quantity)
 THROW 53201,N'Ô đang giữ hàng cho đợt soạn nội bộ.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentIssues_ProtectPicks ON dbo.DepartmentIssues AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.DepartmentBatchPicks p ON p.RequestId=i.DepartmentRequestId
  JOIN dbo.DepartmentBatches b ON b.BatchId=p.BatchId WHERE b.State='PICKING' AND b.ExpiresAt>SYSUTCDATETIME())
 THROW 53202,N'Yêu cầu đã có người nhận soạn.',1;
END;
GO
-- Preserve old priority only for unchanged quantities and warehouse.
CREATE OR ALTER PROCEDURE dbo.SyncDepartmentQueue @id int AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @sent bigint=(SELECT MAX(EventId) FROM dbo.DepartmentRequestEvents WHERE RequestId=@id AND Action IN ('SUBMIT','SUBMITTED'));
 IF @sent IS NULL THROW 53204,'Missing submission.',1;
 DECLARE @kept TABLE(ProductId int,SentEventId bigint,Quantity decimal(18,2));
 ;WITH q AS (SELECT p.*,l.Quantity Need,COALESCE(SUM(p.Quantity) OVER(PARTITION BY p.ProductId ORDER BY p.SentEventId ROWS BETWEEN UNBOUNDED PRECEDING AND 1 PRECEDING),0) Prior
 FROM dbo.DepartmentQueueParts p JOIN dbo.DepartmentRequestLines l ON l.RequestId=p.RequestId AND l.ProductId=p.ProductId
 WHERE p.RequestId=@id)
 INSERT @kept SELECT ProductId,SentEventId,CASE WHEN Prior+Quantity<=Need THEN Quantity ELSE Need-Prior END FROM q WHERE Need>Prior;
 DELETE dbo.DepartmentQueueParts WHERE RequestId=@id;
 INSERT dbo.DepartmentQueueParts SELECT @id,ProductId,SentEventId,Quantity FROM @kept;
 INSERT dbo.DepartmentQueueParts
 SELECT @id,l.ProductId,@sent,l.Quantity-COALESCE(k.Qty,0) FROM dbo.DepartmentRequestLines l
 OUTER APPLY(SELECT SUM(Quantity) Qty FROM @kept WHERE ProductId=l.ProductId) k
 WHERE l.RequestId=@id AND l.Quantity>COALESCE(k.Qty,0);
END;
GO
-- Reuse the reviewed 028 posting code, including independent approval, lot, sales and replay checks.
-- The sibling procedure can run only within a caller-owned transaction and only on a reserved batch.
DECLARE @body nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.PostDepartmentIssue'));
IF @body IS NULL OR CHARINDEX('IF @@TRANCOUNT<>0 OR @RequestId IS NULL',@body)=0
 OR CHARINDEX('@RequestId uniqueidentifier,@DepartmentRequestId int',@body)=0
 OR CHARINDEX('PROCEDURE dbo.PostDepartmentIssue',@body)=0
 THROW 53203,'Unexpected 028 definition. Review before upgrading.',1;
SET @body=N'CREATE OR ALTER PROCEDURE dbo.PostDepartmentBatchItem @BatchId uniqueidentifier,'+
 SUBSTRING(@body,CHARINDEX('@RequestId uniqueidentifier,@DepartmentRequestId int',@body),LEN(@body));
SET @body=REPLACE(@body,'IF @@TRANCOUNT<>0 OR @RequestId IS NULL',N'IF @@TRANCOUNT=0 OR NOT EXISTS(
 SELECT 1 FROM dbo.DepartmentBatchPicks p JOIN dbo.DepartmentBatches b ON b.BatchId=p.BatchId
 WHERE p.BatchId=@BatchId AND b.ActorId=@ActorUserId AND p.IssueKey=@RequestId
 AND p.RequestId=@DepartmentRequestId AND b.State=''POSTED'') OR @RequestId IS NULL');
EXEC sys.sp_executesql @body;
COMMIT;
GO
