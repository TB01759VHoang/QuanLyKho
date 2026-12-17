SET XACT_ABORT ON;
SET NOCOUNT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.DepartmentBatches') IS NULL THROW 53300,'Apply 032 before 033.',1;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.DepartmentReviewContext') IS NULL
BEGIN
 CREATE TABLE dbo.DepartmentReviewContext(
   EventId bigint PRIMARY KEY REFERENCES dbo.DepartmentRequestEvents,Kind varchar(16) NOT NULL,
   WarehouseId int NOT NULL REFERENCES dbo.Warehouses,Purpose nvarchar(500) NOT NULL,
   Explanation nvarchar(450) NULL);
 ALTER TABLE dbo.DepartmentRevisionLines ADD Suggested decimal(18,2) NULL CHECK(Suggested>0),Instruction nvarchar(200) NULL;
 CREATE TABLE dbo.DepartmentDelegations(
   DelegationId bigint IDENTITY PRIMARY KEY,DepartmentId int NOT NULL REFERENCES dbo.Departments,
   Reviewer int NOT NULL REFERENCES dbo.Users,AssignedBy int NOT NULL REFERENCES dbo.Users,
   CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),ExpiresAt datetime2 NOT NULL,
   Reason nvarchar(300) NOT NULL,RevokedAt datetime2 NULL,RevokedBy int NULL REFERENCES dbo.Users);
 CREATE TABLE dbo.DepartmentReceiptCases(
   CaseId int IDENTITY PRIMARY KEY,IssueId int NOT NULL REFERENCES dbo.DepartmentIssues,
   LineId int NOT NULL REFERENCES dbo.DepartmentRequestLines,Expected decimal(18,2) NOT NULL,
   Actual decimal(18,2) NOT NULL CHECK(Actual>=0),Reason nvarchar(450) NOT NULL,
   Reporter int NOT NULL REFERENCES dbo.Users,ReportedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
   ResolvedBy int NULL REFERENCES dbo.Users,ResolvedAt datetime2 NULL,Resolution nvarchar(450) NULL);
 CREATE UNIQUE INDEX UX_DepartmentReceiptCases_Open ON dbo.DepartmentReceiptCases(IssueId,LineId) WHERE ResolvedAt IS NULL;
 CREATE TABLE dbo.DepartmentLegacyReceipts(
   IssueId int PRIMARY KEY REFERENCES dbo.DepartmentIssues,
   CheckedBy int NULL REFERENCES dbo.Users,CheckedAt datetime2 NULL,Evidence nvarchar(450) NULL);
 INSERT dbo.DepartmentLegacyReceipts(IssueId)
 SELECT i.IssueId FROM dbo.DepartmentIssues i JOIN dbo.StockPostings p ON p.DepartmentIssueId=i.IssueId
 WHERE NOT EXISTS(SELECT 1 FROM dbo.DepartmentHandoffs h WHERE h.IssueId=i.IssueId);
END;
GO
CREATE OR ALTER VIEW dbo.DepartmentReviewers AS
SELECT DISTINCT u.UserId,e.DepartmentId
FROM dbo.Users u JOIN dbo.Employees e ON u.EmployeeId=e.EmployeeId
JOIN dbo.UserRoles ur ON ur.UserId=u.UserId JOIN dbo.RolePermissions rp ON ur.RoleId=rp.RoleId
JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
WHERE e.IsActive=1 AND u.IsActive=1 AND p.PermissionCode='DEPARTMENT_REQUEST_APPROVE';
GO
CREATE OR ALTER VIEW dbo.DepartmentEligibleReviewers AS
SELECT UserId,DepartmentId FROM dbo.DepartmentReviewers WHERE DepartmentId IS NOT NULL
UNION
SELECT r.UserId,d.DepartmentId FROM dbo.DepartmentReviewers r JOIN dbo.DepartmentDelegations d ON d.Reviewer=r.UserId
WHERE d.RevokedAt IS NULL AND d.ExpiresAt>SYSUTCDATETIME();
GO
COMMIT;
GO
