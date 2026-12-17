-- Sprint 1 only: inactive shadow balances; never enables lot posting or changes Stock.
-- Apply after 011 using sqlcmd -b. Validate on an isolated restored copy first.
SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51200,'Cannot lock stock for lot foundation installation.',1;
IF OBJECT_ID('dbo.TransferLineProgress','V') IS NULL
    THROW 51201,'Apply migrations through 011 before lot foundation.',1;

IF OBJECT_ID('dbo.ProductLotSettings','U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductLotSettings(
        ProductId int NOT NULL PRIMARY KEY REFERENCES dbo.Products(ProductId),
        ExpiryRequired bit NOT NULL,
        TrackingEnabled bit NOT NULL CONSTRAINT DF_ProductLotSettings_Enabled DEFAULT(0),
        -- Removed only by a future, tested migration integrating every posting path.
        CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0)
    );
    CREATE TABLE dbo.InventoryLots(
        LotId int IDENTITY NOT NULL PRIMARY KEY,
        ProductId int NOT NULL REFERENCES dbo.Products(ProductId),
        LotCode nvarchar(80) NOT NULL,
        ManufactureDate date NULL,
        ExpiryDate date NULL,
        IsVerified bit NOT NULL,
        CreatedAt datetime2 NOT NULL CONSTRAINT DF_InventoryLots_Created DEFAULT SYSUTCDATETIME(),
        CONSTRAINT UQ_InventoryLots_Code UNIQUE(ProductId,LotCode),
        CONSTRAINT UQ_InventoryLots_Context UNIQUE(LotId,ProductId),
        CONSTRAINT CK_InventoryLots_Code CHECK(LEN(LTRIM(RTRIM(LotCode)))>0),
        CONSTRAINT CK_InventoryLots_Dates CHECK(ManufactureDate IS NULL OR ExpiryDate IS NULL OR ManufactureDate<=ExpiryDate),
        CONSTRAINT CK_InventoryLots_Unverified CHECK(
            (IsVerified=1 AND LotCode<>N'__UNVERIFIED__') OR
            (IsVerified=0 AND LotCode=N'__UNVERIFIED__' AND ManufactureDate IS NULL AND ExpiryDate IS NULL))
    );
    CREATE UNIQUE INDEX UX_InventoryLots_Unverified ON dbo.InventoryLots(ProductId) WHERE IsVerified=0;
    CREATE TABLE dbo.StockLotBalances(
        WarehouseId int NOT NULL,
        LocationId int NOT NULL,
        ProductId int NOT NULL,
        LotId int NOT NULL,
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),
        Version rowversion NOT NULL,
        CONSTRAINT PK_StockLotBalances PRIMARY KEY(WarehouseId,LocationId,ProductId,LotId),
        CONSTRAINT FK_StockLotBalances_Stock FOREIGN KEY(WarehouseId,LocationId,ProductId)
            REFERENCES dbo.Stock(WarehouseId,LocationId,ProductId),
        CONSTRAINT FK_StockLotBalances_Lot FOREIGN KEY(LotId,ProductId)
            REFERENCES dbo.InventoryLots(LotId,ProductId)
    );
    CREATE TABLE dbo.LotMigrationRuns(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY,
        WarehouseId int NOT NULL REFERENCES dbo.Warehouses(WarehouseId),
        ProductId int NOT NULL REFERENCES dbo.Products(ProductId),
        ExpiryRequired bit NOT NULL,
        PreparedBy int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        PreparedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        PhysicalQuantity decimal(28,2) NOT NULL,
        HeldQuantity decimal(28,2) NOT NULL,
        OutboundTransit decimal(28,2) NOT NULL,
        InboundTransit decimal(28,2) NOT NULL,
        CONSTRAINT UQ_LotMigrationRuns_Scope UNIQUE(WarehouseId,ProductId),
        CONSTRAINT UQ_LotMigrationRuns_Context UNIQUE(RequestId,WarehouseId,ProductId)
    );
    CREATE TABLE dbo.LotOpeningBalances(
        RequestId uniqueidentifier NOT NULL,
        WarehouseId int NOT NULL,
        LocationId int NOT NULL,
        ProductId int NOT NULL,
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>=0),
        StockUpdatedAt datetime2 NOT NULL,
        CONSTRAINT PK_LotOpeningBalances PRIMARY KEY(RequestId,LocationId),
        CONSTRAINT FK_LotOpeningBalances_Run FOREIGN KEY(RequestId,WarehouseId,ProductId)
            REFERENCES dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId),
        CONSTRAINT FK_LotOpeningBalances_Location FOREIGN KEY(LocationId,WarehouseId)
            REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
    );
END;
-- A rerun must fail clearly on a manually incomplete installation.
IF OBJECT_ID('dbo.InventoryLots','U') IS NULL OR OBJECT_ID('dbo.StockLotBalances','U') IS NULL
    OR OBJECT_ID('dbo.LotMigrationRuns','U') IS NULL OR OBJECT_ID('dbo.LotOpeningBalances','U') IS NULL
    THROW 51210,'Incomplete lot foundation schema; restore or reconcile before retrying.',1;
COMMIT;
GO
CREATE OR ALTER PROCEDURE dbo.PrepareLotOpening
    @RequestId uniqueidentifier, @WarehouseId int, @ProductId int, @EmployeeId int, @ExpiryRequired bit
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT<>0 THROW 51202,'PrepareLotOpening requires its own transaction.',1;
    IF @RequestId IS NULL OR @WarehouseId IS NULL OR @ProductId IS NULL OR @EmployeeId IS NULL OR @ExpiryRequired IS NULL
        THROW 51203,'All preparation parameters are required.',1;
    SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
    BEGIN TRY
        BEGIN TRANSACTION;
        DECLARE @lock int;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',
            @LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 51204,'Cannot lock stock for opening snapshot.',1;
        IF EXISTS(SELECT 1 FROM dbo.LotMigrationRuns WHERE RequestId=@RequestId)
        BEGIN
            IF NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns WHERE RequestId=@RequestId
                AND WarehouseId=@WarehouseId AND ProductId=@ProductId AND PreparedBy=@EmployeeId AND ExpiryRequired=@ExpiryRequired)
                THROW 51205,'Request ID reused with different preparation parameters.',1;
            COMMIT;
            SELECT @RequestId AS RequestId,CAST(1 AS bit) AS AlreadyPrepared;
            RETURN;
        END;
        IF NOT EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseId=@WarehouseId AND IsActive=1)
            OR NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductId=@ProductId AND IsActive=1)
            OR NOT EXISTS(SELECT 1 FROM dbo.Employees WHERE EmployeeId=@EmployeeId AND IsActive=1)
            THROW 51206,'Active warehouse, product and employee required.',1;
        IF EXISTS(SELECT 1 FROM dbo.LotMigrationRuns WHERE WarehouseId=@WarehouseId AND ProductId=@ProductId)
            THROW 51207,'Opening scope already prepared; reconcile it instead of resnapshotting.',1;
        IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE ProductId=@ProductId
            AND (ExpiryRequired<>@ExpiryRequired OR TrackingEnabled=1))
            THROW 51208,'Product lot policy differs from the existing preparation.',1;
        IF NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE ProductId=@ProductId)
            INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired) VALUES(@ProductId,@ExpiryRequired);
        IF NOT EXISTS(SELECT 1 FROM dbo.InventoryLots WHERE ProductId=@ProductId AND IsVerified=0)
            INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES(@ProductId,N'__UNVERIFIED__',0);
        DECLARE @lot int=(SELECT LotId FROM dbo.InventoryLots WHERE ProductId=@ProductId AND IsVerified=0);
        IF EXISTS(SELECT 1 FROM dbo.StockLotBalances WHERE WarehouseId=@WarehouseId AND ProductId=@ProductId)
            THROW 51209,'Unexpected preexisting lot balances; manual reconciliation required.',1;
        INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,
            PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
        SELECT @RequestId,@WarehouseId,@ProductId,@ExpiryRequired,@EmployeeId,
            COALESCE((SELECT SUM(CONVERT(decimal(28,2),Quantity)) FROM dbo.Stock WITH(UPDLOCK,HOLDLOCK)
                WHERE WarehouseId=@WarehouseId AND ProductId=@ProductId),0),
            COALESCE((SELECT Held FROM dbo.SalesAvailability WHERE WarehouseId=@WarehouseId AND ProductId=@ProductId),0),
            COALESCE((SELECT SUM(CONVERT(decimal(28,2),p.Pending)) FROM dbo.TransferLineProgress p
                JOIN dbo.StockTransferDetails d ON d.TransferDetailId=p.TransferDetailId
                JOIN dbo.StockTransfers h ON h.TransferId=d.TransferId
                WHERE h.FromWarehouseId=@WarehouseId AND d.ProductId=@ProductId),0),
            COALESCE((SELECT SUM(CONVERT(decimal(28,2),p.Pending)) FROM dbo.TransferLineProgress p
                JOIN dbo.StockTransferDetails d ON d.TransferDetailId=p.TransferDetailId
                JOIN dbo.StockTransfers h ON h.TransferId=d.TransferId
                WHERE h.ToWarehouseId=@WarehouseId AND d.ProductId=@ProductId),0);
        INSERT dbo.LotOpeningBalances(RequestId,WarehouseId,LocationId,ProductId,Quantity,StockUpdatedAt)
            SELECT @RequestId,WarehouseId,LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock
            WHERE WarehouseId=@WarehouseId AND ProductId=@ProductId;
        INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
            SELECT WarehouseId,LocationId,ProductId,@lot,Quantity FROM dbo.LotOpeningBalances WHERE RequestId=@RequestId;
        COMMIT;
        SELECT @RequestId AS RequestId,CAST(0 AS bit) AS AlreadyPrepared;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK;
        THROW;
    END CATCH;
END;
GO
-- This reports a shadow snapshot, NOT operational availability or a lot stock card.
CREATE OR ALTER VIEW dbo.LotFoundationReconciliation AS
    SELECT r.RequestId,s.WarehouseId,s.LocationId,s.ProductId,s.Quantity AS CurrentStock,
        COALESCE(b.Quantity,0) AS ShadowLots,
        CONVERT(decimal(28,2),s.Quantity)-COALESCE(b.Quantity,0) AS Difference,
        o.Quantity AS OpeningStock,
        CONVERT(bit,CASE WHEN o.LocationId IS NULL OR o.StockUpdatedAt<>s.UpdatedAt OR o.Quantity<>s.Quantity THEN 1 ELSE 0 END) AS StockChanged
    FROM dbo.Stock s
    JOIN dbo.LotMigrationRuns r ON r.WarehouseId=s.WarehouseId AND r.ProductId=s.ProductId
    LEFT JOIN dbo.LotOpeningBalances o ON o.RequestId=r.RequestId AND o.LocationId=s.LocationId
    OUTER APPLY(SELECT SUM(CONVERT(decimal(28,2),Quantity)) Quantity FROM dbo.StockLotBalances b
        WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId) b;
GO
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
BEGIN
    DENY INSERT,UPDATE,DELETE ON dbo.ProductLotSettings TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.InventoryLots TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.StockLotBalances TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.LotMigrationRuns TO warehouse_stock_operator;
    DENY INSERT,UPDATE,DELETE ON dbo.LotOpeningBalances TO warehouse_stock_operator;
END;
GO
