-- Export preparation only. Does not activate lots or change the posting dispatcher.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 51700,'Fresh session on isolated lot database required.',1;
IF OBJECT_ID('dbo.LotEligibleBalances','V') IS NULL OR OBJECT_ID('dbo.WarehouseLotPolicies','U') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 51701,'Migration 016 and intact activation guard required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51702,'Cannot lock export draft installation.',1;
IF OBJECT_ID('dbo.LotExportDrafts','U') IS NULL
BEGIN
    CREATE TABLE dbo.LotExportDrafts(
        RequestId uniqueidentifier NOT NULL PRIMARY KEY,
        ExportId int NOT NULL,
        WarehouseId int NOT NULL,
        SalesOrderId int NOT NULL REFERENCES dbo.SalesOrders(SalesOrderId),
        Revision int NOT NULL CHECK(Revision>0),
        ExpectedRevision int NOT NULL CHECK(ExpectedRevision>=0),
        EmployeeId int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        SourceVersion char(64) NOT NULL,
        PolicyVersion binary(8) NOT NULL,
        PlannedWarehouseDate date NOT NULL,
        RequestHash char(64) NOT NULL,
        LineCount int NOT NULL CHECK(LineCount BETWEEN 1 AND 500),
        CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        CONSTRAINT CK_LotExportDrafts_Revision CHECK(Revision=ExpectedRevision+1),
        CONSTRAINT UQ_LotExportDrafts_Revision UNIQUE(ExportId,Revision),
        CONSTRAINT UQ_LotExportDrafts_Context UNIQUE(RequestId,ExportId,WarehouseId),
        CONSTRAINT FK_LotExportDrafts_Receipt FOREIGN KEY(ExportId,WarehouseId) REFERENCES dbo.ExportReceipts(ExportId,WarehouseId)
    );
    -- Snapshot source IDs do not FK to transient ExportDetails that Edit replaces.
    CREATE TABLE dbo.LotExportDraftLines(
        RequestId uniqueidentifier NOT NULL,
        ExportId int NOT NULL,
        WarehouseId int NOT NULL,
        ExportDetailId int NOT NULL,
        SalesOrderDetailId int NOT NULL,
        ProductId int NOT NULL,
        LotId int NOT NULL,
        LocationId int NOT NULL,
        Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),
        ExpectedBalanceVersion binary(8) NOT NULL,
        UnitFactor decimal(12,4) NOT NULL CHECK(UnitFactor>0),
        ApprovedUnitPrice decimal(18,2) NOT NULL CHECK(ApprovedUnitPrice>=0),
        CONSTRAINT PK_LotExportDraftLines PRIMARY KEY(RequestId,ExportDetailId,LotId),
        CONSTRAINT FK_LotExportDraftLines_Header FOREIGN KEY(RequestId,ExportId,WarehouseId) REFERENCES dbo.LotExportDrafts(RequestId,ExportId,WarehouseId),
        CONSTRAINT FK_LotExportDraftLines_Lot FOREIGN KEY(LotId,ProductId) REFERENCES dbo.InventoryLots(LotId,ProductId),
        CONSTRAINT FK_LotExportDraftLines_Location FOREIGN KEY(LocationId,WarehouseId) REFERENCES dbo.WarehouseLocations(LocationId,WarehouseId)
    );
END;
IF OBJECT_ID('dbo.LotExportDraftLines','U') IS NULL THROW 51703,'Incomplete export draft schema; inspect before retrying.',1;
COMMIT;
