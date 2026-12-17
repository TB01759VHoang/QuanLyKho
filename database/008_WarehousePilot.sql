SET XACT_ABORT ON;
SET NOCOUNT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.WarehouseOperations', 'U') IS NULL
BEGIN
    CREATE TABLE dbo.WarehouseOperations
    (
        WarehouseId int NOT NULL PRIMARY KEY REFERENCES dbo.Warehouses(WarehouseId),
        ReservationMode tinyint NOT NULL CHECK (ReservationMode IN (0,1,2)),
        RecountEnabled bit NOT NULL,
        UpdatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        UpdatedByUserId int NULL REFERENCES dbo.Users(UserId)
    );
END;
IF COL_LENGTH('dbo.StockChecks','EnforceRecount') IS NULL
    ALTER TABLE dbo.StockChecks ADD EnforceRecount bit NOT NULL CONSTRAINT DF_StockChecks_EnforceRecount DEFAULT 0,
        ApprovedByEmployeeId int NULL REFERENCES dbo.Employees(EmployeeId), ReviewedAt datetime2 NULL;
IF COL_LENGTH('dbo.StockCheckDetails','CountedByEmployeeId') IS NULL
    ALTER TABLE dbo.StockCheckDetails ADD CountedByEmployeeId int NULL REFERENCES dbo.Employees(EmployeeId),
        CountedAt datetime2 NULL, SnapshotStockVersion datetime2 NULL;
IF OBJECT_ID('dbo.StockCheckRecounts','U') IS NULL
BEGIN
    CREATE TABLE dbo.StockCheckRecounts
    (
        StockCheckDetailId int NOT NULL PRIMARY KEY REFERENCES dbo.StockCheckDetails(StockCheckDetailId),
        FirstQuantity decimal(18,2) NOT NULL CHECK(FirstQuantity>=0),
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),
        EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        RecordedAt datetime2 NOT NULL
    );
END;
IF OBJECT_ID('dbo.CountShortageTasks','U') IS NULL
    CREATE TABLE dbo.CountShortageTasks
    (
        StockCheckId int NOT NULL,
        SalesOrderId int NOT NULL,
        WarehouseId int NOT NULL,
        AssignedEmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        AssignedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Resolution nvarchar(250) NULL,
        ResolvedAt datetime2 NULL,
        CONSTRAINT PK_CountShortageTasks PRIMARY KEY(StockCheckId,SalesOrderId),
        CONSTRAINT FK_CountShortageTasks_Check FOREIGN KEY(StockCheckId,WarehouseId)
            REFERENCES dbo.StockChecks(StockCheckId,WarehouseId),
        CONSTRAINT FK_CountShortageTasks_Order FOREIGN KEY(SalesOrderId,WarehouseId) REFERENCES dbo.SalesOrders(SalesOrderId,WarehouseId)
    );
GO
CREATE OR ALTER VIEW dbo.WarehouseCountShortages AS
SELECT c.StockCheckId, c.WarehouseId, d.ProductId, 
       a.Available + CAST(SUM(d.ActualQuantity-d.SystemQuantity) AS decimal(28,2)) AS AfterFirstCount,
       a.Available + CAST(SUM(COALESCE(r.Quantity,d.ActualQuantity)-d.SystemQuantity) AS decimal(28,2)) AS AfterRecount
FROM dbo.StockChecks c JOIN dbo.StockCheckDetails d ON d.StockCheckId=c.StockCheckId
JOIN dbo.WarehouseLocations l ON l.LocationId=d.LocationId AND l.IsActive=1 AND l.IsQuarantine=0
JOIN dbo.SalesAvailability a ON a.WarehouseId=c.WarehouseId AND a.ProductId=d.ProductId
LEFT JOIN dbo.StockCheckRecounts r ON r.StockCheckDetailId=d.StockCheckDetailId
LEFT JOIN dbo.Stock s ON s.WarehouseId=c.WarehouseId AND s.ProductId=d.ProductId AND s.LocationId=d.LocationId
WHERE c.Status='COUNTING' AND c.EnforceRecount=1 AND a.Held>0
GROUP BY c.StockCheckId,c.WarehouseId,d.ProductId,a.Available
HAVING COUNT(d.ActualQuantity)=COUNT(*)
   AND SUM(CASE WHEN s.Quantity=d.SystemQuantity AND (d.SnapshotStockVersion IS NULL OR s.UpdatedAt=d.SnapshotStockVersion) THEN 0 ELSE 1 END)=0
   AND (a.Available + CAST(SUM(d.ActualQuantity-d.SystemQuantity) AS decimal(28,2))<0
        OR a.Available + CAST(SUM(COALESCE(r.Quantity,d.ActualQuantity)-d.SystemQuantity) AS decimal(28,2))<0);
GO
CREATE OR ALTER VIEW dbo.CountRelatedOrders AS
SELECT g.StockCheckId,o.SalesOrderId,CAST(SUM(r.Held) AS decimal(28,2)) AS Held
FROM dbo.WarehouseCountShortages g
JOIN dbo.SalesOrders o ON o.WarehouseId=g.WarehouseId
JOIN dbo.SalesOrderDetails d ON d.SalesOrderId=o.SalesOrderId AND d.ProductId=g.ProductId
JOIN dbo.SalesReservations r ON r.SalesOrderDetailId=d.SalesOrderDetailId AND r.Held>0
GROUP BY g.StockCheckId,o.SalesOrderId;
GO
CREATE OR ALTER PROCEDURE dbo.SetSalesReservationMode
    @Mode tinyint, @WarehouseId int = NULL, @RecountEnabled bit = NULL, @UserId int = NULL
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @Mode NOT IN(0,1,2) OR @Mode IS NULL THROW 51125,N'Chế độ giữ tồn không hợp lệ.',1;
    BEGIN TRANSACTION;
    EXEC dbo.LockSalesStock;
    IF @WarehouseId IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseId=@WarehouseId AND IsActive=1)
        THROW 51125,N'Chọn kho đang hoạt động.',1;

    -- A change of the legacy default affects only warehouses without a separate configuration.
    DECLARE @Scope table(WarehouseId int PRIMARY KEY);
    INSERT @Scope
    SELECT w.WarehouseId FROM dbo.Warehouses w
    WHERE w.WarehouseId=@WarehouseId OR (@WarehouseId IS NULL AND NOT EXISTS
      (SELECT 1 FROM dbo.WarehouseOperations o WHERE o.WarehouseId=w.WarehouseId));

    IF @Mode=0 AND EXISTS(
        SELECT 1 FROM dbo.SalesAvailability a JOIN @Scope s ON s.WarehouseId=a.WarehouseId WHERE a.Held>0
    ) THROW 51125,N'Kho còn lượng đang giữ. Chọn Tạm dừng duyệt đơn mới.',1;

    IF @Mode=1
    BEGIN
        INSERT dbo.SalesReservations(SalesOrderDetailId,Held)
        SELECT l.SalesOrderDetailId,l.Pending FROM dbo.SalesUnreservedLines l
        JOIN @Scope s ON s.WarehouseId=l.WarehouseId;
        IF EXISTS(SELECT 1 FROM dbo.SalesAvailability a JOIN @Scope s ON s.WarehouseId=a.WarehouseId WHERE a.Available<0)
            THROW 51120,N'Đơn mở tại kho còn thiếu hàng. Đối soát và xử lý trước khi bật giữ tồn.',1;
    END;
    IF @WarehouseId IS NULL
        UPDATE dbo.SalesReservationSettings SET Mode=@Mode WHERE Id=1;
    ELSE
    BEGIN
        UPDATE dbo.WarehouseOperations SET ReservationMode=@Mode,
            RecountEnabled=COALESCE(@RecountEnabled,RecountEnabled), UpdatedAt=SYSUTCDATETIME(), UpdatedByUserId=@UserId
        WHERE WarehouseId=@WarehouseId;
        IF @@ROWCOUNT=0
            INSERT dbo.WarehouseOperations(WarehouseId,ReservationMode,RecountEnabled,UpdatedByUserId)
            VALUES(@WarehouseId,@Mode,COALESCE(@RecountEnabled,0),@UserId);
    END;
    COMMIT;
END;
GO
CREATE OR ALTER TRIGGER dbo.TR_StockPostings_CountSnapshot ON dbo.StockPostings AFTER INSERT AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted i JOIN dbo.StockAdjustments a ON a.AdjustmentId=i.AdjustmentId
        JOIN dbo.StockCheckDetails d ON d.StockCheckId=a.StockCheckId
        LEFT JOIN dbo.Stock s ON s.WarehouseId=d.WarehouseId AND s.ProductId=d.ProductId AND s.LocationId=d.LocationId
        WHERE d.SnapshotStockVersion IS NOT NULL AND (s.StockId IS NULL OR s.UpdatedAt<>d.SnapshotStockVersion)
    ) THROW 51117,N'Tồn đã biến động từ khi bắt đầu kiểm kê.',1;
END;
GO
COMMIT;

