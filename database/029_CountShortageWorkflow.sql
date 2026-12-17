-- Count shortage investigation. Additive; enable CountShortages:Enabled only after verification.
SET NOCOUNT ON; SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.StockCheckRecounts','U') IS NULL OR OBJECT_ID('dbo.LockSalesStock','P') IS NULL
 THROW 52950,'Apply existing warehouse operations migrations first, in a fresh session.',1;
BEGIN TRANSACTION;
EXEC dbo.LockSalesStock;
DECLARE @statusConstraint sysname;
IF (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.StockChecks')
 AND name<>'CK_StockChecks_WorkflowStatus' AND CHARINDEX(N'[Status]',definition)>0)>1
  THROW 52950,'Review custom StockChecks status constraints before applying this migration.',1;
SELECT @statusConstraint=name FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.StockChecks')
 AND name<>'CK_StockChecks_WorkflowStatus' AND CHARINDEX(N'[Status]',definition)>0;
IF @statusConstraint IS NOT NULL
BEGIN
  DECLARE @dropStatus nvarchar(512)=N'ALTER TABLE dbo.StockChecks DROP CONSTRAINT '+QUOTENAME(@statusConstraint);
  EXEC sys.sp_executesql @dropStatus;
END;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.StockChecks') AND name='CK_StockChecks_WorkflowStatus')
BEGIN
 ALTER TABLE dbo.StockChecks WITH CHECK ADD CONSTRAINT CK_StockChecks_WorkflowStatus CHECK(Status IN('NEW','COUNTING','APPROVED','CLOSED','CANCELLED'));
END;
IF OBJECT_ID('dbo.CountShortageScopes','U') IS NULL
BEGIN
 CREATE TABLE dbo.CountShortageScopes(
  StockCheckId int NOT NULL PRIMARY KEY REFERENCES dbo.StockChecks(StockCheckId),
  RequiredAt datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE TABLE dbo.CountShortageCases(
  CaseId int IDENTITY NOT NULL PRIMARY KEY,
  CaseCode varchar(30) NOT NULL UNIQUE,
  StockCheckId int NOT NULL UNIQUE REFERENCES dbo.CountShortageScopes(StockCheckId),
  WarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),
  Status varchar(24) NOT NULL CHECK(Status IN('OPEN','INVESTIGATING','SUBMITTED','APPROVED','CLOSED','CANCELLED')),
  CreatedBy int NOT NULL REFERENCES dbo.Employees(EmployeeId),
  CreatedAt datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME(), UpdatedAt datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME(),
  AssignedTo int NULL REFERENCES dbo.Employees(EmployeeId),
  CauseCode varchar(32) NULL, Findings nvarchar(2000) NULL, Evidence nvarchar(1000) NULL,
  ResolutionCode varchar(32) NULL,
  ProposedBy int NULL REFERENCES dbo.Employees(EmployeeId), SubmittedAt datetime2(3) NULL,
  ApprovedBy int NULL REFERENCES dbo.Employees(EmployeeId), ApprovedAt datetime2(3) NULL,
  ReviewNote nvarchar(1000) NULL, ClosedAt datetime2(3) NULL,
  PostingId bigint NULL REFERENCES dbo.StockPostings(PostingId), Version rowversion NOT NULL,
  CONSTRAINT CK_CountShortage_Independent CHECK(ApprovedBy IS NULL OR (ProposedBy IS NOT NULL AND ApprovedBy<>ProposedBy)),
  CONSTRAINT CK_CountShortage_Proposal CHECK(Status NOT IN('SUBMITTED','APPROVED','CLOSED') OR
   (AssignedTo IS NOT NULL AND ProposedBy IS NOT NULL AND SubmittedAt IS NOT NULL AND
    CauseCode IS NOT NULL AND Findings IS NOT NULL AND Evidence IS NOT NULL AND LEN(LTRIM(RTRIM(Findings)))>0 AND LEN(LTRIM(RTRIM(Evidence)))>0 AND ResolutionCode IS NOT NULL)),
  CONSTRAINT CK_CountShortage_Approval CHECK(Status NOT IN('APPROVED','CLOSED') OR (ApprovedBy IS NOT NULL AND ApprovedAt IS NOT NULL)));
 CREATE INDEX IX_CountShortageCases_Warehouse ON dbo.CountShortageCases(WarehouseId,Status,CaseId DESC);
 CREATE TABLE dbo.CountShortageLines(
  CaseId int NOT NULL REFERENCES dbo.CountShortageCases(CaseId),
  StockCheckDetailId int NOT NULL REFERENCES dbo.StockCheckDetails(StockCheckDetailId),
  SystemQuantity decimal(18,2) NOT NULL CHECK(SystemQuantity>=0),
  ReportedQuantity decimal(18,2) NULL CHECK(ReportedQuantity>=0),
  ConfirmedQuantity decimal(18,2) NULL CHECK(ConfirmedQuantity>=0),
  CONSTRAINT PK_CountShortageLines PRIMARY KEY(CaseId,StockCheckDetailId));
 CREATE TABLE dbo.CountShortageEvents(
  EventId bigint IDENTITY NOT NULL PRIMARY KEY, CaseId int NOT NULL REFERENCES dbo.CountShortageCases(CaseId),
  EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId), Action varchar(40) NOT NULL,
  Note nvarchar(2000) NOT NULL, Payload nvarchar(max) NULL CHECK(Payload IS NULL OR ISJSON(Payload)=1),
  CreatedAt datetime2(3) NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE INDEX IX_CountShortageEvents_Case ON dbo.CountShortageEvents(CaseId,EventId);
END;
GO
CREATE OR ALTER PROCEDURE dbo.AssertCountShortageReady @StockCheckId int AS
BEGIN
 SET NOCOUNT ON;
 IF NOT EXISTS(SELECT 1 FROM dbo.CountShortageScopes WHERE StockCheckId=@StockCheckId) RETURN;
 IF NOT EXISTS(SELECT 1 FROM dbo.CountShortageCases WHERE StockCheckId=@StockCheckId)
 BEGIN
  IF EXISTS(SELECT 1 FROM dbo.StockCheckDetails d LEFT JOIN dbo.StockCheckRecounts r ON r.StockCheckDetailId=d.StockCheckDetailId
    WHERE d.StockCheckId=@StockCheckId AND COALESCE(r.Quantity,d.ActualQuantity)<d.SystemQuantity)
   THROW 52960,N'Cần mở và duyệt hồ sơ xử lý thiếu kiểm kê trước khi tiếp tục.',1;
  RETURN;
 END;
 DECLARE @case int;
 SELECT @case=CaseId FROM dbo.CountShortageCases WHERE StockCheckId=@StockCheckId AND Status IN('APPROVED','CLOSED');
 IF @case IS NULL THROW 52960,N'Hồ sơ thiếu kiểm kê chưa được duyệt.',1;
 IF EXISTS(SELECT 1 FROM dbo.StockCheckDetails d LEFT JOIN dbo.StockCheckRecounts r ON r.StockCheckDetailId=d.StockCheckDetailId
   LEFT JOIN dbo.CountShortageLines l ON l.StockCheckDetailId=d.StockCheckDetailId AND l.CaseId=@case
   WHERE d.StockCheckId=@StockCheckId AND (l.StockCheckDetailId IS NULL OR COALESCE(r.Quantity,d.ActualQuantity) IS NULL
    OR l.ConfirmedQuantity IS NULL OR l.SystemQuantity<>d.SystemQuantity OR l.ConfirmedQuantity<>COALESCE(r.Quantity,d.ActualQuantity)))
  OR EXISTS(SELECT 1 FROM dbo.CountShortageLines l JOIN dbo.StockCheckDetails d ON d.StockCheckDetailId=l.StockCheckDetailId
   WHERE l.CaseId=@case AND d.StockCheckId<>@StockCheckId)
  THROW 52961,N'Số kiểm kê đã khác phương án được duyệt. Cần đối chiếu lại hồ sơ.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_StockChecks_CountShortage ON dbo.StockChecks AFTER UPDATE AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @id int;
 DECLARE cases CURSOR LOCAL FAST_FORWARD FOR SELECT i.StockCheckId FROM inserted i
  JOIN dbo.CountShortageScopes s ON s.StockCheckId=i.StockCheckId WHERE i.Status IN('APPROVED','CLOSED');
 OPEN cases; FETCH NEXT FROM cases INTO @id;
 WHILE @@FETCH_STATUS=0 BEGIN EXEC dbo.AssertCountShortageReady @StockCheckId=@id; FETCH NEXT FROM cases INTO @id; END;
 CLOSE cases; DEALLOCATE cases;
 INSERT dbo.CountShortageEvents(CaseId,EmployeeId,Action,Note)
 SELECT c.CaseId,COALESCE(i.ApprovedByEmployeeId,i.CreatedBy),'CLOSED',N'Đã đóng kiểm kê không cần điều chỉnh tồn.'
 FROM inserted i JOIN dbo.CountShortageCases c ON c.StockCheckId=i.StockCheckId
 WHERE i.Status='CLOSED' AND c.Status='APPROVED' AND NOT EXISTS(SELECT 1 FROM dbo.StockAdjustments a WHERE a.StockCheckId=i.StockCheckId AND a.Status<>'REJECTED');
 UPDATE c SET Status='CLOSED',ClosedAt=SYSUTCDATETIME(),UpdatedAt=SYSUTCDATETIME()
 FROM dbo.CountShortageCases c JOIN inserted i ON i.StockCheckId=c.StockCheckId
 WHERE i.Status='CLOSED' AND c.Status='APPROVED' AND NOT EXISTS(SELECT 1 FROM dbo.StockAdjustments a WHERE a.StockCheckId=i.StockCheckId AND a.Status<>'REJECTED');
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_StockPostings_CountShortage ON dbo.StockPostings AFTER INSERT AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @id int;
 DECLARE cases CURSOR LOCAL FAST_FORWARD FOR SELECT a.StockCheckId FROM inserted i
  JOIN dbo.StockAdjustments a ON a.AdjustmentId=i.AdjustmentId JOIN dbo.CountShortageScopes s ON s.StockCheckId=a.StockCheckId;
 OPEN cases; FETCH NEXT FROM cases INTO @id;
 WHILE @@FETCH_STATUS=0 BEGIN EXEC dbo.AssertCountShortageReady @StockCheckId=@id; FETCH NEXT FROM cases INTO @id; END;
 CLOSE cases; DEALLOCATE cases;
 IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.StockAdjustments a ON a.AdjustmentId=i.AdjustmentId
  JOIN dbo.CountShortageCases c ON c.StockCheckId=a.StockCheckId WHERE c.Status='CLOSED' AND (c.PostingId IS NULL OR c.PostingId<>i.PostingId))
  THROW 52962,N'Hồ sơ đã đóng bằng một giao dịch khác.',1;
 INSERT dbo.CountShortageEvents(CaseId,EmployeeId,Action,Note)
 SELECT c.CaseId,i.PostedBy,'CLOSED',N'Đã ghi sổ điều chỉnh kiểm kê; mã ghi sổ '+CONVERT(nvarchar(30),i.PostingId)+N'.'
 FROM inserted i JOIN dbo.StockAdjustments a ON a.AdjustmentId=i.AdjustmentId JOIN dbo.CountShortageCases c ON c.StockCheckId=a.StockCheckId
 WHERE c.Status='APPROVED';
 UPDATE c SET Status='CLOSED',ClosedAt=SYSUTCDATETIME(),UpdatedAt=SYSUTCDATETIME(),PostingId=i.PostingId
 FROM dbo.CountShortageCases c JOIN dbo.StockAdjustments a ON a.StockCheckId=c.StockCheckId JOIN inserted i ON i.AdjustmentId=a.AdjustmentId
 WHERE c.Status='APPROVED';
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_CountShortageLines_Frozen ON dbo.CountShortageLines AFTER INSERT,UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM (SELECT CaseId FROM inserted UNION SELECT CaseId FROM deleted) x
  JOIN dbo.CountShortageCases c ON c.CaseId=x.CaseId WHERE c.Status IN('SUBMITTED','APPROVED','CLOSED','CANCELLED'))
  THROW 52963,N'Phương án đã gửi duyệt hoặc đóng; cần trả về xác minh trước khi sửa số đối chiếu.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_CountShortageEvents_Immutable ON dbo.CountShortageEvents INSTEAD OF UPDATE,DELETE AS
BEGIN
 THROW 52964,N'Lịch sử xử lý thiếu kiểm kê không được sửa hoặc xóa.',1;
END;
GO
COMMIT;
