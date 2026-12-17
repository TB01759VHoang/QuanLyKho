-- Inactive migration preparation only. No change to Stock, posting or availability.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID('dbo.LotFoundationReconciliation','V') IS NULL
    THROW 51300,'Install lot foundation 012 before opening verification.',1;
BEGIN TRANSACTION;
DECLARE @installLock int;
EXEC @installLock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=15000;
IF @installLock<0 THROW 51301,'Cannot lock opening verification installation.',1;
IF OBJECT_ID('dbo.LotOpeningVerifications','U') IS NULL
    CREATE TABLE dbo.LotOpeningVerifications(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY,
        MigrationRequestId uniqueidentifier NOT NULL,
        WarehouseId int NOT NULL,
        LocationId int NOT NULL,
        ProductId int NOT NULL,
        FromLotId int NOT NULL,
        ToLotId int NOT NULL,
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
        LotCode nvarchar(80) NOT NULL,
        ManufactureDate date NULL,
        ExpiryDate date NULL,
        ExpectedSourceVersion binary(8) NOT NULL,
        VerifiedBy int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        EvidenceNote nvarchar(500) NOT NULL CHECK(LEN(LTRIM(RTRIM(EvidenceNote)))>0),
        VerifiedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT FK_LotOpeningVerifications_Run FOREIGN KEY(MigrationRequestId,WarehouseId,ProductId)
            REFERENCES dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId),
        CONSTRAINT FK_LotOpeningVerifications_Location FOREIGN KEY(LocationId,WarehouseId)
            REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
        CONSTRAINT FK_LotOpeningVerifications_From FOREIGN KEY(FromLotId,ProductId)
            REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_LotOpeningVerifications_To FOREIGN KEY(ToLotId,ProductId)
            REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT CK_LotOpeningVerifications_DifferentLots CHECK(FromLotId<>ToLotId)
    );
COMMIT;
GO
CREATE OR ALTER PROCEDURE dbo.VerifyLotOpening
    @RequestId uniqueidentifier,@MigrationRequestId uniqueidentifier,@LocationId int,
    @LotCode nvarchar(4000),@ManufactureDate date,@ExpiryDate date,
    @Quantity decimal(28,8),@ExpectedSourceVersion varbinary(8000),
    @EmployeeId int,@EvidenceNote nvarchar(4000)
AS
BEGIN
    SET NOCOUNT ON;
    SET XACT_ABORT ON;
    IF @@TRANCOUNT<>0 THROW 51302,'Opening verification requires its own transaction.',1;
    SET @LotCode=LTRIM(RTRIM(@LotCode));
    SET @EvidenceNote=LTRIM(RTRIM(@EvidenceNote));
    IF @RequestId IS NULL OR @MigrationRequestId IS NULL OR @LocationId IS NULL OR @EmployeeId IS NULL
        OR @Quantity IS NULL OR @Quantity<=0 OR @Quantity>9999999999999999.99 OR @Quantity<>ROUND(@Quantity,2)
        OR @ExpectedSourceVersion IS NULL OR DATALENGTH(@ExpectedSourceVersion)<>8
        OR NULLIF(@LotCode,N'') IS NULL OR DATALENGTH(@LotCode)>160 OR @LotCode=N'__UNVERIFIED__'
        OR NULLIF(@EvidenceNote,N'') IS NULL OR DATALENGTH(@EvidenceNote)>1000
        OR (@ManufactureDate IS NOT NULL AND @ExpiryDate IS NOT NULL AND @ManufactureDate>@ExpiryDate)
        THROW 51303,'Valid base quantity, lot metadata, source version and verification evidence required.',1;
    SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
    BEGIN TRY
        BEGIN TRANSACTION;
        DECLARE @lock int,@warehouse int,@product int,@expiryRequired bit,@sourceLot int,@targetLot int,
            @remaining decimal(18,2),@sourceVersion binary(8);
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',
            @LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 51304,'Cannot lock stock for opening verification.',1;
        IF EXISTS(SELECT 1 FROM dbo.LotOpeningVerifications WHERE RequestId=@RequestId)
        BEGIN
            IF NOT EXISTS(SELECT 1 FROM dbo.LotOpeningVerifications WHERE RequestId=@RequestId
                AND MigrationRequestId=@MigrationRequestId AND LocationId=@LocationId AND Quantity=@Quantity
                AND CONVERT(varbinary(160),LotCode)=CONVERT(varbinary(160),@LotCode)
                AND (ManufactureDate=@ManufactureDate OR (ManufactureDate IS NULL AND @ManufactureDate IS NULL))
                AND (ExpiryDate=@ExpiryDate OR (ExpiryDate IS NULL AND @ExpiryDate IS NULL))
                AND ExpectedSourceVersion=@ExpectedSourceVersion AND VerifiedBy=@EmployeeId
                AND CONVERT(varbinary(1000),EvidenceNote)=CONVERT(varbinary(1000),@EvidenceNote))
                THROW 51305,'Verification request reused with different parameters.',1;
            COMMIT;
            SELECT ToLotId AS LotId,CAST(1 AS bit) AS AlreadyVerified
                FROM dbo.LotOpeningVerifications WHERE RequestId=@RequestId;
            RETURN;
        END;
        SELECT @warehouse=r.WarehouseId,@product=r.ProductId,@expiryRequired=p.ExpiryRequired
        FROM dbo.LotMigrationRuns r JOIN dbo.ProductLotSettings p ON p.ProductId=r.ProductId
        WHERE r.RequestId=@MigrationRequestId AND p.TrackingEnabled=0;
        IF @warehouse IS NULL OR NOT EXISTS(SELECT 1 FROM dbo.Employees WHERE EmployeeId=@EmployeeId AND IsActive=1)
            OR NOT EXISTS(SELECT 1 FROM dbo.Warehouses WHERE WarehouseId=@warehouse AND IsActive=1)
            OR NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductId=@product AND IsActive=1)
            OR NOT EXISTS(SELECT 1 FROM dbo.WarehouseLocations WHERE LocationId=@LocationId AND WarehouseId=@warehouse AND IsActive=1)
            OR NOT EXISTS(SELECT 1 FROM dbo.LotOpeningBalances WHERE RequestId=@MigrationRequestId AND LocationId=@LocationId)
            THROW 51306,'Active opening scope, local location and employee required.',1;
        IF @expiryRequired=1 AND @ExpiryDate IS NULL
            THROW 51307,'Expiry date is required by the product lot policy.',1;
        IF EXISTS(SELECT 1 FROM dbo.LotFoundationReconciliation
            WHERE RequestId=@MigrationRequestId AND (Difference<>0 OR StockChanged=1))
            THROW 51308,'Stock changed since opening preparation; reconcile before verifying.',1;
        SELECT @sourceLot=b.LotId,@remaining=b.Quantity,@sourceVersion=b.Version
        FROM dbo.StockLotBalances b WITH(UPDLOCK,HOLDLOCK)
        JOIN dbo.InventoryLots l ON l.LotId=b.LotId AND l.ProductId=b.ProductId AND l.IsVerified=0
        WHERE b.WarehouseId=@warehouse AND b.LocationId=@LocationId AND b.ProductId=@product;
        IF @sourceVersion IS NULL OR @sourceVersion<>@ExpectedSourceVersion
            THROW 51309,'Unverified lot balance changed; reload the opening allocation.',1;
        IF @Quantity>@remaining THROW 51310,'Verification exceeds remaining unverified quantity.',1;
        SELECT @targetLot=LotId FROM dbo.InventoryLots WHERE ProductId=@product AND LotCode=@LotCode;
        IF @targetLot IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.InventoryLots WHERE LotId=@targetLot AND IsVerified=1
            AND CONVERT(varbinary(160),LotCode)=CONVERT(varbinary(160),@LotCode)
            AND (ManufactureDate=@ManufactureDate OR (ManufactureDate IS NULL AND @ManufactureDate IS NULL))
            AND (ExpiryDate=@ExpiryDate OR (ExpiryDate IS NULL AND @ExpiryDate IS NULL)))
            THROW 51311,'Existing product lot has different metadata; it cannot be overwritten.',1;
        IF @targetLot IS NULL
        BEGIN
            INSERT dbo.InventoryLots(ProductId,LotCode,ManufactureDate,ExpiryDate,IsVerified)
                VALUES(@product,@LotCode,@ManufactureDate,@ExpiryDate,1);
            SET @targetLot=SCOPE_IDENTITY();
        END;
        UPDATE dbo.StockLotBalances SET Quantity=Quantity-CONVERT(decimal(18,2),@Quantity)
        WHERE WarehouseId=@warehouse AND LocationId=@LocationId AND ProductId=@product AND LotId=@sourceLot;
        UPDATE dbo.StockLotBalances SET Quantity=Quantity+CONVERT(decimal(18,2),@Quantity)
        WHERE WarehouseId=@warehouse AND LocationId=@LocationId AND ProductId=@product AND LotId=@targetLot;
        IF @@ROWCOUNT=0
            INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
            VALUES(@warehouse,@LocationId,@product,@targetLot,CONVERT(decimal(18,2),@Quantity));
        INSERT dbo.LotOpeningVerifications(RequestId,MigrationRequestId,WarehouseId,LocationId,ProductId,FromLotId,ToLotId,
            Quantity,LotCode,ManufactureDate,ExpiryDate,ExpectedSourceVersion,VerifiedBy,EvidenceNote)
        VALUES(@RequestId,@MigrationRequestId,@warehouse,@LocationId,@product,@sourceLot,@targetLot,
            CONVERT(decimal(18,2),@Quantity),@LotCode,@ManufactureDate,@ExpiryDate,@ExpectedSourceVersion,@EmployeeId,@EvidenceNote);
        IF EXISTS(SELECT 1 FROM dbo.LotFoundationReconciliation WHERE RequestId=@MigrationRequestId AND Difference<>0)
            THROW 51312,'Opening verification failed to conserve physical stock.',1;
        COMMIT;
        SELECT @targetLot AS LotId,CAST(0 AS bit) AS AlreadyVerified;
    END TRY
    BEGIN CATCH
        IF XACT_STATE()<>0 ROLLBACK;
        THROW;
    END CATCH;
END;
GO
-- Deliberately no new EXECUTE grant: the future application entry point must enforce its permission and warehouse scope.
IF DATABASE_PRINCIPAL_ID('warehouse_stock_operator') IS NOT NULL
    DENY INSERT,UPDATE,DELETE ON dbo.LotOpeningVerifications TO warehouse_stock_operator;
GO
