-- Preparation only. Not part of default demo setup; no posting/stock changes.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 51400,'Lot receipt preparation requires an isolated lot integration database.',1;
IF OBJECT_ID('dbo.LotOpeningVerifications','U') IS NULL
    THROW 51401,'Apply and verify lot foundation 012/013 before receipt preparation.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',
    @LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51402,'Cannot lock receipt draft installation.',1;
IF OBJECT_ID('dbo.LotReceiptDrafts','U') IS NULL
BEGIN
    CREATE TABLE dbo.LotReceiptDrafts(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY,
        ImportId int NOT NULL,
        WarehouseId int NOT NULL,
        ImportCheckId int NOT NULL,
        Revision int NOT NULL CHECK(Revision>0),
        ExpectedRevision int NOT NULL CHECK(ExpectedRevision>=0),
        EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        RequestHash char(64) NOT NULL,
        LineCount int NOT NULL CHECK(LineCount BETWEEN 1 AND 500),
        CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_LotReceiptDrafts_Revision CHECK(Revision=ExpectedRevision+1),
        CONSTRAINT UQ_LotReceiptDrafts_Revision UNIQUE(ImportId,Revision),
        CONSTRAINT UQ_LotReceiptDrafts_Context UNIQUE(RequestId,ImportId,WarehouseId),
        -- Inspection/line IDs below are immutable audit snapshots. The existing Edit
        -- workflow deletes inspections and replaces lines; retaining FKs to those
        -- transient rows would break editing. Posting must revalidate current sources.
        CONSTRAINT FK_LotReceiptDrafts_Receipt FOREIGN KEY(ImportId,WarehouseId)
            REFERENCES dbo.ImportReceipts(ImportId,WarehouseId)
    );
    CREATE TABLE dbo.LotReceiptDraftLines(
        RequestId uniqueidentifier NOT NULL,
        ImportId int NOT NULL,
        WarehouseId int NOT NULL,
        ImportDetailId int NOT NULL,
        ProductId int NOT NULL REFERENCES dbo.ProductLotSettings(ProductId),
        ExistingLotId int NULL,
        LotCode nvarchar(80) NOT NULL,
        ManufactureDate date NULL,
        ExpiryDate date NULL,
        GoodLocationId int NOT NULL,
        QuarantineLocationId int NULL,
        GoodQuantity decimal(18,2) NOT NULL CHECK(GoodQuantity>=0),
        BadQuantity decimal(18,2) NOT NULL CHECK(BadQuantity>=0),
        UnitFactor decimal(12,4) NOT NULL CHECK(UnitFactor>0),
        ApprovedUnitPrice decimal(18,2) NOT NULL CHECK(ApprovedUnitPrice>=0),
        CONSTRAINT PK_LotReceiptDraftLines PRIMARY KEY(RequestId,ImportDetailId,LotCode),
        CONSTRAINT FK_LotReceiptDraftLines_Draft FOREIGN KEY(RequestId,ImportId,WarehouseId)
            REFERENCES dbo.LotReceiptDrafts(RequestId,ImportId,WarehouseId),
        CONSTRAINT FK_LotReceiptDraftLines_GoodLocation FOREIGN KEY(GoodLocationId,WarehouseId)
            REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
        CONSTRAINT FK_LotReceiptDraftLines_Quarantine FOREIGN KEY(QuarantineLocationId,WarehouseId)
            REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId),
        CONSTRAINT FK_LotReceiptDraftLines_Lot FOREIGN KEY(ExistingLotId,ProductId)
            REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT CK_LotReceiptDraftLines_Code CHECK(LEN(LTRIM(RTRIM(LotCode)))>0 AND LotCode<>N'__UNVERIFIED__'),
        CONSTRAINT CK_LotReceiptDraftLines_Dates CHECK(ManufactureDate IS NULL OR ExpiryDate IS NULL OR ManufactureDate<=ExpiryDate),
        CONSTRAINT CK_LotReceiptDraftLines_Quantity CHECK(GoodQuantity+BadQuantity>0 AND (BadQuantity=0 OR QuarantineLocationId IS NOT NULL))
    );
END;
IF OBJECT_ID('dbo.LotReceiptDraftLines','U') IS NULL
    THROW 51403,'Incomplete receipt draft installation; inspect before retrying.',1;
COMMIT;
