CREATE OR ALTER VIEW dbo.ReviewerWork AS
SELECT o.RequestId,h.UserId,r.RequestCode
FROM dbo.DepartmentOwners o JOIN dbo.DepartmentRequests r ON r.RequestId=o.RequestId
JOIN dbo.DepartmentEligibleReviewers h ON h.DepartmentId=o.DepartmentId
WHERE o.Status='SUBMITTED' AND h.UserId NOT IN(o.OwnerId,o.CreatedByUserId)
UNION
SELECT o.RequestId,u.UserId,r.RequestCode
FROM dbo.DepartmentOwners o JOIN dbo.DepartmentRequests r ON r.RequestId=o.RequestId
JOIN dbo.Users u ON u.UserId NOT IN(o.OwnerId,o.CreatedByUserId,ISNULL(r.DepartmentApprovedByUserId,0))
JOIN dbo.Employees e ON u.EmployeeId=e.EmployeeId
JOIN dbo.UserRoles ur ON ur.UserId=u.UserId JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId
JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
WHERE o.Status='DEPARTMENT_APPROVED' AND e.IsActive=1 AND u.IsActive=1 AND p.PermissionCode='DEPARTMENT_WAREHOUSE_APPROVE'
 AND (EXISTS(SELECT 1 FROM dbo.WarehouseEmployees w WHERE w.EmployeeId=e.EmployeeId AND w.WarehouseId=r.WarehouseId)
 OR EXISTS(SELECT 1 FROM dbo.WarehouseReviewShifts s WHERE s.ReviewerId=u.UserId AND s.WarehouseId=r.WarehouseId
    AND s.RevokedAt IS NULL AND s.StartsAt<=SYSUTCDATETIME() AND s.EndsAt>SYSUTCDATETIME()));
GO
IF OBJECT_ID('dbo.ReadAssignments') IS NULL
 CREATE TABLE dbo.ReadAssignments(RequestId int PRIMARY KEY REFERENCES dbo.DepartmentRequests,Actor int NOT NULL REFERENCES dbo.Users,
   ClaimedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),Stage varchar(30) NOT NULL);
GO
