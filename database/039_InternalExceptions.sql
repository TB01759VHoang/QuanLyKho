SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.DepartmentOptions') IS NULL THROW 53900,'Apply 038 before 039.',1;
IF OBJECT_ID('dbo.DepartmentReturns') IS NULL
BEGIN
 CREATE TABLE dbo.DepartmentReturns(
  ReturnId int IDENTITY PRIMARY KEY,IssueId int NOT NULL REFERENCES dbo.DepartmentIssues,
  LineId int NOT NULL REFERENCES dbo.DepartmentRequestLines,Quantity decimal(18,2) NOT NULL CHECK(Quantity>=1 AND FLOOR(Quantity)=Quantity),
  Reason nvarchar(250) NOT NULL,ReportedBy int NOT NULL REFERENCES dbo.Users,ReportedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  AdjustmentId int NULL REFERENCES dbo.StockAdjustments,InspectedBy int NULL REFERENCES dbo.Users,Bad bit NULL,
  PostKey uniqueidentifier NOT NULL UNIQUE DEFAULT NEWID(),Rejected nvarchar(250) NULL);
 CREATE UNIQUE INDEX UX_DepartmentReturns_Adjustment ON dbo.DepartmentReturns(AdjustmentId) WHERE AdjustmentId IS NOT NULL;
 CREATE INDEX IX_DepartmentReturns_Source ON dbo.DepartmentReturns(IssueId,LineId);
 CREATE TABLE dbo.BinDiscrepancies(
  CaseId int IDENTITY PRIMARY KEY,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,LocationId int NOT NULL REFERENCES dbo.WarehouseLocations,
  ProductId int NOT NULL REFERENCES dbo.Products,Quantity decimal(18,2) NOT NULL CHECK(Quantity>=1),Reporter int NOT NULL REFERENCES dbo.Users,
  RequestId int NOT NULL REFERENCES dbo.DepartmentRequests,Reason nvarchar(250) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
  ResolvedBy int NULL REFERENCES dbo.Users,ResolvedAt datetime2 NULL,Evidence nvarchar(250) NULL);
 CREATE UNIQUE INDEX UX_BinDiscrepancies_Open ON dbo.BinDiscrepancies(WarehouseId,LocationId,ProductId) WHERE ResolvedAt IS NULL;
END;
GO
CREATE OR ALTER VIEW dbo.ProtectedBinQuantities AS
SELECT WarehouseId,LocationId,ProductId,SUM(Quantity) Quantity FROM (
 SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.DepartmentPickHolds
 UNION ALL
 SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.BinDiscrepancies WHERE ResolvedAt IS NULL
) s GROUP BY WarehouseId,LocationId,ProductId;
GO
CREATE OR ALTER VIEW dbo.SalesAvailability AS
SELECT WarehouseId,ProductId,CAST(SUM(Eligible) AS decimal(28,2)) Eligible,
 CAST(SUM(Held) AS decimal(28,2)) Held,CAST(SUM(Eligible-Held) AS decimal(28,2)) Available
FROM (
 SELECT s.WarehouseId,s.ProductId,s.Quantity-COALESCE(CONVERT(decimal(18,2),h.Quantity),0) Eligible,CAST(0 AS decimal(18,2)) Held
 FROM dbo.Stock s JOIN dbo.WarehouseLocations l ON s.LocationId=l.LocationId
 JOIN dbo.Products p ON s.ProductId=p.ProductId JOIN dbo.Warehouses w ON w.WarehouseId=s.WarehouseId
 LEFT JOIN dbo.ProtectedBinQuantities h ON h.WarehouseId=s.WarehouseId AND h.LocationId=s.LocationId AND h.ProductId=s.ProductId
 WHERE l.IsActive=1 AND l.IsQuarantine=0 AND p.IsActive=1 AND w.IsActive=1
 UNION ALL
 SELECT o.WarehouseId,d.ProductId,0,r.Held FROM dbo.SalesReservations r
 JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId
 JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId WHERE r.Held>0
) items GROUP BY WarehouseId,ProductId;
GO

CREATE OR ALTER TRIGGER dbo.TR_Stock_ProtectPicks ON dbo.Stock AFTER UPDATE,DELETE AS
BEGIN
 SET NOCOUNT ON;
 IF EXISTS(SELECT 1 FROM deleted d JOIN dbo.ProtectedBinQuantities h
    ON h.WarehouseId=d.WarehouseId AND h.ProductId=d.ProductId AND h.LocationId=d.LocationId
    LEFT JOIN inserted i ON i.WarehouseId=d.WarehouseId AND i.ProductId=d.ProductId AND i.LocationId=d.LocationId
    WHERE COALESCE(i.Quantity,0)<h.Quantity)
 THROW 53201,N'Ô có hàng đang giữ hoặc chờ kiểm lại.',1;
END;
GO
COMMIT;
GO
