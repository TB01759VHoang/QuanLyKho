-- Internal department requests. Apply after 011 on a verified backup/copy first.
-- Does not enable lot tracking or alter the native PostStockDocument dispatcher.
SET NOCOUNT ON; SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.SalesAvailability','V') IS NULL OR COL_LENGTH('dbo.StockPostings','TransferReceiptId') IS NULL
 THROW 52800,'Fresh session and migrations through 011 required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 52801,'Cannot lock stock for department installation.',1;
IF OBJECT_ID('dbo.DepartmentRequests','U') IS NULL
BEGIN
 CREATE SEQUENCE dbo.DepartmentRequestSequence AS bigint START WITH 1 INCREMENT BY 1;
 CREATE TABLE dbo.DepartmentRequests(
  RequestId int IDENTITY PRIMARY KEY,RequestCode varchar(40) NOT NULL UNIQUE,
  DepartmentId int NOT NULL REFERENCES dbo.Departments(DepartmentId),WarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),
  CreatedByUserId int NOT NULL REFERENCES dbo.Users(UserId),Purpose nvarchar(500) NOT NULL CHECK(LEN(LTRIM(RTRIM(Purpose)))>0),
  Status varchar(24) NOT NULL CHECK(Status IN('DRAFT','SUBMITTED','DEPARTMENT_APPROVED','APPROVED','PARTIALLY_ISSUED','COMPLETED','REJECTED','CANCELLED')),
  CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),DepartmentApprovedByUserId int NULL REFERENCES dbo.Users(UserId),
  WarehouseApprovedByUserId int NULL REFERENCES dbo.Users(UserId),Version rowversion NOT NULL);
 CREATE INDEX IX_DepartmentRequests_Department ON dbo.DepartmentRequests(DepartmentId,Status,RequestId);
 CREATE INDEX IX_DepartmentRequests_Warehouse ON dbo.DepartmentRequests(WarehouseId,Status,RequestId);
 CREATE TABLE dbo.DepartmentRequestLines(
  LineId int IDENTITY PRIMARY KEY,RequestId int NOT NULL REFERENCES dbo.DepartmentRequests(RequestId),
  ProductId int NOT NULL REFERENCES dbo.Products(ProductId),Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
  UNIQUE(RequestId,ProductId),UNIQUE(LineId,RequestId,ProductId));
 CREATE TABLE dbo.DepartmentRequestEvents(
  EventId bigint IDENTITY PRIMARY KEY,RequestId int NOT NULL REFERENCES dbo.DepartmentRequests(RequestId),
  ActorUserId int NOT NULL REFERENCES dbo.Users(UserId),Action varchar(30) NOT NULL,
  Note nvarchar(500) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 CREATE TABLE dbo.DepartmentIssues(
  IssueId int IDENTITY PRIMARY KEY,DepartmentRequestId int NOT NULL REFERENCES dbo.DepartmentRequests(RequestId),
  RequestId uniqueidentifier NOT NULL UNIQUE,ActorUserId int NOT NULL REFERENCES dbo.Users(UserId),
  PayloadHash binary(32) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),UNIQUE(IssueId,DepartmentRequestId));
 CREATE TABLE dbo.DepartmentIssueLines(
  IssueLineId int IDENTITY PRIMARY KEY,IssueId int NOT NULL,DepartmentRequestId int NOT NULL,RequestLineId int NOT NULL,
  WarehouseId int NOT NULL,LocationId int NOT NULL,ProductId int NOT NULL,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
  FOREIGN KEY(IssueId,DepartmentRequestId) REFERENCES dbo.DepartmentIssues(IssueId,DepartmentRequestId),
  FOREIGN KEY(RequestLineId,DepartmentRequestId,ProductId) REFERENCES dbo.DepartmentRequestLines(LineId,RequestId,ProductId),
  FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
  UNIQUE(IssueId,RequestLineId,LocationId));
 ALTER TABLE dbo.StockPostings ADD DepartmentIssueId int NULL REFERENCES dbo.DepartmentIssues(IssueId);
 ALTER TABLE dbo.StockPostings DROP CONSTRAINT CK_StockPostings_OneDocument;
 EXEC(N'ALTER TABLE dbo.StockPostings WITH CHECK ADD CONSTRAINT CK_StockPostings_OneDocument CHECK(
  (CASE WHEN ImportId IS NULL THEN 0 ELSE 1 END)+(CASE WHEN ExportId IS NULL THEN 0 ELSE 1 END)+
  (CASE WHEN TransferId IS NULL THEN 0 ELSE 1 END)+(CASE WHEN TransferReceiptId IS NULL THEN 0 ELSE 1 END)+
  (CASE WHEN AdjustmentId IS NULL THEN 0 ELSE 1 END)+(CASE WHEN SalesReturnId IS NULL THEN 0 ELSE 1 END)+
  (CASE WHEN PurchaseReturnId IS NULL THEN 0 ELSE 1 END)+(CASE WHEN DepartmentIssueId IS NULL THEN 0 ELSE 1 END)=1);');
 EXEC(N'CREATE UNIQUE INDEX UX_StockPostings_DepartmentIssue ON dbo.StockPostings(DepartmentIssueId) WHERE DepartmentIssueId IS NOT NULL;');
END;
DECLARE @view nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.StockHistory'));
IF CHARINDEX(N'DEPARTMENT_ISSUE',@view)=0
BEGIN
 WHILE RIGHT(@view,1) IN(';',CHAR(10),CHAR(13),' ') SET @view=LEFT(@view,LEN(@view+N'#')-2);
 DECLARE @start int=CHARINDEX(N'VIEW',UPPER(@view));
 IF @start NOT BETWEEN 1 AND 40 THROW 52802,'Unexpected StockHistory definition.',1;
 SET @view=N'ALTER '+SUBSTRING(@view,@start,LEN(@view))+N'
 UNION ALL
 SELECT p.PostingId,''DEPARTMENT_ISSUE'',l.IssueLineId,l.WarehouseId,l.LocationId,l.ProductId,-l.Quantity,p.PostedBy,p.PostedAt
 FROM dbo.DepartmentIssueLines l JOIN dbo.StockPostings p ON p.DepartmentIssueId=l.IssueId;';
 EXEC sys.sp_executesql @view;
END;
INSERT dbo.Permissions(PermissionCode,PermissionName)
SELECT code,label FROM (VALUES('DEPARTMENT_REQUEST_READ',N'Xem yêu cầu xuất nội bộ'),('DEPARTMENT_REQUEST_CREATE',N'Lập yêu cầu xuất nội bộ'),
 ('DEPARTMENT_REQUEST_APPROVE',N'Trưởng phòng duyệt yêu cầu'),('DEPARTMENT_WAREHOUSE_APPROVE',N'Quản lý kho duyệt yêu cầu'),
 ('DEPARTMENT_ISSUE_POST',N'Cấp hàng nội bộ đã được duyệt')) p(code,label)
WHERE NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE PermissionCode=p.code);
INSERT dbo.Roles(RoleName) SELECT name FROM(VALUES(N'Nhân viên phòng ban'),(N'Trưởng phòng')) r(name)
WHERE NOT EXISTS(SELECT 1 FROM dbo.Roles WHERE RoleName=r.name);
INSERT dbo.RolePermissions(RoleId,PermissionId)
SELECT r.RoleId,p.PermissionId FROM dbo.Roles r CROSS JOIN dbo.Permissions p
WHERE ((r.RoleName IN(N'Nhân viên phòng ban',N'Trưởng phòng') AND p.PermissionCode IN('DEPARTMENT_REQUEST_READ','DEPARTMENT_REQUEST_CREATE'))
 OR(r.RoleName=N'Trưởng phòng' AND p.PermissionCode='DEPARTMENT_REQUEST_APPROVE')
 OR(r.RoleName='Manager' AND p.PermissionCode IN('DEPARTMENT_REQUEST_READ','DEPARTMENT_WAREHOUSE_APPROVE','DEPARTMENT_ISSUE_POST'))
 OR(r.RoleName='Warehouse Staff' AND p.PermissionCode IN('DEPARTMENT_REQUEST_READ','DEPARTMENT_ISSUE_POST')))
AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionId=p.PermissionId);
COMMIT;
GO
CREATE OR ALTER PROCEDURE dbo.PostDepartmentIssue
 @RequestId uniqueidentifier,@DepartmentRequestId int,@ActorUserId int,@Lines nvarchar(max)
AS
BEGIN
 SET NOCOUNT ON; SET XACT_ABORT ON;
 IF @@TRANCOUNT<>0 OR @RequestId IS NULL OR @DepartmentRequestId IS NULL OR @ActorUserId IS NULL
  OR ISJSON(@Lines)<>1 OR LEFT(LTRIM(@Lines),1)<>'[' OR DATALENGTH(@Lines)>100000
  THROW 52803,'Invalid issue request.',1;
 DECLARE @items TABLE(LineId int,LocationId int,Quantity decimal(38,18));
 INSERT @items SELECT TRY_CONVERT(int,JSON_VALUE(value,'$.LineId')),TRY_CONVERT(int,JSON_VALUE(value,'$.LocationId')),
  TRY_CONVERT(decimal(38,18),JSON_VALUE(value,'$.Quantity')) FROM OPENJSON(@Lines);
 IF (SELECT COUNT(*) FROM @items) NOT BETWEEN 1 AND 50 OR EXISTS(SELECT 1 FROM @items WHERE LineId IS NULL OR LocationId IS NULL
  OR Quantity IS NULL OR Quantity<=0 OR Quantity>9999999999999999.99 OR Quantity<>ROUND(Quantity,2))
  OR EXISTS(SELECT 1 FROM @items GROUP BY LineId,LocationId HAVING COUNT(*)>1) THROW 52803,'Invalid issue lines.',1;
 DECLARE @canonical nvarchar(max)=(SELECT LineId,LocationId,CONVERT(decimal(18,2),Quantity) Quantity FROM @items ORDER BY LineId,LocationId FOR JSON PATH);
 DECLARE @hash binary(32)=HASHBYTES('SHA2_256',CONVERT(varbinary(max),CONCAT(@DepartmentRequestId,':',@ActorUserId,':',@canonical)));
 SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
 BEGIN TRY
  BEGIN TRANSACTION;
  DECLARE @lock int,@warehouse int,@status varchar(24),@creator int,@head int,@manager int,@employee int,@issue int,@posting bigint;
  EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
  IF @lock<0 THROW 52804,'Stock is busy; retry the same request.',1;
  SELECT @warehouse=WarehouseId,@status=Status,@creator=CreatedByUserId,@head=DepartmentApprovedByUserId,@manager=WarehouseApprovedByUserId
   FROM dbo.DepartmentRequests WITH(UPDLOCK,HOLDLOCK) WHERE RequestId=@DepartmentRequestId;
  SELECT @employee=e.EmployeeId FROM dbo.Users u JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
   WHERE u.UserId=@ActorUserId AND u.IsActive=1 AND e.IsActive=1;
  IF @warehouse IS NULL OR @employee IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseId=@warehouse AND IsActive=1)
   OR NOT (EXISTS(SELECT 1 FROM dbo.UserRoles ur JOIN dbo.Roles r ON r.RoleId=ur.RoleId WHERE ur.UserId=@ActorUserId AND r.RoleName='Admin')
    OR(EXISTS(SELECT 1 FROM dbo.UserRoles ur JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
       WHERE ur.UserId=@ActorUserId AND p.PermissionCode='DEPARTMENT_ISSUE_POST')
     AND EXISTS(SELECT 1 FROM dbo.WarehouseEmployees WHERE EmployeeId=@employee AND WarehouseId=@warehouse)))
   THROW 52805,'Issue actor or warehouse is not authorized.',1;
  IF EXISTS(SELECT 1 FROM dbo.StockPostings WHERE RequestId=@RequestId)
  BEGIN
   IF NOT EXISTS(SELECT 1 FROM dbo.DepartmentIssues d JOIN dbo.StockPostings p ON p.DepartmentIssueId=d.IssueId
    WHERE p.RequestId=@RequestId AND d.DepartmentRequestId=@DepartmentRequestId AND d.ActorUserId=@ActorUserId AND d.PayloadHash=@hash)
    THROW 52806,'Request ID was used for a different issue intent.',1;
   COMMIT; RETURN;
  END;
  IF @status NOT IN('APPROVED','PARTIALLY_ISSUED') OR @head IS NULL OR @manager IS NULL
   OR @head=@creator OR @manager=@creator OR @head=@manager THROW 52807,'Two independent approvals required.',1;
  IF EXISTS(SELECT 1 FROM @items i LEFT JOIN dbo.DepartmentRequestLines l ON l.LineId=i.LineId AND l.RequestId=@DepartmentRequestId
   LEFT JOIN dbo.Products p ON p.ProductId=l.ProductId LEFT JOIN dbo.WarehouseLocations loc ON loc.LocationId=i.LocationId AND loc.WarehouseId=@warehouse
   WHERE l.LineId IS NULL OR p.IsActive<>1 OR loc.LocationId IS NULL OR loc.IsActive<>1 OR loc.IsQuarantine<>0)
   THROW 52808,'Choose active products and non-quarantine source locations.',1;
  IF OBJECT_ID('dbo.ProductLotSettings','U') IS NOT NULL
  BEGIN
   DECLARE @tracked int;
   EXEC sys.sp_executesql N'SELECT @n=COUNT(*) FROM dbo.ProductLotSettings s JOIN dbo.DepartmentRequestLines l ON l.ProductId=s.ProductId WHERE l.RequestId=@id AND s.TrackingEnabled=1',N'@id int,@n int OUTPUT',@DepartmentRequestId,@tracked OUTPUT;
   IF @tracked>0 THROW 52809,'Tracked SKU requires the lot issue workflow; no stock was changed.',1;
  END;
  IF EXISTS(SELECT 1 FROM @items i JOIN dbo.DepartmentRequestLines l ON l.LineId=i.LineId
   OUTER APPLY(SELECT SUM(d.Quantity) Issued FROM dbo.DepartmentIssueLines d JOIN dbo.StockPostings p ON p.DepartmentIssueId=d.IssueId WHERE d.RequestLineId=l.LineId) old
   GROUP BY l.LineId,l.Quantity,old.Issued HAVING SUM(i.Quantity)>l.Quantity-COALESCE(old.Issued,0))
   THROW 52810,'Quantity exceeds the outstanding request.',1;
  IF EXISTS(SELECT 1 FROM @items i JOIN dbo.DepartmentRequestLines l ON l.LineId=i.LineId
   LEFT JOIN dbo.Stock s WITH(UPDLOCK,HOLDLOCK) ON s.WarehouseId=@warehouse AND s.LocationId=i.LocationId AND s.ProductId=l.ProductId
   GROUP BY i.LocationId,l.ProductId,s.Quantity HAVING SUM(i.Quantity)>COALESCE(s.Quantity,0))
   THROW 52811,'Insufficient physical stock; issue only the available portion.',1;
  IF EXISTS(SELECT 1 FROM @items i JOIN dbo.DepartmentRequestLines l ON l.LineId=i.LineId
   LEFT JOIN dbo.SalesAvailability a ON a.WarehouseId=@warehouse AND a.ProductId=l.ProductId
   GROUP BY l.ProductId,a.Available HAVING SUM(i.Quantity)>COALESCE(a.Available,0))
   THROW 52812,'Stock is held for another commitment.',1;
  INSERT dbo.DepartmentIssues(DepartmentRequestId,RequestId,ActorUserId,PayloadHash) VALUES(@DepartmentRequestId,@RequestId,@ActorUserId,@hash);
  SET @issue=SCOPE_IDENTITY();
  INSERT dbo.DepartmentIssueLines(IssueId,DepartmentRequestId,RequestLineId,WarehouseId,LocationId,ProductId,Quantity)
   SELECT @issue,@DepartmentRequestId,i.LineId,@warehouse,i.LocationId,l.ProductId,CONVERT(decimal(18,2),i.Quantity)
   FROM @items i JOIN dbo.DepartmentRequestLines l ON l.LineId=i.LineId;
  INSERT dbo.StockPostings(RequestId,DepartmentIssueId,PostedBy) VALUES(@RequestId,@issue,@employee);
  ;WITH delta AS(SELECT l.ProductId,i.LocationId,SUM(i.Quantity) Quantity FROM @items i JOIN dbo.DepartmentRequestLines l ON l.LineId=i.LineId GROUP BY l.ProductId,i.LocationId)
   UPDATE s SET Quantity=s.Quantity-CONVERT(decimal(18,2),d.Quantity),UpdatedAt=SYSUTCDATETIME()
   FROM dbo.Stock s JOIN delta d ON d.ProductId=s.ProductId AND d.LocationId=s.LocationId WHERE s.WarehouseId=@warehouse;
  UPDATE dbo.DepartmentRequests SET Status=CASE WHEN EXISTS(SELECT 1 FROM dbo.DepartmentRequestLines l
   OUTER APPLY(SELECT SUM(d.Quantity) Issued FROM dbo.DepartmentIssueLines d JOIN dbo.StockPostings p ON p.DepartmentIssueId=d.IssueId WHERE d.RequestLineId=l.LineId) x
   WHERE l.RequestId=@DepartmentRequestId AND COALESCE(x.Issued,0)<l.Quantity) THEN 'PARTIALLY_ISSUED' ELSE 'COMPLETED' END WHERE RequestId=@DepartmentRequestId;
  INSERT dbo.DepartmentRequestEvents(RequestId,ActorUserId,Action,Note) VALUES(@DepartmentRequestId,@ActorUserId,'ISSUED',N'Đã ghi sổ cấp hàng nội bộ; phần chưa cấp tiếp tục chờ.');
  COMMIT;
 END TRY
 BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK; THROW; END CATCH;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentIssues_Immutable ON dbo.DepartmentIssues AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM deleted) THROW 52813,'Issue audit is immutable.',1; END;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentIssueLines_Immutable ON dbo.DepartmentIssueLines AFTER INSERT,UPDATE,DELETE AS
BEGIN SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted) OR EXISTS(SELECT 1 FROM inserted i JOIN dbo.StockPostings p ON p.DepartmentIssueId=i.IssueId)
  THROW 52813,'Posted issue lines are immutable.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentEvents_Immutable ON dbo.DepartmentRequestEvents AFTER UPDATE,DELETE AS
BEGIN SET NOCOUNT ON; IF EXISTS(SELECT 1 FROM deleted) THROW 52813,'Approval history is immutable.',1; END;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentRequestLines_Frozen ON dbo.DepartmentRequestLines AFTER INSERT,UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM(SELECT RequestId FROM inserted UNION SELECT RequestId FROM deleted) x
  JOIN dbo.DepartmentRequests r ON r.RequestId=x.RequestId WHERE r.Status<>'DRAFT') THROW 52814,'Submitted request lines are frozen.',1;
END;
GO
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
 GRANT EXECUTE ON dbo.PostDepartmentIssue TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.DepartmentIssues TO warehouse_stock_operator;
 DENY INSERT,UPDATE,DELETE ON dbo.DepartmentIssueLines TO warehouse_stock_operator;
END;
PRINT 'DEPARTMENT-REQUESTS-MIGRATION-COMPLETE';
