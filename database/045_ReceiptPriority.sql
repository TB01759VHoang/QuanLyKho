SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.TransferRoutes') IS NULL THROW 54500,'Apply 044 before 045.',1;
IF OBJECT_ID('dbo.InspectionNotes') IS NULL
 CREATE TABLE dbo.InspectionNotes(ImportId int NOT NULL REFERENCES dbo.ImportReceipts,Inspector int NOT NULL REFERENCES dbo.Users,
   Draft nvarchar(max) NOT NULL CHECK(ISJSON(Draft)=1),ReportedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),PRIMARY KEY(ImportId,Inspector));
GO
CREATE OR ALTER VIEW dbo.ReceiptPriority AS
SELECT t.ImportId,t.WarehouseId,COUNT(DISTINCT r.RequestId) Affected,MIN(o.NeededOn) NeededOn,
 ISNULL(MAX(CASE WHEN u.UntilUtc>SYSUTCDATETIME() THEN 1 ELSE 0 END),0) Urgent,
 CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.InspectionNotes n WHERE n.ImportId=t.ImportId) THEN 1 ELSE 0 END) Blocked
FROM dbo.WaitingReceipts t LEFT JOIN dbo.DepartmentRequestLines l ON t.ProductId=l.ProductId
LEFT JOIN dbo.DepartmentRequests r ON r.RequestId=l.RequestId AND r.WarehouseId=t.WarehouseId AND r.Status IN ('APPROVED','PARTIALLY_ISSUED')
 AND l.Quantity>ISNULL((SELECT SUM(i.Quantity) FROM dbo.DepartmentIssueLines i JOIN dbo.StockPostings s ON s.DepartmentIssueId=i.IssueId WHERE i.RequestLineId=l.LineId),0)
LEFT JOIN dbo.DepartmentOptions o ON o.RequestId=r.RequestId
OUTER APPLY(SELECT TOP(1) p.UntilUtc FROM dbo.DepartmentPriorities p WHERE p.RequestId=r.RequestId ORDER BY p.PriorityId DESC) u
GROUP BY t.ImportId,t.WarehouseId;
GO
COMMIT;
GO
