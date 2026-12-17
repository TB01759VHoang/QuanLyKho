SET NOCOUNT ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.OperationalOptions','U') IS NULL
BEGIN
    CREATE TABLE dbo.OperationalOptions
    (
        Id tinyint NOT NULL PRIMARY KEY CHECK(Id=1),
        MultiUnitEnabled bit NOT NULL,
        UpdatedAt datetime2 NULL,
        UpdatedByUserId int NULL REFERENCES dbo.Users(UserId)
    );
    INSERT dbo.OperationalOptions(Id,MultiUnitEnabled) VALUES(1,0);
END;
IF OBJECT_ID('dbo.ProductUnitConversions','U') IS NULL
BEGIN
    CREATE TABLE dbo.ProductUnitConversions
    (
        ProductId int NOT NULL REFERENCES dbo.Products(ProductId) ON DELETE CASCADE,
        UnitId int NOT NULL REFERENCES dbo.Units(UnitId),
        Factor decimal(12,4) NOT NULL CHECK(Factor>0),
        CanPurchase bit NOT NULL,
        CanSell bit NOT NULL,
        ListPrice decimal(18,2) NULL CHECK(ListPrice>0),
        IsActive bit NOT NULL,
        CONSTRAINT PK_ProductUnitConversions PRIMARY KEY(ProductId,UnitId),
        CONSTRAINT CK_ProductUnitConversions_Usable CHECK (
            (IsActive=0 OR CanPurchase=1 OR CanSell=1) AND (CanSell=0 OR ListPrice IS NOT NULL)
        )
    );
END;
IF COL_LENGTH('dbo.PurchaseOrderDetails','TransactionUnitId') IS NULL
    ALTER TABLE dbo.PurchaseOrderDetails ADD TransactionUnitId int NULL REFERENCES dbo.Units(UnitId),
        UnitLabel nvarchar(50) NULL, UnitFactor decimal(12,4) NULL,
        CONSTRAINT CK_PurchaseOrderDetails_TransactionUnit CHECK (
            (TransactionUnitId IS NULL AND UnitLabel IS NULL AND UnitFactor IS NULL)
            OR (TransactionUnitId IS NOT NULL AND UnitLabel IS NOT NULL AND UnitFactor IS NOT NULL AND UnitFactor>0)
        );
IF COL_LENGTH('dbo.SalesOrderDetails','TransactionUnitId') IS NULL
    ALTER TABLE dbo.SalesOrderDetails ADD TransactionUnitId int NULL REFERENCES dbo.Units(UnitId),
        UnitLabel nvarchar(50) NULL, UnitFactor decimal(12,4) NULL,
        CONSTRAINT CK_SalesOrderDetails_TransactionUnit CHECK (
            (TransactionUnitId IS NULL AND UnitLabel IS NULL AND UnitFactor IS NULL)
            OR (TransactionUnitId IS NOT NULL AND UnitLabel IS NOT NULL AND UnitFactor IS NOT NULL AND UnitFactor>0)
        );
COMMIT;

