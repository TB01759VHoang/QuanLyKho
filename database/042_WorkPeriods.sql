SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.ExchangeOrders') IS NULL THROW 54200,'Apply 041 before 042.',1;
IF OBJECT_ID('dbo.IssueAssistance') IS NULL
BEGIN
 CREATE TABLE dbo.IssueAssistance(GrantId int IDENTITY PRIMARY KEY,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
   Helper int NOT NULL REFERENCES dbo.Users,AssignedBy int NOT NULL REFERENCES dbo.Users,StartsAt datetime2 NOT NULL,EndsAt datetime2 NOT NULL,
   Reason nvarchar(250) NOT NULL,RevokedAt datetime2 NULL,RevokedBy int NULL REFERENCES dbo.Users,CHECK(StartsAt<EndsAt));
 CREATE TABLE dbo.StockShifts(ShiftId int IDENTITY PRIMARY KEY,Code nvarchar(40) NOT NULL,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
   StartsAt datetime2 NOT NULL,EndsAt datetime2 NOT NULL,Actor int NOT NULL REFERENCES dbo.Users,CHECK(StartsAt<EndsAt),UNIQUE(WarehouseId,Code));
 CREATE TABLE dbo.BookClosings(ClosingId int IDENTITY PRIMARY KEY,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,EndExclusive datetime2 NOT NULL,
   Actor int NOT NULL REFERENCES dbo.Users,Reason nvarchar(250) NOT NULL,ClosedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),UNIQUE(WarehouseId,EndExclusive));
 CREATE TABLE dbo.LockedPostings(PostingId bigint NOT NULL REFERENCES dbo.StockPostings,ClosingId int NOT NULL REFERENCES dbo.BookClosings,PRIMARY KEY(ClosingId,PostingId));
 CREATE TABLE dbo.BookCorrections(CorrectionId int IDENTITY PRIMARY KEY,SourcePosting bigint NOT NULL REFERENCES dbo.StockPostings,
    WarehouseId int NOT NULL REFERENCES dbo.Warehouses,ProductId int NOT NULL REFERENCES dbo.Products,LocationId int NOT NULL REFERENCES dbo.WarehouseLocations,
    Delta decimal(18,2) NOT NULL CHECK(Delta<>0),Actor int NOT NULL REFERENCES dbo.Users,
    Reason nvarchar(250) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
    ApprovedBy int NULL REFERENCES dbo.Users,DocumentId int NULL REFERENCES dbo.StockAdjustments,
    Attempt uniqueidentifier UNIQUE NOT NULL, CHECK(ApprovedBy IS NULL OR ApprovedBy<>Actor));
END;
DECLARE @roles TABLE(RoleName nvarchar(50),PermissionCode varchar(50),PermissionName nvarchar(100));
INSERT @roles VALUES(N'Kế toán đối soát','STOCK_AUDIT_READ',N'Đọc sổ và đối soát theo kho'),
 (N'Tài xế theo chuyến','ASSIGNED_DRIVE',N'Giao chuyến được phân công');
INSERT dbo.Permissions(PermissionCode,PermissionName) SELECT PermissionCode,PermissionName FROM @roles t WHERE NOT EXISTS(SELECT 1 FROM dbo.Permissions p WHERE p.PermissionCode=t.PermissionCode);
DECLARE @fresh TABLE(RoleId int,RoleName nvarchar(50));
INSERT dbo.Roles(RoleName) OUTPUT inserted.RoleId,inserted.RoleName INTO @fresh
 SELECT RoleName FROM @roles t WHERE NOT EXISTS(SELECT 1 FROM dbo.Roles r WHERE r.RoleName=t.RoleName);
INSERT dbo.RolePermissions(RoleId,PermissionId) SELECT f.RoleId,p.PermissionId FROM @fresh f JOIN @roles t ON t.RoleName=f.RoleName
 JOIN dbo.Permissions p ON p.PermissionCode=t.PermissionCode;
GO
CREATE OR ALTER VIEW dbo.IssueWarehouseScope AS
SELECT u.UserId,w.WarehouseId FROM dbo.WarehouseEmployees w JOIN dbo.Users u ON u.EmployeeId=w.EmployeeId
UNION
SELECT Helper,WarehouseId FROM dbo.IssueAssistance WHERE StartsAt<=SYSUTCDATETIME() AND EndsAt>SYSUTCDATETIME() AND RevokedAt IS NULL;
GO
-- Apply the same time-bounded grant at posting, including the nested batch procedure.
DECLARE @name sysname='PostDepartmentIssue',@body nvarchar(max);
WHILE @name IS NOT NULL
BEGIN
 SET @body=OBJECT_DEFINITION(OBJECT_ID('dbo.'+@name));
 IF @body IS NULL OR CHARINDEX('PROCEDURE dbo.'+@name,@body)=0 THROW 54201,'Missing issue posting code.',1;
 IF CHARINDEX('dbo.WarehouseEmployees WHERE EmployeeId=@employee AND WarehouseId=@warehouse',@body)>0
 BEGIN
  SET @body=N'CREATE OR ALTER '+SUBSTRING(@body,CHARINDEX('PROCEDURE dbo.'+@name,@body),LEN(@body));
  SET @body=REPLACE(@body,'dbo.WarehouseEmployees WHERE EmployeeId=@employee AND WarehouseId=@warehouse',
         'dbo.IssueWarehouseScope WHERE UserId=@ActorUserId AND WarehouseId=@warehouse');
  EXEC sys.sp_executesql @body;
 END
 ELSE IF CHARINDEX('dbo.IssueWarehouseScope WHERE UserId=@ActorUserId',@body)=0 THROW 54202,'Check issue scope before upgrade.',1;
 SET @name=CASE WHEN @name='PostDepartmentIssue' THEN 'PostDepartmentBatchItem' END;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_StockPostings_LockedPeriod ON dbo.StockPostings AFTER INSERT,UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM inserted s JOIN dbo.StockHistory h ON h.PostingId=s.PostingId JOIN dbo.BookClosings c
   ON c.WarehouseId=h.WarehouseId AND s.PostedAt<c.EndExclusive)
 OR EXISTS(SELECT 1 FROM deleted s JOIN dbo.LockedPostings p ON p.PostingId=s.PostingId)
 OR EXISTS(SELECT 1 FROM deleted s JOIN dbo.StockHistory h ON h.PostingId=s.PostingId JOIN dbo.BookClosings c
   ON c.WarehouseId=h.WarehouseId AND s.PostedAt<c.EndExclusive)
   THROW 54203,N'Kỳ đã khóa. Hãy lập điều chỉnh trong kỳ đang mở.',1;
END;
GO
COMMIT;
GO
