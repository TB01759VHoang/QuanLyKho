SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.SalesDecisions') IS NULL THROW 54100,'Apply 040 before 041.',1;
IF OBJECT_ID('dbo.FailedReturns') IS NULL
BEGIN
 CREATE TABLE dbo.FailedReturns(DeliveryId int PRIMARY KEY REFERENCES dbo.Deliveries,
   AdjustmentId int UNIQUE NOT NULL REFERENCES dbo.StockAdjustments,Actor int NOT NULL REFERENCES dbo.Users,
   PostKey uniqueidentifier NOT NULL UNIQUE DEFAULT NEWID(),CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE TABLE dbo.ExchangeOrders(ExportId int PRIMARY KEY REFERENCES dbo.ExportReceipts,
   ReturnDetailId int NOT NULL REFERENCES dbo.ReturnDetails,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
   Actor int NOT NULL REFERENCES dbo.Users,Reason nvarchar(250) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE TABLE dbo.SupplierExchanges(EntryId int IDENTITY PRIMARY KEY,PurchaseReturnDetailId int NOT NULL REFERENCES dbo.PurchaseReturnDetails,
   Actor int NOT NULL REFERENCES dbo.Users,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),Due date NOT NULL,
   Confirmation nvarchar(250) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE TABLE dbo.ReturnTripSources(SalesReturnId int PRIMARY KEY REFERENCES dbo.SalesReturns,DeliveryId int NOT NULL REFERENCES dbo.Deliveries);
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_PostReturnTrip ON dbo.StockPostings AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted s JOIN dbo.ReturnTripSources j ON j.SalesReturnId=s.SalesReturnId
    JOIN dbo.ReturnDetails d ON d.SalesReturnId=j.SalesReturnId WHERE
   (SELECT SUM(r.Quantity) FROM dbo.ReturnDetails r JOIN dbo.StockPostings sp ON sp.SalesReturnId=r.SalesReturnId
       JOIN dbo.ReturnTripSources k ON k.SalesReturnId=r.SalesReturnId WHERE r.ExportDetailId=d.ExportDetailId AND k.DeliveryId=j.DeliveryId)>
   COALESCE((SELECT SUM(t.Quantity) FROM dbo.DeliveryDetails t JOIN dbo.Deliveries h ON h.DeliveryId=t.DeliveryId
        WHERE t.DeliveryId=j.DeliveryId AND t.ExportDetailId=d.ExportDetailId AND h.DeliveryStatus='DELIVERED'),0))
    THROW 54002,N'Số trả vượt lượng khách ký nhận trong chuyến giao.',1;
 IF EXISTS(SELECT 1 FROM inserted s JOIN dbo.ExchangeOrders x ON x.ExportId=s.ExportId
    JOIN dbo.ReturnDetails r ON r.ReturnDetailId=x.ReturnDetailId
    WHERE EXISTS(SELECT 1 FROM dbo.ExportDetails d WHERE d.ExportId=x.ExportId AND d.ProductId<>r.ProductId)
        OR (SELECT SUM(d.Quantity) FROM dbo.ExportDetails d WHERE d.ExportId=x.ExportId)<>x.Quantity)
    THROW 54001,N'Phiếu cấp bù không khớp hàng trả.',1;
END;
GO
COMMIT;
GO
