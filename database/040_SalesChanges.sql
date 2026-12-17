SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.ProtectedBinQuantities') IS NULL THROW 54000,'Apply 039 before 040.',1;
IF OBJECT_ID('dbo.SalesDecisions') IS NULL
BEGIN
 CREATE TABLE dbo.SalesDecisions(DecisionId int IDENTITY PRIMARY KEY,SalesOrderId int NOT NULL REFERENCES dbo.SalesOrders,
  Kind varchar(12) NOT NULL CHECK(Kind IN('REDUCE','PRICE','ADDRESS')),LineId int NULL,Quantity decimal(18,2) NULL,DeliveryId int NULL REFERENCES dbo.Deliveries,
  OldAddress nvarchar(500) NULL,NewAddress nvarchar(500) NULL,Snapshot char(64) NULL,Reason nvarchar(300) NOT NULL,
  RequestedBy int NOT NULL REFERENCES dbo.Users,RequestedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  Accepted bit NULL,DecidedBy int NULL REFERENCES dbo.Users,DecidedAt datetime2 NULL);
 CREATE UNIQUE INDEX UX_SalesDecisions_Line ON dbo.SalesDecisions(LineId) WHERE Accepted IS NULL AND Kind='REDUCE';
 CREATE UNIQUE INDEX UX_SalesDecisions_Trip ON dbo.SalesDecisions(DeliveryId) WHERE Accepted IS NULL AND Kind='ADDRESS';
 CREATE INDEX IX_SalesDecisions_Order ON dbo.SalesDecisions(SalesOrderId,Kind,DecisionId);
END;
GO
-- Unreserved lines have no SalesReservations row. Keep reductions visible without creating a fake hold.
CREATE OR ALTER VIEW dbo.SalesLineProgress AS
SELECT d.SalesOrderDetailId,d.SalesOrderId,d.ProductId,o.WarehouseId,d.Quantity,
    CAST(ISNULL(x.Exported,0) AS decimal(18,2)) Exported,CAST(ISNULL(g.Delivered,0) AS decimal(18,2)) Delivered,
    ISNULL(r.Held,0) Held, CAST(COALESCE(r.Cancelled,q.Cancelled,0) AS decimal(18,2)) Cancelled
FROM dbo.SalesOrderDetails d JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId
OUTER APPLY (SELECT SUM(s.Quantity) Cancelled FROM dbo.SalesDecisions s
 WHERE s.Kind='REDUCE' AND s.Accepted=1 AND s.LineId=d.SalesOrderDetailId) q
LEFT JOIN dbo.SalesReservations r ON r.SalesOrderDetailId=d.SalesOrderDetailId
OUTER APPLY (SELECT SUM(e.Quantity) Exported FROM dbo.ExportDetails e JOIN dbo.StockPostings p ON p.ExportId=e.ExportId
             WHERE e.SalesOrderDetailId=d.SalesOrderDetailId) x
OUTER APPLY (SELECT SUM(t.Quantity) Delivered FROM dbo.ExportDetails e JOIN dbo.DeliveryDetails t ON t.ExportDetailId=e.ExportDetailId
             JOIN dbo.Deliveries h ON h.DeliveryId=t.DeliveryId WHERE e.SalesOrderDetailId=d.SalesOrderDetailId AND h.DeliveryStatus='DELIVERED') g;

GO
CREATE OR ALTER TRIGGER dbo.TR_Reservations_PreviousReduction ON dbo.SalesReservations AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 UPDATE r SET Cancelled=q.Total FROM dbo.SalesReservations r JOIN inserted i ON i.SalesOrderDetailId=r.SalesOrderDetailId
 CROSS APPLY (SELECT SUM(c.Quantity) Total FROM dbo.SalesDecisions c WHERE c.LineId=r.SalesOrderDetailId AND c.Kind='REDUCE' AND c.Accepted=1) q
 WHERE i.Cancelled<q.Total;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_Posting_SalesLimits ON dbo.StockPostings AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted s JOIN dbo.ExportDetails d ON d.ExportId=s.ExportId
           JOIN dbo.SalesLineProgress p ON p.SalesOrderDetailId=d.SalesOrderDetailId WHERE p.Exported+p.Cancelled>p.Quantity)
    THROW 54001,N'Vượt phần được xuất sau khi khách giảm số lượng.',1;
 IF EXISTS(SELECT 1 FROM inserted s JOIN dbo.ReturnDetails d ON d.SalesReturnId=s.SalesReturnId
   WHERE (SELECT SUM(r.Quantity) FROM dbo.ReturnDetails r JOIN dbo.StockPostings sp ON sp.SalesReturnId=r.SalesReturnId WHERE r.ExportDetailId=d.ExportDetailId)>
      ISNULL((SELECT SUM(t.Quantity) FROM dbo.DeliveryDetails t JOIN dbo.Deliveries h ON h.DeliveryId=t.DeliveryId WHERE t.ExportDetailId=d.ExportDetailId AND h.DeliveryStatus='DELIVERED'),0))
    THROW 54002,N'Không thể nhận khách trả vượt phần đã ký nhận.',1;
END;
GO
COMMIT;
GO
