-- Run using sqlcmd -b on the intended warehouse database, after the role seed.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.SalesReservationSettings') IS NULL
BEGIN
    ALTER TABLE dbo.SalesOrders ADD
        CreatedByUserId int NULL REFERENCES dbo.Users(UserId),
        ApprovedByUserId int NULL REFERENCES dbo.Users(UserId),
        ApprovedAt datetime2 NULL;
    CREATE TABLE dbo.SalesReservationSettings(
        Id tinyint PRIMARY KEY CHECK(Id=1),
        Mode tinyint NOT NULL CHECK(Mode IN (0,1,2))
    );
    INSERT dbo.SalesReservationSettings VALUES (1,0); -- reference only / reserve / pause new approvals
    CREATE TABLE dbo.SalesReservations(
        SalesOrderDetailId int PRIMARY KEY REFERENCES dbo.SalesOrderDetails(SalesOrderDetailId),
        Held decimal(18,2) NOT NULL CHECK(Held>=0),
        Cancelled decimal(18,2) NOT NULL DEFAULT 0 CHECK(Cancelled>=0),
        ReservedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        ReservedByUserId int NULL REFERENCES dbo.Users(UserId), -- NULL for legacy reconciliation
        ReleasedAt datetime2 NULL,
        ReleasedByUserId int NULL REFERENCES dbo.Users(UserId),
        ReleaseReason nvarchar(250) NULL
    );
    DECLARE @role nvarchar(50)=N'Nhân viên kinh doanh';
    IF EXISTS(SELECT 1 FROM dbo.Roles WHERE RoleName=@role)
        THROW 51126,N'Vai trò cùng tên đã tồn tại. Kiểm tra quyền trước khi nâng cấp.',1;
    INSERT dbo.Roles(RoleName) VALUES (@role);
    INSERT dbo.Permissions(PermissionCode, PermissionName)
    SELECT code,label FROM (VALUES ('SALES_READ',N'Xem đơn bán'),('SALES_WRITE',N'Lập đơn bán'),
        ('SALES_PRICE_VIEW',N'Xem và nhập giá bán'),('SALES_STOCK_READ',N'Tra tồn có thể bán')) p(code,label)
    WHERE NOT EXISTS(SELECT 1 FROM dbo.Permissions x WHERE x.PermissionCode=p.code);
    INSERT dbo.RolePermissions(RoleId,PermissionId)
    SELECT r.RoleId,p.PermissionId FROM dbo.Roles r CROSS JOIN dbo.Permissions p
    WHERE (r.RoleName=@role AND p.PermissionCode IN ('SALES_READ','SALES_WRITE','SALES_PRICE_VIEW','SALES_STOCK_READ'))
       OR (p.PermissionCode='SALES_PRICE_VIEW' AND EXISTS(SELECT 1 FROM dbo.RolePermissions rp JOIN dbo.Permissions old
           ON old.PermissionId=rp.PermissionId WHERE rp.RoleId=r.RoleId AND old.PermissionCode='PRICES_VIEW'))
       OR (r.RoleName='Manager' AND p.PermissionCode='SALES_STOCK_READ');
END;
GO
CREATE OR ALTER VIEW dbo.SalesLineProgress AS
SELECT d.SalesOrderDetailId,d.SalesOrderId,d.ProductId,o.WarehouseId,d.Quantity,
    CAST(ISNULL(x.Exported,0) AS decimal(18,2)) Exported,CAST(ISNULL(g.Delivered,0) AS decimal(18,2)) Delivered,
    ISNULL(r.Held,0) Held, ISNULL(r.Cancelled,0) Cancelled
FROM dbo.SalesOrderDetails d JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId
LEFT JOIN dbo.SalesReservations r ON r.SalesOrderDetailId=d.SalesOrderDetailId
OUTER APPLY (SELECT SUM(e.Quantity) Exported FROM dbo.ExportDetails e JOIN dbo.StockPostings p ON p.ExportId=e.ExportId
             WHERE e.SalesOrderDetailId=d.SalesOrderDetailId) x
OUTER APPLY (SELECT SUM(t.Quantity) Delivered FROM dbo.ExportDetails e JOIN dbo.DeliveryDetails t ON t.ExportDetailId=e.ExportDetailId
             JOIN dbo.Deliveries h ON h.DeliveryId=t.DeliveryId WHERE e.SalesOrderDetailId=d.SalesOrderDetailId AND h.DeliveryStatus='DELIVERED') g;
GO
CREATE OR ALTER VIEW dbo.SalesAvailability AS
SELECT WarehouseId,ProductId, CAST(SUM(Eligible) AS decimal(28,2)) Eligible,
    CAST(SUM(Held) AS decimal(28,2)) Held, CAST(SUM(Eligible-Held) AS decimal(28,2)) Available
FROM (
    SELECT s.WarehouseId,s.ProductId,s.Quantity Eligible,CAST(0 AS decimal(18,2)) Held
    FROM dbo.Stock s JOIN dbo.WarehouseLocations l ON l.LocationId=s.LocationId
    JOIN dbo.Products p ON p.ProductId=s.ProductId JOIN dbo.Warehouses w ON w.WarehouseId=s.WarehouseId
    WHERE l.IsActive=1 AND l.IsQuarantine=0 AND p.IsActive=1 AND w.IsActive=1
    UNION ALL
    SELECT o.WarehouseId,d.ProductId,0,r.Held FROM dbo.SalesReservations r
    JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId
    JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId WHERE r.Held>0
) items GROUP BY WarehouseId,ProductId;
GO
-- Uses the same transaction-owned lock as every physical posting.
CREATE OR ALTER PROCEDURE dbo.LockSalesStock AS
BEGIN
    DECLARE @result int;
    EXEC @result=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
    IF @result<0 THROW 51102,N'Vui lòng thử lại sau khi kho ghi sổ.',1;
END;
GO
CREATE OR ALTER VIEW dbo.SalesUnreservedLines AS
SELECT p.*, CAST(p.Quantity-p.Exported-p.Cancelled AS decimal(18,2)) Pending
FROM dbo.SalesLineProgress p JOIN dbo.SalesOrders o ON o.SalesOrderId=p.SalesOrderId
WHERE o.Status IN ('APPROVED','PREPARING') AND p.Quantity>p.Exported+p.Cancelled
AND NOT EXISTS(SELECT 1 FROM dbo.SalesReservations r WHERE r.SalesOrderDetailId=p.SalesOrderDetailId);
GO
CREATE OR ALTER PROCEDURE dbo.SetSalesReservationMode @Mode tinyint AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @Mode NOT IN (0,1,2) OR @Mode IS NULL THROW 51125,N'Chế độ giữ tồn không hợp lệ.',1;
    BEGIN TRANSACTION;
    EXEC dbo.LockSalesStock;
    IF @Mode=0 AND EXISTS(SELECT 1 FROM dbo.SalesReservations WHERE Held>0)
        THROW 51125,N'Còn hàng đang giữ. Chọn chế độ 2 để tạm dừng duyệt đơn mới.',1;
    IF @Mode=1
    BEGIN
        INSERT dbo.SalesReservations(SalesOrderDetailId,Held)
        SELECT SalesOrderDetailId,Pending FROM dbo.SalesUnreservedLines;
        IF EXISTS(SELECT 1 FROM dbo.SalesAvailability WHERE Available<0)
        BEGIN
            SELECT w.WarehouseCode,p.ProductCode,-a.Available Shortage FROM dbo.SalesAvailability a
            JOIN dbo.Warehouses w ON w.WarehouseId=a.WarehouseId JOIN dbo.Products p ON p.ProductId=a.ProductId WHERE a.Available<0;
            THROW 51120,N'Đơn cũ còn thiếu hàng. Xử lý các dòng thiếu trước khi bật giữ tồn.',1;
        END;
    END;
    UPDATE dbo.SalesReservationSettings SET Mode=@Mode WHERE Id=1;
    COMMIT;
END;
GO
-- StockHistory projects the inserted posting before PostStockDocument updates the physical balance.
-- Any subsequent validation failure rolls back both the posting and the reservation consumption.
CREATE OR ALTER TRIGGER dbo.TR_StockPostings_SalesReservations ON dbo.StockPostings AFTER INSERT AS
BEGIN
    SET NOCOUNT ON;

    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.ExportDetails e ON e.ExportId=i.ExportId
        JOIN dbo.SalesReservations r ON r.SalesOrderDetailId=e.SalesOrderDetailId
        GROUP BY r.SalesOrderDetailId,r.Held HAVING SUM(e.Quantity)>r.Held
    ) THROW 51122,N'Lượng xuất vượt phần còn giữ của dòng đơn.',1;
    ;WITH consumed AS (
        SELECT e.SalesOrderDetailId,SUM(e.Quantity) Quantity FROM inserted i
        JOIN dbo.ExportDetails e ON e.ExportId=i.ExportId GROUP BY e.SalesOrderDetailId
    )
    UPDATE r SET Held=r.Held-c.Quantity FROM dbo.SalesReservations r JOIN consumed c ON c.SalesOrderDetailId=r.SalesOrderDetailId
    WHERE r.Held>=c.Quantity;
    IF EXISTS(
        SELECT 1 FROM (
            SELECT h.WarehouseId,h.ProductId,CAST(SUM(h.QuantityChange) AS decimal(28,2)) Delta FROM inserted i
            JOIN dbo.StockHistory h ON h.PostingId=i.PostingId JOIN dbo.WarehouseLocations l ON l.LocationId=h.LocationId
            WHERE l.IsActive=1 AND l.IsQuarantine=0 GROUP BY h.WarehouseId,h.ProductId
        ) m JOIN dbo.SalesAvailability a ON a.WarehouseId=m.WarehouseId AND a.ProductId=m.ProductId
        WHERE m.Delta<0 AND a.Held>0 AND a.Available+m.Delta<0
    ) THROW 51121,N'Số lượng còn lại thấp hơn lượng đã giữ cho đơn bán.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_WarehouseLocations_ProtectSalesHolds ON dbo.WarehouseLocations AFTER UPDATE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(IsActive) AND NOT UPDATE(IsQuarantine) RETURN;
    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.SalesAvailability a ON a.WarehouseId=i.WarehouseId
              WHERE a.Available<0 AND a.Held>0)
        THROW 51121,N'Thay đổi này ảnh hưởng hàng đang giữ. Hãy xử lý cam kết của khách trước.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_Products_ProtectSalesHolds ON dbo.Products AFTER UPDATE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(IsActive) RETURN;
    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.SalesAvailability a ON a.ProductId=i.ProductId
              WHERE a.Available<0 AND a.Held>0)
        THROW 51121,N'Thay đổi này ảnh hưởng hàng đang giữ. Hãy xử lý cam kết của khách trước.',1;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_Warehouses_ProtectSalesHolds ON dbo.Warehouses AFTER UPDATE AS
BEGIN
    SET NOCOUNT ON;
    IF NOT UPDATE(IsActive) RETURN;
    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.SalesAvailability a ON a.WarehouseId=i.WarehouseId
              WHERE a.Available<0 AND a.Held>0)
        THROW 51121,N'Thay đổi này ảnh hưởng hàng đang giữ. Hãy xử lý cam kết của khách trước.',1;
END;
GO
COMMIT;
