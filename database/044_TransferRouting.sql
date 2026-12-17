SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.SourcingActions') IS NULL THROW 54400,'Apply 043 before 044.',1;
IF OBJECT_ID('dbo.TransferRoutes') IS NULL
BEGIN
 CREATE TABLE dbo.TransferRoutes(RouteId int IDENTITY PRIMARY KEY,TransferDetailId int NOT NULL REFERENCES dbo.StockTransferDetails,
   PreviousBin int NOT NULL REFERENCES dbo.WarehouseLocations,NewBin int NOT NULL REFERENCES dbo.WarehouseLocations,
   ProposedBy int NOT NULL REFERENCES dbo.Users,Reason nvarchar(250) NOT NULL,ProposedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
   ConfirmedBy int NULL REFERENCES dbo.Users,Accepted bit NULL,ConfirmedAt datetime2 NULL,CHECK(NewBin<>PreviousBin));
 CREATE UNIQUE INDEX UX_TransferRoutes_Open ON dbo.TransferRoutes(TransferDetailId) WHERE Accepted IS NULL;
 CREATE TABLE dbo.TransferActualBins(TransferReceiptId int NOT NULL REFERENCES dbo.TransferReceipts,
    TransferDetailId int NOT NULL REFERENCES dbo.StockTransferDetails,LocationId int NOT NULL REFERENCES dbo.WarehouseLocations,
    PRIMARY KEY(TransferReceiptId,TransferDetailId));
END;
GO
CREATE OR ALTER VIEW dbo.ActiveDestinations AS
SELECT d.TransferId,d.TransferDetailId,d.ToWarehouseId,COALESCE(lastRoute.NewBin,d.ToLocationId) LocationId
FROM dbo.StockTransferDetails d
OUTER APPLY(SELECT TOP 1 NewBin FROM dbo.TransferRoutes q WHERE q.TransferDetailId=d.TransferDetailId AND q.Accepted=1 ORDER BY q.RouteId DESC) lastRoute;
GO
CREATE OR ALTER TRIGGER dbo.TR_ReceiveActualBin ON dbo.TransferReceiptDetails AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.TransferRoutes r ON r.TransferDetailId=i.TransferDetailId AND r.Accepted IS NULL WHERE i.Quantity>0)
   THROW 54401,N'Chờ kho đích xác nhận đổi ô nhận.',1;
 INSERT dbo.TransferActualBins(TransferReceiptId,TransferDetailId,LocationId)
 SELECT d.TransferReceiptId,d.TransferDetailId,b.LocationId FROM inserted d JOIN dbo.ActiveDestinations b ON b.TransferDetailId=d.TransferDetailId
 WHERE d.Quantity>0;
END;
GO
DECLARE @view nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.StockHistory'));
IF CHARINDEX('dbo.TransferActualBins',@view)=0
BEGIN
 IF CHARINDEX('d.TransferDetailId,l.ToWarehouseId,l.ToLocationId,l.ProductId',@view)=0
 OR CHARINDEX('JOIN dbo.StockTransferDetails l ON l.TransferDetailId=d.TransferDetailId',@view)=0
 OR CHARINDEX('VIEW dbo.StockHistory',@view)=0 THROW 54402,'Review StockHistory before routing.',1;
 SET @view=N'CREATE OR ALTER '+SUBSTRING(@view,CHARINDEX('VIEW dbo.StockHistory',@view),LEN(@view));
 SET @view=REPLACE(@view,'d.TransferDetailId,l.ToWarehouseId,l.ToLocationId,l.ProductId',
   'd.TransferDetailId,l.ToWarehouseId,ISNULL(b.LocationId,l.ToLocationId),l.ProductId');
 SET @view=REPLACE(@view,'JOIN dbo.StockTransferDetails l ON l.TransferDetailId=d.TransferDetailId',
   'JOIN dbo.StockTransferDetails l ON l.TransferDetailId=d.TransferDetailId
    LEFT JOIN dbo.TransferActualBins b ON b.TransferDetailId=d.TransferDetailId AND b.TransferReceiptId=d.TransferReceiptId');
 EXEC sys.sp_executesql @view;
END;
GO
COMMIT;
GO
