SET XACT_ABORT ON;
SET NOCOUNT ON;
IF OBJECT_ID('dbo.ReturnRefundCorrections') IS NULL THROW 55600,'Apply 055 before 056.',1;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.WorkTickets') IS NULL
BEGIN
 CREATE TABLE dbo.WorkTickets(
 TicketId int IDENTITY PRIMARY KEY, Kind varchar(12) NOT NULL CHECK(Kind IN('SUPPLY','VARIANCE')),
 WarehouseId int NOT NULL REFERENCES dbo.Warehouses, Actor int NOT NULL REFERENCES dbo.Users,
 ProductId int NULL REFERENCES dbo.Products, Quantity int NULL, PostingId bigint NULL REFERENCES dbo.StockPostings,
 Reason nvarchar(400) NOT NULL, CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
 Answer nvarchar(400) NULL, AnsweredBy int NULL REFERENCES dbo.Users, AnsweredAt datetime2 NULL,
 CHECK((Kind='SUPPLY' AND Quantity IS NOT NULL AND Quantity>0 AND ProductId IS NOT NULL AND PostingId IS NULL)
 OR (Kind='VARIANCE' AND PostingId IS NOT NULL AND ProductId IS NULL AND Quantity IS NULL)),
 CHECK((AnsweredAt IS NULL AND AnsweredBy IS NULL AND Answer IS NULL) OR
 (AnsweredAt IS NOT NULL AND AnsweredBy IS NOT NULL AND Answer IS NOT NULL AND AnsweredBy<>Actor)));
 CREATE UNIQUE INDEX UX_WorkSupply ON dbo.WorkTickets(WarehouseId,ProductId) WHERE Kind='SUPPLY' AND AnsweredAt IS NULL;
 CREATE UNIQUE INDEX UX_WorkVariance ON dbo.WorkTickets(WarehouseId,PostingId) WHERE Kind='VARIANCE' AND AnsweredAt IS NULL;
 CREATE TABLE dbo.RoleChanges(ChangeId bigint IDENTITY PRIMARY KEY, Actor int NULL REFERENCES dbo.Users,
 RoleName nvarchar(120) NOT NULL, Previous nvarchar(max) NOT NULL, CurrentCodes nvarchar(max) NOT NULL,
 ChangedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
 DECLARE @new TABLE(Code varchar(50),Label nvarchar(100));
 INSERT @new VALUES('REFUND_CREATE',N'Lập khoản chờ hoàn'),('REFUND_CONFIRM',N'Xác nhận và điều chỉnh tiền hoàn'),
 ('REFUND_HIGH_CONFIRM',N'Xác nhận tiền hoàn từ hạn mức'),('SUPPLY_SUGGEST',N'Đề xuất bổ sung hàng');
 INSERT dbo.Permissions(PermissionCode,PermissionName)
 SELECT Code,Label FROM @new WHERE NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE PermissionCode=Code);
 DECLARE @old TABLE(RoleId int,Prior nvarchar(max));
 INSERT @old SELECT r.RoleId,STRING_AGG(p.PermissionCode,',') WITHIN GROUP(ORDER BY p.PermissionCode)
 FROM dbo.Roles r JOIN dbo.RolePermissions rp ON rp.RoleId=r.RoleId JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
 WHERE r.RoleName IN ('Warehouse Staff','Manager',N'Kế toán đối soát',N'Kế toán kho') GROUP BY r.RoleId;
 DELETE rp FROM dbo.RolePermissions rp JOIN dbo.Roles r ON r.RoleId=rp.RoleId JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
 WHERE r.RoleName='Warehouse Staff' AND p.PermissionCode IN ('PRICES_VIEW','SALES_PRICE_VIEW','PURCHASE_WRITE','CATALOG_MANAGE');
 INSERT dbo.RolePermissions(RoleId,PermissionId)
 SELECT r.RoleId,p.PermissionId FROM dbo.Roles r CROSS JOIN dbo.Permissions p
 WHERE ((r.RoleName='Warehouse Staff' AND p.PermissionCode='SUPPLY_SUGGEST')
 OR (r.RoleName='Manager' AND p.PermissionCode IN ('REFUND_CREATE','REFUND_CONFIRM','REFUND_HIGH_CONFIRM','SUPPLY_SUGGEST'))
 OR (r.RoleName IN(N'Kế toán đối soát',N'Kế toán kho') AND p.PermissionCode IN ('REFUND_CREATE','REFUND_CONFIRM','WAREHOUSE_READ','PRICES_VIEW','SALES_PRICE_VIEW','PURCHASE_READ','SALES_READ')))
 AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionId=p.PermissionId);
 INSERT dbo.RoleChanges(RoleName,Previous,CurrentCodes)
 SELECT r.RoleName,o.Prior,STRING_AGG(p.PermissionCode,',') WITHIN GROUP(ORDER BY p.PermissionCode)
 FROM @old o JOIN dbo.Roles r ON r.RoleId=o.RoleId JOIN dbo.RolePermissions rp ON rp.RoleId=r.RoleId
 JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId GROUP BY r.RoleName,o.Prior;
END;
IF COL_LENGTH('dbo.DepartmentDelegations','StartsAt') IS NULL
 ALTER TABLE dbo.DepartmentDelegations ADD StartsAt datetime2 NULL;
GO
CREATE OR ALTER VIEW dbo.DepartmentEligibleReviewers AS
SELECT UserId,DepartmentId FROM dbo.DepartmentReviewers WHERE DepartmentId IS NOT NULL
UNION
SELECT d.Reviewer,d.DepartmentId FROM dbo.DepartmentDelegations d
JOIN dbo.Users u ON u.UserId=d.Reviewer JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
WHERE d.RevokedAt IS NULL AND ISNULL(d.StartsAt,d.CreatedAt)<=SYSUTCDATETIME() AND d.ExpiresAt>SYSUTCDATETIME()
AND u.IsActive=1 AND e.IsActive=1 AND d.AssignedBy<>d.Reviewer
AND (EXISTS(SELECT 1 FROM dbo.DepartmentReviewers h WHERE h.UserId=d.Reviewer)
 OR (e.DepartmentId=d.DepartmentId AND EXISTS(SELECT 1 FROM dbo.UserRoles ur JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId
 JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId WHERE ur.UserId=d.Reviewer AND p.PermissionCode='DEPARTMENT_REQUEST_READ')));
GO
CREATE OR ALTER VIEW dbo.WorkRefunds AS
SELECT f.RefundId,CASE WHEN c.ReturnDetailId IS NOT NULL THEN 'customer' ELSE 'supplier' END Kind,
 COALESCE(s.SalesReturnId,v.PurchaseReturnId) DocumentId,COALESCE(s.WarehouseId,v.WarehouseId) WarehouseId,
 COALESCE(s.ReturnCode,v.ReturnCode) Code,f.Amount,f.State,f.Actor,f.CreatedAt,f.ClosedAt,f.Evidence
FROM dbo.ReturnRefunds f LEFT JOIN dbo.ReturnDetails c ON f.ReturnDetailId=c.ReturnDetailId
LEFT JOIN dbo.SalesReturns s ON s.SalesReturnId=c.SalesReturnId
LEFT JOIN dbo.PurchaseReturnDetails l ON l.PurchaseReturnDetailId=f.PurchaseReturnDetailId
LEFT JOIN dbo.PurchaseReturns v ON v.PurchaseReturnId=l.PurchaseReturnId;
GO
CREATE OR ALTER VIEW dbo.WorkApprovalPairs AS
SELECT DISTINCT o.RequestId,h.UserId HeadId
FROM dbo.DepartmentOwners o JOIN dbo.DepartmentRequests r ON r.RequestId=o.RequestId
JOIN dbo.DepartmentEligibleReviewers h ON h.DepartmentId=o.DepartmentId
JOIN dbo.DepartmentWarehouseReviewers w ON w.WarehouseId=r.WarehouseId
JOIN dbo.Users u ON u.UserId=w.UserId JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
JOIN dbo.UserRoles ur ON ur.UserId=u.UserId JOIN dbo.RolePermissions rp ON ur.RoleId=rp.RoleId
JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
WHERE p.PermissionCode='DEPARTMENT_WAREHOUSE_APPROVE' AND e.IsActive=1 AND u.IsActive=1
AND h.UserId NOT IN(o.OwnerId,o.CreatedByUserId) AND w.UserId NOT IN(o.OwnerId,o.CreatedByUserId,h.UserId);
GO
CREATE OR ALTER VIEW dbo.WorkRouting AS
WITH route AS (
 SELECT w.RequestId,w.UserId,r.Status,r.WarehouseId,r.RequestCode,r.Purpose,r.Version,
  COALESCE(ev.CreatedAt,r.CreatedAt) SinceAt,
  ROW_NUMBER() OVER(PARTITION BY w.RequestId ORDER BY
    CASE WHEN a.Actor=w.UserId THEN 0 WHEN h.DelegationId IS NOT NULL THEN 1 ELSE 2 END,
    h.DelegationId DESC,w.UserId) PriorityNo
 FROM dbo.ReviewerWork w JOIN dbo.DepartmentRequests r ON r.RequestId=w.RequestId
 OUTER APPLY(SELECT TOP(1) CreatedAt FROM dbo.DepartmentRequestEvents ev WHERE ev.RequestId=w.RequestId
   AND ev.Action IN ('SUBMITTED','SUBMIT','DEPARTMENT') ORDER BY ev.EventId DESC) ev
 LEFT JOIN dbo.ReadAssignments a ON a.RequestId=w.RequestId AND a.Stage=r.Status AND a.ClaimedAt>DATEADD(minute,-30,SYSUTCDATETIME())
    AND a.ClaimedAt>=COALESCE(ev.CreatedAt,r.CreatedAt)
 OUTER APPLY(SELECT TOP(1) DelegationId FROM dbo.DepartmentDelegations d WHERE r.Status='SUBMITTED' AND d.DepartmentId=r.DepartmentId
   AND d.Reviewer=w.UserId AND d.RevokedAt IS NULL AND ISNULL(d.StartsAt,d.CreatedAt)<=SYSUTCDATETIME()
   AND d.ExpiresAt>SYSUTCDATETIME() ORDER BY DelegationId DESC) h
 WHERE r.Status<>'SUBMITTED' OR EXISTS(SELECT 1 FROM dbo.WorkApprovalPairs x WHERE x.RequestId=w.RequestId AND x.HeadId=w.UserId)
)
SELECT RequestId,UserId,Status,WarehouseId,RequestCode,Purpose,Version,SinceAt,PriorityNo FROM route;
GO
COMMIT;
GO
