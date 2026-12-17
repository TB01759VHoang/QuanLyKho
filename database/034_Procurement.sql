SET XACT_ABORT ON;
SET NOCOUNT ON;
IF @@TRANCOUNT<>0 OR OBJECT_ID('dbo.DepartmentReviewContext') IS NULL THROW 53400,'Apply 033 before 034.',1;
BEGIN TRANSACTION;
IF NOT EXISTS(SELECT 1 FROM dbo.Roles WHERE RoleName=N'Nhân viên mua hàng')
    INSERT dbo.Roles(RoleName) VALUES(N'Nhân viên mua hàng');
INSERT dbo.RolePermissions(RoleId,PermissionId)
SELECT r.RoleId,p.PermissionId FROM dbo.Roles r CROSS JOIN dbo.Permissions p
WHERE r.RoleName=N'Nhân viên mua hàng' AND p.PermissionCode IN('PURCHASE_READ','PURCHASE_WRITE','PRICES_VIEW','WAREHOUSE_READ','CATALOG_READ')
AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions x WHERE x.RoleId=r.RoleId AND x.PermissionId=p.PermissionId);
IF OBJECT_ID('dbo.ReceiptAssignments') IS NULL
 CREATE TABLE dbo.ReceiptAssignments(AssignmentId int IDENTITY PRIMARY KEY,ImportId int NOT NULL REFERENCES dbo.ImportReceipts,
 AssignedTo int NOT NULL REFERENCES dbo.Users,AssignedBy int NOT NULL REFERENCES dbo.Users,
 AssignedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME());
GO
-- Stock held for a pick has already left the eligible pool. Do not subtract the same demand twice.
CREATE OR ALTER VIEW dbo.WarehouseSupply AS
SELECT w.WarehouseId,w.WarehouseCode,p.ProductId,p.ProductCode,p.ProductName,u.UnitName,
    ISNULL(b.Enabled,CONVERT(bit,1)) Enabled,COALESCE(b.Minimum,p.MinStock,0) Minimum,COALESCE(b.Target,p.MinStock,0) Target,
    COALESCE(a.Eligible,0) Eligible,COALESCE(a.Held,0) Held,COALESCE(a.Available,0) Available,
    COALESCE(s.Demand,0) SalesDemand,CASE WHEN COALESCE(d.Demand,0)>COALESCE(h.Picked,0) THEN d.Demand-COALESCE(h.Picked,0) ELSE 0 END DepartmentDemand
FROM dbo.Warehouses w CROSS JOIN dbo.Products p
JOIN dbo.Units u ON u.UnitId=p.UnitId
LEFT JOIN dbo.WarehouseSupplyRules b ON b.WarehouseId=w.WarehouseId AND b.ProductId=p.ProductId
LEFT JOIN dbo.SalesAvailability a ON a.WarehouseId=w.WarehouseId AND a.ProductId=p.ProductId
LEFT JOIN (SELECT WarehouseId,ProductId,SUM(Pending) Demand FROM dbo.SalesUnreservedLines GROUP BY WarehouseId,ProductId) s
    ON s.WarehouseId=w.WarehouseId AND s.ProductId=p.ProductId
LEFT JOIN (
    SELECT r.WarehouseId,l.ProductId,SUM(l.Quantity-COALESCE(i.Issued,0)) Demand
    FROM dbo.DepartmentRequests r JOIN dbo.DepartmentRequestLines l ON l.RequestId=r.RequestId
    LEFT JOIN (SELECT il.RequestLineId,SUM(il.Quantity) Issued FROM dbo.DepartmentIssueLines il
        JOIN dbo.StockPostings sp ON sp.DepartmentIssueId=il.IssueId GROUP BY il.RequestLineId)i ON i.RequestLineId=l.LineId
    WHERE r.Status IN('APPROVED','PARTIALLY_ISSUED') GROUP BY r.WarehouseId,l.ProductId
) d ON d.WarehouseId=w.WarehouseId AND d.ProductId=p.ProductId
LEFT JOIN (SELECT WarehouseId,ProductId,SUM(Quantity) Picked FROM dbo.DepartmentPickHolds GROUP BY WarehouseId,ProductId) h
    ON h.WarehouseId=w.WarehouseId AND h.ProductId=p.ProductId
WHERE w.IsActive=1 AND p.IsActive=1;
GO

CREATE OR ALTER VIEW dbo.WaitingReceipts AS
SELECT i.ImportId,i.ImportCode,i.PurchaseOrderId,i.WarehouseId,l.ProductId,SUM(l.Quantity) Quantity
FROM dbo.ImportReceipts i JOIN dbo.ImportDetails l ON i.ImportId=l.ImportId
WHERE i.Status='CHECKING' AND NOT EXISTS(SELECT 1 FROM dbo.StockPostings s WHERE s.ImportId=i.ImportId)
GROUP BY i.ImportId,i.ImportCode,i.PurchaseOrderId,i.WarehouseId,l.ProductId;
GO
CREATE OR ALTER VIEW dbo.ReceiptInspectors AS
SELECT DISTINCT w.WarehouseId,u.UserId,u.UserName FROM dbo.Users u
JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId JOIN dbo.WarehouseEmployees w ON w.EmployeeId=u.EmployeeId
JOIN dbo.UserRoles ur ON ur.UserId=u.UserId JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId
JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
WHERE p.PermissionCode='IMPORT_INSPECT' AND u.IsActive=1 AND e.IsActive=1;
GO
COMMIT;
GO
