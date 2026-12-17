SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.DepartmentWarehouseReviewers') IS NULL THROW 53600,'Apply 035 before 036.',1;
IF OBJECT_ID('dbo.DispatchNotes') IS NULL
BEGIN
 CREATE TABLE dbo.DispatchNotes(
    NoteId int IDENTITY PRIMARY KEY,Kind varchar(16) NOT NULL CHECK(Kind IN('request','sale','transfer','delivery')),
    DocumentId int NOT NULL,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
    ActorId int NOT NULL REFERENCES dbo.Users,Step varchar(16) NOT NULL,
    Note nvarchar(400) NOT NULL,DueAt datetime2 NULL,WrittenAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE INDEX IX_DispatchDocument ON dbo.DispatchNotes(Kind,DocumentId,NoteId DESC);
END;
GO
CREATE OR ALTER VIEW dbo.DispatchQueue AS
WITH jobs AS(
 SELECT n.*,ROW_NUMBER() OVER(PARTITION BY Kind,DocumentId ORDER BY NoteId DESC) seq,
    SUM(CASE WHEN Step='FAILED' THEN 1 ELSE 0 END) OVER(PARTITION BY Kind,DocumentId) Attempts
 FROM dbo.DispatchNotes n)
SELECT j.NoteId,j.Kind,j.DocumentId,j.WarehouseId,j.Step,j.Note,j.DueAt,j.Attempts,j.WrittenAt,u.UserName,
 COALESCE(r.RequestCode,s.OrderCode,t.TransferCode,d.DeliveryCode) Code,ISNULL(d.ExportId,j.DocumentId) LinkId
FROM jobs j JOIN dbo.Users u ON u.UserId=j.ActorId
LEFT JOIN dbo.DepartmentRequests r ON j.Kind='request' AND j.DocumentId=r.RequestId AND r.Status IN('APPROVED','PARTIALLY_ISSUED')
LEFT JOIN dbo.SalesOrders s ON j.Kind='sale' AND j.DocumentId=s.SalesOrderId AND s.Status IN('NEW','APPROVED','PREPARING')
LEFT JOIN dbo.StockTransfers t ON j.Kind='transfer' AND j.DocumentId=t.TransferId AND t.Status='IN_TRANSIT'
LEFT JOIN dbo.Deliveries d ON j.Kind='delivery' AND j.DocumentId=d.DeliveryId AND d.DeliveryStatus='FAILED'
WHERE j.seq=1 AND COALESCE(r.RequestCode,s.OrderCode,t.TransferCode,d.DeliveryCode) IS NOT NULL;
GO
COMMIT;
GO
