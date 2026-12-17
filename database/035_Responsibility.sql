-- The original requester and all historical events remain immutable.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.DepartmentReviewContext') IS NULL THROW 53510,'Apply 033 first.',1;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.DepartmentSuccessions') IS NULL
BEGIN
 CREATE TABLE dbo.DepartmentSuccessions(
   SuccessionId int IDENTITY PRIMARY KEY,RequestId int NOT NULL REFERENCES dbo.DepartmentRequests,
   PreviousUserId int NOT NULL REFERENCES dbo.Users,OwnerId int NOT NULL REFERENCES dbo.Users,
   AssignedBy int NOT NULL REFERENCES dbo.Users,AssignedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
   CHECK(OwnerId<>PreviousUserId));
 CREATE INDEX IX_DepartmentSuccessions ON dbo.DepartmentSuccessions(RequestId,SuccessionId DESC);
 CREATE TABLE dbo.WarehouseReviewShifts(
   ShiftId int IDENTITY PRIMARY KEY,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
   ReviewerId int NOT NULL REFERENCES dbo.Users,AssignedBy int NOT NULL REFERENCES dbo.Users,
   StartsAt datetime2 NOT NULL,EndsAt datetime2 NOT NULL,Reason nvarchar(300) NOT NULL,
   RevokedAt datetime2 NULL,RevokedBy int NULL REFERENCES dbo.Users,CHECK(EndsAt>StartsAt));
END;
GO
CREATE OR ALTER VIEW dbo.DepartmentWarehouseReviewers AS
SELECT u.UserId,w.WarehouseId FROM dbo.Users u JOIN dbo.WarehouseEmployees w ON w.EmployeeId=u.EmployeeId
UNION
SELECT ReviewerId,WarehouseId FROM dbo.WarehouseReviewShifts
WHERE RevokedAt IS NULL AND StartsAt<=SYSUTCDATETIME() AND SYSUTCDATETIME()<EndsAt;
GO
CREATE OR ALTER VIEW dbo.DepartmentOwners AS
SELECT r.RequestId,r.DepartmentId,r.CreatedByUserId,ISNULL(a.OwnerId,r.CreatedByUserId) OwnerId,r.Status
FROM dbo.DepartmentRequests r OUTER APPLY(SELECT TOP(1) OwnerId FROM dbo.DepartmentSuccessions s WHERE s.RequestId=r.RequestId ORDER BY s.SuccessionId DESC) a;
GO
CREATE OR ALTER VIEW dbo.DepartmentOutstanding AS
SELECT r.RequestId,r.OwnerId,r.DepartmentId
FROM dbo.DepartmentOwners r WHERE r.Status IN('DRAFT','SUBMITTED','DEPARTMENT_APPROVED','APPROVED','PARTIALLY_ISSUED')
 OR EXISTS(SELECT 1 FROM dbo.DepartmentIssues i
     WHERE i.DepartmentRequestId=r.RequestId
     AND NOT EXISTS(SELECT 1 FROM dbo.DepartmentHandoffs h WHERE h.IssueId=i.IssueId)
     AND NOT EXISTS(SELECT 1 FROM dbo.DepartmentLegacyReceipts h WHERE h.IssueId=i.IssueId AND h.CheckedAt IS NOT NULL));
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentHandoffs_Validate ON dbo.DepartmentHandoffs AFTER INSERT,UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted) THROW 53002,'Acknowledgements are immutable.',1;
 IF EXISTS(SELECT 1 FROM inserted h JOIN dbo.DepartmentIssues i ON i.IssueId=h.IssueId
     JOIN dbo.DepartmentOwners r ON r.RequestId=i.DepartmentRequestId
     WHERE r.OwnerId<>h.ReceiverUserId OR NOT EXISTS(SELECT 1 FROM dbo.StockPostings s WHERE s.DepartmentIssueId=i.IssueId)
        OR EXISTS(SELECT 1 FROM dbo.DepartmentReceiptCases c WHERE c.IssueId=i.IssueId AND c.ResolvedAt IS NULL))
   THROW 53003,'Only the assigned receiver can acknowledge a posted issue without an open discrepancy.',1;
END;
GO
COMMIT;
GO
