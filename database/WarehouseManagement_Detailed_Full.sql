/*
    Warehouse Management - detailed course-project database.
    SQL Server 2019+. Open in SSMS and execute the whole file.
    Requires CREATE DATABASE permission.
*/
USE master;
GO
SET NOCOUNT ON;
SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT <> 0
    THROW 51000, 'Open a fresh query window to install this database.', 1;
IF DB_ID(N'WarehouseManagement_Detailed') IS NOT NULL
    THROW 51000, 'WarehouseManagement_Detailed already exists.', 1;
CREATE DATABASE [WarehouseManagement_Detailed];

BEGIN TRY
    EXEC [WarehouseManagement_Detailed].sys.sp_executesql N'
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
SET XACT_ABORT ON;
BEGIN TRANSACTION;
EXEC sys.sp_executesql N''/* 1. USERS AND STAFF (7) */
CREATE TABLE Departments (
    DepartmentId INT IDENTITY PRIMARY KEY,
    DepartmentName NVARCHAR(100) NOT NULL UNIQUE
);

CREATE TABLE Employees (
    EmployeeId INT IDENTITY PRIMARY KEY,
    DepartmentId INT NULL,
    EmployeeCode VARCHAR(20) NOT NULL UNIQUE,
    FullName NVARCHAR(120) NOT NULL,
    Phone VARCHAR(20) NULL,
    Email VARCHAR(120) NULL,
    HireDate DATE NULL,
    IsActive BIT NOT NULL DEFAULT 1,
    FOREIGN KEY (DepartmentId) REFERENCES Departments(DepartmentId)
);

CREATE TABLE Users (
    UserId INT IDENTITY PRIMARY KEY,
    EmployeeId INT NULL,
    UserName VARCHAR(50) NOT NULL UNIQUE,
    PasswordHash NVARCHAR(500) NOT NULL,
    IsActive BIT NOT NULL DEFAULT 1,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    FOREIGN KEY (EmployeeId) REFERENCES Employees(EmployeeId)
);

CREATE TABLE Roles (
    RoleId INT IDENTITY PRIMARY KEY,
    RoleName NVARCHAR(50) NOT NULL UNIQUE
);

CREATE TABLE Permissions (
    PermissionId INT IDENTITY PRIMARY KEY,
    PermissionCode VARCHAR(50) NOT NULL UNIQUE,
    PermissionName NVARCHAR(100) NOT NULL
);

CREATE TABLE UserRoles (
    UserId INT NOT NULL,
    RoleId INT NOT NULL,
    PRIMARY KEY (UserId, RoleId),
    FOREIGN KEY (UserId) REFERENCES Users(UserId),
    FOREIGN KEY (RoleId) REFERENCES Roles(RoleId)
);

CREATE TABLE RolePermissions (
    RoleId INT NOT NULL,
    PermissionId INT NOT NULL,
    PRIMARY KEY (RoleId, PermissionId),
    FOREIGN KEY (RoleId) REFERENCES Roles(RoleId),
    FOREIGN KEY (PermissionId) REFERENCES Permissions(PermissionId)
);
/* 2. WAREHOUSE LOCATIONS (5) */
CREATE TABLE Warehouses (
    WarehouseId INT IDENTITY PRIMARY KEY,
    WarehouseCode VARCHAR(20) NOT NULL UNIQUE,
    WarehouseName NVARCHAR(120) NOT NULL,
    Address NVARCHAR(250) NULL,
    Phone VARCHAR(20) NULL,
    IsActive BIT NOT NULL DEFAULT 1
);

CREATE TABLE WarehouseAreas (
    AreaId INT IDENTITY PRIMARY KEY,
    WarehouseId INT NOT NULL,
    AreaName NVARCHAR(80) NOT NULL,
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId),
    CONSTRAINT UQ_WarehouseAreas UNIQUE (WarehouseId, AreaName)
);

CREATE TABLE WarehouseShelves (
    ShelfId INT IDENTITY PRIMARY KEY,
    AreaId INT NOT NULL,
    WarehouseId INT NOT NULL,
    ShelfCode VARCHAR(30) NOT NULL,
    FOREIGN KEY (AreaId) REFERENCES WarehouseAreas(AreaId),
    CONSTRAINT UQ_WarehouseShelves UNIQUE (AreaId, ShelfCode)
);

CREATE TABLE WarehouseLocations (
    LocationId INT IDENTITY PRIMARY KEY,
    ShelfId INT NOT NULL,
    WarehouseId INT NOT NULL,
    IsQuarantine BIT NOT NULL CONSTRAINT DF_Location_Quarantine DEFAULT 0,
    LocationCode VARCHAR(30) NOT NULL,
    IsActive BIT NOT NULL DEFAULT 1,
    FOREIGN KEY (ShelfId) REFERENCES WarehouseShelves(ShelfId),
    CONSTRAINT UQ_WarehouseLocations UNIQUE (ShelfId, LocationCode)
);

CREATE TABLE WarehouseEmployees (
    WarehouseId INT NOT NULL,
    EmployeeId INT NOT NULL,
    AssignedDate DATE NOT NULL DEFAULT CONVERT(date, SYSUTCDATETIME()),
    PRIMARY KEY (WarehouseId, EmployeeId),
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (EmployeeId) REFERENCES Employees(EmployeeId)
);
/* 3. PRODUCT CATALOG (8) */
CREATE TABLE Categories (
    CategoryId INT IDENTITY PRIMARY KEY,
    ParentCategoryId INT NULL,
    CategoryName NVARCHAR(100) NOT NULL UNIQUE,
    FOREIGN KEY (ParentCategoryId) REFERENCES Categories(CategoryId)
);

CREATE TABLE Brands (
    BrandId INT IDENTITY PRIMARY KEY,
    BrandName NVARCHAR(100) NOT NULL UNIQUE
);

CREATE TABLE Units (
    UnitId INT IDENTITY PRIMARY KEY,
    UnitName NVARCHAR(40) NOT NULL UNIQUE
);

CREATE TABLE Products (
    ProductId INT IDENTITY PRIMARY KEY,
    CategoryId INT NOT NULL,
    BrandId INT NULL,
    UnitId INT NOT NULL,
    ProductCode VARCHAR(30) NOT NULL UNIQUE,
    ProductName NVARCHAR(150) NOT NULL,
    Description NVARCHAR(500) NULL,
    MinStock DECIMAL(18,2) NOT NULL DEFAULT 0 CHECK (MinStock >= 0),
    IsActive BIT NOT NULL DEFAULT 1,
    FOREIGN KEY (CategoryId) REFERENCES Categories(CategoryId),
    FOREIGN KEY (BrandId) REFERENCES Brands(BrandId),
    FOREIGN KEY (UnitId) REFERENCES Units(UnitId)
);

CREATE TABLE ProductBarcodes (
    ProductBarcodeId INT IDENTITY PRIMARY KEY,
    ProductId INT NOT NULL,
    Barcode VARCHAR(60) NOT NULL UNIQUE,
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE ProductImages (
    ProductImageId INT IDENTITY PRIMARY KEY,
    ProductId INT NOT NULL,
    ImagePath NVARCHAR(300) NOT NULL,
    IsMain BIT NOT NULL DEFAULT 0,
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE ProductPrices (
    ProductPriceId INT IDENTITY PRIMARY KEY,
    ProductId INT NOT NULL,
    PriceType VARCHAR(20) NOT NULL CHECK (PriceType IN (''''COST'''',''''SELL'''')),
    Price DECIMAL(18,2) NOT NULL CHECK (Price >= 0),
    StartDate DATE NOT NULL,
    EndDate DATE NULL,
    CHECK (EndDate IS NULL OR EndDate >= StartDate),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE ProductSuppliers (
    ProductId INT NOT NULL,
    SupplierId INT NOT NULL,
    SupplierProductCode VARCHAR(50) NULL,
    PRIMARY KEY (ProductId, SupplierId)
    /* Supplier FK is added after Suppliers is created. */
);
/* 4. SUPPLIERS AND CUSTOMERS (6) */
CREATE TABLE Suppliers (
    SupplierId INT IDENTITY PRIMARY KEY,
    SupplierCode VARCHAR(20) NOT NULL UNIQUE,
    SupplierName NVARCHAR(150) NOT NULL,
    TaxCode VARCHAR(30) NULL,
    Phone VARCHAR(20) NULL,
    Email VARCHAR(120) NULL,
    IsActive BIT NOT NULL DEFAULT 1
);

CREATE TABLE SupplierContacts (
    SupplierContactId INT IDENTITY PRIMARY KEY,
    SupplierId INT NOT NULL,
    ContactName NVARCHAR(100) NOT NULL,
    Phone VARCHAR(20) NULL,
    Email VARCHAR(120) NULL,
    FOREIGN KEY (SupplierId) REFERENCES Suppliers(SupplierId)
);

CREATE TABLE SupplierAddresses (
    SupplierAddressId INT IDENTITY PRIMARY KEY,
    SupplierId INT NOT NULL,
    Address NVARCHAR(250) NOT NULL,
    FOREIGN KEY (SupplierId) REFERENCES Suppliers(SupplierId)
);

CREATE TABLE Customers (
    CustomerId INT IDENTITY PRIMARY KEY,
    CustomerCode VARCHAR(20) NOT NULL UNIQUE,
    CustomerName NVARCHAR(150) NOT NULL,
    Phone VARCHAR(20) NULL,
    Email VARCHAR(120) NULL,
    IsActive BIT NOT NULL DEFAULT 1
);

CREATE TABLE CustomerContacts (
    CustomerContactId INT IDENTITY PRIMARY KEY,
    CustomerId INT NOT NULL,
    ContactName NVARCHAR(100) NOT NULL,
    Phone VARCHAR(20) NULL,
    Email VARCHAR(120) NULL,
    FOREIGN KEY (CustomerId) REFERENCES Customers(CustomerId)
);

CREATE TABLE CustomerAddresses (
    CustomerAddressId INT IDENTITY PRIMARY KEY,
    CustomerId INT NOT NULL,
    Address NVARCHAR(250) NOT NULL,
    IsDefault BIT NOT NULL DEFAULT 0,
    FOREIGN KEY (CustomerId) REFERENCES Customers(CustomerId)
);
ALTER TABLE ProductSuppliers
ADD CONSTRAINT FK_ProductSuppliers_Product FOREIGN KEY (ProductId) REFERENCES Products(ProductId);
ALTER TABLE ProductSuppliers
ADD CONSTRAINT FK_ProductSuppliers_Supplier FOREIGN KEY (SupplierId) REFERENCES Suppliers(SupplierId);
/* 5. PURCHASE AND IMPORT (8) */
CREATE TABLE PurchaseRequests (
    PurchaseRequestId INT IDENTITY PRIMARY KEY,
    RequestCode VARCHAR(30) NOT NULL UNIQUE,
    RequestDate DATE NOT NULL DEFAULT CONVERT(date, SYSUTCDATETIME()),
    RequestedBy INT NOT NULL,
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''REJECTED'''',''''ORDERED'''')),
    FOREIGN KEY (RequestedBy) REFERENCES Employees(EmployeeId)
);

CREATE TABLE PurchaseRequestDetails (
    RequestDetailId INT IDENTITY PRIMARY KEY,
    PurchaseRequestId INT NOT NULL,
    ProductId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    FOREIGN KEY (PurchaseRequestId) REFERENCES PurchaseRequests(PurchaseRequestId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE PurchaseOrders (
    PurchaseOrderId INT IDENTITY PRIMARY KEY,
    OrderCode VARCHAR(30) NOT NULL UNIQUE,
    SupplierId INT NOT NULL,
    WarehouseId INT NOT NULL,
    OrderDate DATE NOT NULL DEFAULT CONVERT(date, SYSUTCDATETIME()),
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''PARTIAL'''',''''COMPLETED'''',''''CANCELLED'''')),
    FOREIGN KEY (SupplierId) REFERENCES Suppliers(SupplierId),
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId)
);

CREATE TABLE PurchaseOrderDetails (
    OrderDetailId INT IDENTITY PRIMARY KEY,
    PurchaseOrderId INT NOT NULL,
    ProductId INT NOT NULL,
    RequestDetailId INT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    UnitPrice DECIMAL(18,2) NOT NULL CHECK (UnitPrice >= 0),
    FOREIGN KEY (PurchaseOrderId) REFERENCES PurchaseOrders(PurchaseOrderId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE ImportReceipts (
    ImportId INT IDENTITY PRIMARY KEY,
    ImportCode VARCHAR(30) NOT NULL UNIQUE,
    PurchaseOrderId INT NULL,
    WarehouseId INT NOT NULL,
    SupplierId INT NOT NULL REFERENCES Suppliers(SupplierId),
    ImportDate DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CreatedBy INT NOT NULL,
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''CHECKING'''',''''COMPLETED'''',''''CANCELLED'''')),
    FOREIGN KEY (PurchaseOrderId) REFERENCES PurchaseOrders(PurchaseOrderId),
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (CreatedBy) REFERENCES Employees(EmployeeId)
);

CREATE TABLE ImportDetails (
    ImportDetailId INT IDENTITY PRIMARY KEY,
    ImportId INT NOT NULL,
    ProductId INT NOT NULL,
    PurchaseOrderId INT NULL,
    OrderDetailId INT NULL,
    LocationId INT NOT NULL,
    WarehouseId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    UnitCost DECIMAL(18,2) NOT NULL CHECK (UnitCost >= 0),
    FOREIGN KEY (ImportId) REFERENCES ImportReceipts(ImportId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId),
    FOREIGN KEY (LocationId) REFERENCES WarehouseLocations(LocationId)
);

CREATE TABLE ImportChecks (
    ImportCheckId INT IDENTITY PRIMARY KEY,
    ImportId INT NOT NULL,
    CheckedBy INT NOT NULL,
    CheckDate DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Result VARCHAR(20) NOT NULL CHECK (Result IN (''''PASS'''',''''FAIL'''',''''PARTIAL'''')),
    Note NVARCHAR(300) NULL,
    FOREIGN KEY (ImportId) REFERENCES ImportReceipts(ImportId),
    FOREIGN KEY (CheckedBy) REFERENCES Employees(EmployeeId)
);

CREATE TABLE ImportCheckDetails (
    ImportCheckDetailId INT IDENTITY PRIMARY KEY,
    ImportCheckId INT NOT NULL,
    ImportId INT NOT NULL,
    ImportDetailId INT NOT NULL,
    GoodQuantity DECIMAL(18,2) NOT NULL DEFAULT 0 CHECK (GoodQuantity >= 0),
    BadQuantity DECIMAL(18,2) NOT NULL DEFAULT 0 CHECK (BadQuantity >= 0),
    Note NVARCHAR(250) NULL,
    FOREIGN KEY (ImportCheckId) REFERENCES ImportChecks(ImportCheckId),
    FOREIGN KEY (ImportDetailId) REFERENCES ImportDetails(ImportDetailId),
    CHECK (GoodQuantity + BadQuantity > 0)
);
/* 6. SALES AND EXPORT (7) */
CREATE TABLE SalesOrders (
    SalesOrderId INT IDENTITY PRIMARY KEY,
    OrderCode VARCHAR(30) NOT NULL UNIQUE,
    CustomerId INT NOT NULL,
    WarehouseId INT NOT NULL,
    OrderDate DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''PREPARING'''',''''COMPLETED'''',''''CANCELLED'''')),
    FOREIGN KEY (CustomerId) REFERENCES Customers(CustomerId),
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId)
);

CREATE TABLE SalesOrderDetails (
    SalesOrderDetailId INT IDENTITY PRIMARY KEY,
    SalesOrderId INT NOT NULL,
    ProductId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    UnitPrice DECIMAL(18,2) NOT NULL CHECK (UnitPrice >= 0),
    FOREIGN KEY (SalesOrderId) REFERENCES SalesOrders(SalesOrderId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE ExportReceipts (
    ExportId INT IDENTITY PRIMARY KEY,
    ExportCode VARCHAR(30) NOT NULL UNIQUE,
    SalesOrderId INT NULL,
    WarehouseId INT NOT NULL,
    CustomerId INT NOT NULL REFERENCES Customers(CustomerId),
    ExportDate DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CreatedBy INT NOT NULL,
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''COMPLETED'''',''''CANCELLED'''')),
    FOREIGN KEY (SalesOrderId) REFERENCES SalesOrders(SalesOrderId),
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (CreatedBy) REFERENCES Employees(EmployeeId)
);

CREATE TABLE ExportDetails (
    ExportDetailId INT IDENTITY PRIMARY KEY,
    ExportId INT NOT NULL,
    ProductId INT NOT NULL,
    SalesOrderId INT NULL,
    SalesOrderDetailId INT NULL,
    LocationId INT NOT NULL,
    WarehouseId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    FOREIGN KEY (ExportId) REFERENCES ExportReceipts(ExportId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId),
    FOREIGN KEY (LocationId) REFERENCES WarehouseLocations(LocationId)
);

CREATE TABLE Deliveries (
    DeliveryId INT IDENTITY PRIMARY KEY,
    ExportId INT NOT NULL,
    DeliveryCode VARCHAR(30) NOT NULL UNIQUE,
    DeliveryAddress NVARCHAR(250) NOT NULL,
    DeliveryDate DATE NULL,
    DeliveryStatus VARCHAR(20) NOT NULL DEFAULT ''''WAITING''''
        CHECK (DeliveryStatus IN (''''WAITING'''',''''SHIPPING'''',''''DELIVERED'''',''''FAILED'''')),
    FOREIGN KEY (ExportId) REFERENCES ExportReceipts(ExportId)
);

CREATE TABLE DeliveryDetails (
    DeliveryDetailId INT IDENTITY PRIMARY KEY,
    DeliveryId INT NOT NULL,
    ExportId INT NOT NULL,
    ExportDetailId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    FOREIGN KEY (DeliveryId) REFERENCES Deliveries(DeliveryId),
    FOREIGN KEY (ExportDetailId) REFERENCES ExportDetails(ExportDetailId)
);

CREATE TABLE SalesReturns (
    SalesReturnId INT IDENTITY PRIMARY KEY,
    ReturnCode VARCHAR(30) NOT NULL UNIQUE,
    CustomerId INT NOT NULL,
    ExportId INT NOT NULL,
    ReturnDate DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    WarehouseId INT NOT NULL,
    CreatedBy INT NOT NULL REFERENCES Employees(EmployeeId),
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''COMPLETED'''',''''CANCELLED'''')),
    Reason NVARCHAR(250) NULL,
    FOREIGN KEY (CustomerId) REFERENCES Customers(CustomerId),
    FOREIGN KEY (ExportId) REFERENCES ExportReceipts(ExportId)
);
/* 7. STOCK CONTROL (7) */
CREATE TABLE Stock (
    StockId INT IDENTITY PRIMARY KEY,
    WarehouseId INT NOT NULL,
    LocationId INT NOT NULL,
    ProductId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL DEFAULT 0 CHECK (Quantity >= 0),
    UpdatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    CONSTRAINT UQ_Stock UNIQUE (WarehouseId, LocationId, ProductId),
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (LocationId) REFERENCES WarehouseLocations(LocationId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE StockTransfers (
    TransferId INT IDENTITY PRIMARY KEY,
    TransferCode VARCHAR(30) NOT NULL UNIQUE,
    FromWarehouseId INT NOT NULL,
    ToWarehouseId INT NOT NULL,
    TransferDate DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''COMPLETED'''',''''CANCELLED'''')),
    CreatedBy INT NOT NULL,
    FOREIGN KEY (FromWarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (ToWarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (CreatedBy) REFERENCES Employees(EmployeeId)
);

CREATE TABLE StockTransferDetails (
    TransferDetailId INT IDENTITY PRIMARY KEY,
    TransferId INT NOT NULL,
    FromWarehouseId INT NOT NULL,
    ToWarehouseId INT NOT NULL,
    ProductId INT NOT NULL,
    FromLocationId INT NOT NULL,
    ToLocationId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    FOREIGN KEY (TransferId) REFERENCES StockTransfers(TransferId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId),
    FOREIGN KEY (FromLocationId) REFERENCES WarehouseLocations(LocationId),
    FOREIGN KEY (ToLocationId) REFERENCES WarehouseLocations(LocationId)
);

CREATE TABLE StockChecks (
    StockCheckId INT IDENTITY PRIMARY KEY,
    CheckCode VARCHAR(30) NOT NULL UNIQUE,
    WarehouseId INT NOT NULL,
    CheckDate DATE NOT NULL DEFAULT CONVERT(date, SYSUTCDATETIME()),
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''COUNTING'''',''''APPROVED'''',''''CLOSED'''')),
    CreatedBy INT NOT NULL,
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (CreatedBy) REFERENCES Employees(EmployeeId)
);

CREATE TABLE StockCheckDetails (
    StockCheckDetailId INT IDENTITY PRIMARY KEY,
    StockCheckId INT NOT NULL,
    ProductId INT NOT NULL,
    LocationId INT NOT NULL,
    WarehouseId INT NOT NULL,
    SystemQuantity DECIMAL(18,2) NOT NULL CHECK (SystemQuantity >= 0),
    ActualQuantity DECIMAL(18,2) NULL CHECK (ActualQuantity IS NULL OR ActualQuantity >= 0),
    FOREIGN KEY (StockCheckId) REFERENCES StockChecks(StockCheckId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId),
    FOREIGN KEY (LocationId) REFERENCES WarehouseLocations(LocationId)
);

CREATE TABLE StockAdjustments (
    AdjustmentId INT IDENTITY PRIMARY KEY,
    AdjustmentCode VARCHAR(30) NOT NULL UNIQUE,
    StockCheckId INT NULL,
    WarehouseId INT NOT NULL,
    Reason NVARCHAR(250) NOT NULL,
    CreatedBy INT NOT NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''COMPLETED'''',''''REJECTED'''')),
    FOREIGN KEY (StockCheckId) REFERENCES StockChecks(StockCheckId),
    FOREIGN KEY (WarehouseId) REFERENCES Warehouses(WarehouseId),
    FOREIGN KEY (CreatedBy) REFERENCES Employees(EmployeeId)
);

CREATE TABLE StockAdjustmentDetails (
    AdjustmentDetailId INT IDENTITY PRIMARY KEY,
    AdjustmentId INT NOT NULL,
    StockCheckId INT NULL,
    StockCheckDetailId INT NULL,
    ProductId INT NOT NULL,
    LocationId INT NOT NULL,
    WarehouseId INT NOT NULL,
    QuantityChange DECIMAL(18,2) NOT NULL CHECK (QuantityChange <> 0),
    FOREIGN KEY (AdjustmentId) REFERENCES StockAdjustments(AdjustmentId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId),
    FOREIGN KEY (LocationId) REFERENCES WarehouseLocations(LocationId)
);
/* 8. RETURNS AND SYSTEM RECORDS (6) */
CREATE TABLE ReturnDetails (
    ReturnDetailId INT IDENTITY PRIMARY KEY,
    SalesReturnId INT NOT NULL,
    ProductId INT NOT NULL,
    WarehouseId INT NOT NULL,
    LocationId INT NOT NULL,
    ExportId INT NOT NULL,
    ExportDetailId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    Condition VARCHAR(20) NOT NULL CHECK (Condition IN (''''GOOD'''',''''DAMAGED'''')),
    FOREIGN KEY (SalesReturnId) REFERENCES SalesReturns(SalesReturnId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE PurchaseReturns (
    PurchaseReturnId INT IDENTITY PRIMARY KEY,
    ReturnCode VARCHAR(30) NOT NULL UNIQUE,
    SupplierId INT NOT NULL,
    ImportId INT NOT NULL,
    ReturnDate DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    WarehouseId INT NOT NULL,
    CreatedBy INT NOT NULL REFERENCES Employees(EmployeeId),
    Status VARCHAR(20) NOT NULL DEFAULT ''''NEW''''
        CHECK (Status IN (''''NEW'''',''''APPROVED'''',''''COMPLETED'''',''''CANCELLED'''')),
    Reason NVARCHAR(250) NULL,
    FOREIGN KEY (SupplierId) REFERENCES Suppliers(SupplierId),
    FOREIGN KEY (ImportId) REFERENCES ImportReceipts(ImportId)
);

CREATE TABLE PurchaseReturnDetails (
    PurchaseReturnDetailId INT IDENTITY PRIMARY KEY,
    PurchaseReturnId INT NOT NULL,
    ProductId INT NOT NULL,
    WarehouseId INT NOT NULL,
    LocationId INT NOT NULL,
    ImportId INT NOT NULL,
    ImportDetailId INT NOT NULL,
    Quantity DECIMAL(18,2) NOT NULL CHECK (Quantity > 0),
    FOREIGN KEY (PurchaseReturnId) REFERENCES PurchaseReturns(PurchaseReturnId),
    FOREIGN KEY (ProductId) REFERENCES Products(ProductId)
);

CREATE TABLE Notifications (
    NotificationId BIGINT IDENTITY PRIMARY KEY,
    UserId INT NOT NULL,
    Title NVARCHAR(150) NOT NULL,
    Message NVARCHAR(500) NOT NULL,
    IsRead BIT NOT NULL DEFAULT 0,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    FOREIGN KEY (UserId) REFERENCES Users(UserId)
);

CREATE TABLE ActivityLogs (
    ActivityLogId BIGINT IDENTITY PRIMARY KEY,
    UserId INT NULL,
    ActionName VARCHAR(50) NOT NULL,
    TableName VARCHAR(80) NOT NULL,
    RecordId VARCHAR(50) NULL,
    Details NVARCHAR(500) NULL,
    CreatedAt DATETIME2 NOT NULL DEFAULT SYSUTCDATETIME(),
    FOREIGN KEY (UserId) REFERENCES Users(UserId)
);

CREATE TABLE SystemSettings (
    SettingId INT IDENTITY PRIMARY KEY,
    SettingKey VARCHAR(80) NOT NULL UNIQUE,
    SettingValue NVARCHAR(300) NULL,
    Description NVARCHAR(250) NULL
);
/* Helpful indexes */
CREATE INDEX IX_Products_Category ON Products(CategoryId);
CREATE INDEX IX_ImportReceipts_Date ON ImportReceipts(ImportDate);
CREATE INDEX IX_ExportReceipts_Date ON ExportReceipts(ExportDate);
CREATE INDEX IX_Stock_ProductWarehouse ON Stock(ProductId, WarehouseId);
CREATE INDEX IX_PurchaseOrders_SupplierDate ON PurchaseOrders(SupplierId, OrderDate);
CREATE INDEX IX_SalesOrders_CustomerDate ON SalesOrders(CustomerId, OrderDate);
/* Basic lookup data */
INSERT INTO Departments(DepartmentName)
VALUES (N''''Warehouse''''), (N''''Accounting''''), (N''''Sales'''');

INSERT INTO Roles(RoleName)
VALUES (N''''Admin''''), (N''''Warehouse Staff''''), (N''''Manager'''');

INSERT INTO Units(UnitName)
VALUES (N''''Piece''''), (N''''Box''''), (N''''Carton''''), (N''''Kilogram'''');

INSERT INTO SystemSettings(SettingKey, SettingValue, Description)
VALUES
(''''APP_NAME'''', N''''Warehouse Management'''', N''''Application name''''),
(''''LOW_STOCK_ALERT'''', N''''1'''', N''''Enable low stock warning'''');'';

EXEC sys.sp_executesql N''ALTER TABLE dbo.WarehouseAreas ADD CONSTRAINT UQ_WarehouseAreas_Context1 UNIQUE (AreaId, WarehouseId);
ALTER TABLE dbo.WarehouseShelves ADD CONSTRAINT UQ_WarehouseShelves_Context1 UNIQUE (ShelfId, WarehouseId);
ALTER TABLE dbo.WarehouseLocations ADD CONSTRAINT UQ_WarehouseLocations_Context1 UNIQUE (LocationId, WarehouseId);
ALTER TABLE dbo.PurchaseOrders ADD CONSTRAINT UQ_PurchaseOrders_Context1 UNIQUE (PurchaseOrderId, WarehouseId);
ALTER TABLE dbo.PurchaseOrders ADD CONSTRAINT UQ_PurchaseOrders_Context2 UNIQUE (PurchaseOrderId, SupplierId);
ALTER TABLE dbo.SalesOrders ADD CONSTRAINT UQ_SalesOrders_Context1 UNIQUE (SalesOrderId, WarehouseId);
ALTER TABLE dbo.SalesOrders ADD CONSTRAINT UQ_SalesOrders_Context2 UNIQUE (SalesOrderId, CustomerId);
ALTER TABLE dbo.PurchaseRequestDetails ADD CONSTRAINT UQ_PurchaseRequestDetails_Context1 UNIQUE (RequestDetailId, ProductId);
ALTER TABLE dbo.PurchaseOrderDetails ADD CONSTRAINT UQ_PurchaseOrderDetails_Context1 UNIQUE (OrderDetailId, PurchaseOrderId, ProductId);
ALTER TABLE dbo.SalesOrderDetails ADD CONSTRAINT UQ_SalesOrderDetails_Context1 UNIQUE (SalesOrderDetailId, SalesOrderId, ProductId);
ALTER TABLE dbo.ImportReceipts ADD CONSTRAINT UQ_ImportReceipts_Context1 UNIQUE (ImportId, WarehouseId);
ALTER TABLE dbo.ImportReceipts ADD CONSTRAINT UQ_ImportReceipts_Context2 UNIQUE (ImportId, PurchaseOrderId);
ALTER TABLE dbo.ExportReceipts ADD CONSTRAINT UQ_ExportReceipts_Context1 UNIQUE (ExportId, WarehouseId);
ALTER TABLE dbo.ExportReceipts ADD CONSTRAINT UQ_ExportReceipts_Context2 UNIQUE (ExportId, SalesOrderId);
ALTER TABLE dbo.ImportDetails ADD CONSTRAINT UQ_ImportDetails_Context1 UNIQUE (ImportId, ImportDetailId);
ALTER TABLE dbo.ImportDetails ADD CONSTRAINT UQ_ImportDetails_Context2 UNIQUE (ImportId, ImportDetailId, ProductId);
ALTER TABLE dbo.ExportDetails ADD CONSTRAINT UQ_ExportDetails_Context1 UNIQUE (ExportId, ExportDetailId);
ALTER TABLE dbo.ExportDetails ADD CONSTRAINT UQ_ExportDetails_Context2 UNIQUE (ExportId, ExportDetailId, ProductId);
ALTER TABLE dbo.ImportChecks ADD CONSTRAINT UQ_ImportChecks_Context1 UNIQUE (ImportCheckId, ImportId);
ALTER TABLE dbo.Deliveries ADD CONSTRAINT UQ_Deliveries_Context1 UNIQUE (DeliveryId, ExportId);
ALTER TABLE dbo.StockTransfers ADD CONSTRAINT UQ_StockTransfers_Context1 UNIQUE (TransferId, FromWarehouseId, ToWarehouseId);
ALTER TABLE dbo.StockChecks ADD CONSTRAINT UQ_StockChecks_Context1 UNIQUE (StockCheckId, WarehouseId);
ALTER TABLE dbo.StockCheckDetails ADD CONSTRAINT UQ_StockCheckDetails_Context1 UNIQUE (StockCheckId, LocationId, ProductId);
ALTER TABLE dbo.StockCheckDetails ADD CONSTRAINT UQ_StockCheckDetails_Context2 UNIQUE (StockCheckDetailId, StockCheckId, LocationId, ProductId);
ALTER TABLE dbo.StockAdjustments ADD CONSTRAINT UQ_StockAdjustments_Context1 UNIQUE (AdjustmentId, WarehouseId);
ALTER TABLE dbo.StockAdjustments ADD CONSTRAINT UQ_StockAdjustments_Context2 UNIQUE (AdjustmentId, StockCheckId);
ALTER TABLE dbo.SalesReturns ADD CONSTRAINT UQ_SalesReturns_Context1 UNIQUE (SalesReturnId, WarehouseId, ExportId);
ALTER TABLE dbo.PurchaseReturns ADD CONSTRAINT UQ_PurchaseReturns_Context1 UNIQUE (PurchaseReturnId, WarehouseId, ImportId);
ALTER TABLE dbo.WarehouseShelves ADD CONSTRAINT FK_WarehouseShelves_WarehouseAreas_1
    FOREIGN KEY (AreaId, WarehouseId) REFERENCES dbo.WarehouseAreas (AreaId, WarehouseId);
ALTER TABLE dbo.WarehouseLocations ADD CONSTRAINT FK_WarehouseLocations_WarehouseShelves_2
    FOREIGN KEY (ShelfId, WarehouseId) REFERENCES dbo.WarehouseShelves (ShelfId, WarehouseId);
ALTER TABLE dbo.Stock ADD CONSTRAINT FK_Stock_WarehouseLocations_3
    FOREIGN KEY (LocationId, WarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.PurchaseOrderDetails ADD CONSTRAINT FK_PurchaseOrderDetails_PurchaseRequestDetails_4
    FOREIGN KEY (RequestDetailId, ProductId) REFERENCES dbo.PurchaseRequestDetails (RequestDetailId, ProductId);
ALTER TABLE dbo.ImportReceipts ADD CONSTRAINT FK_ImportReceipts_PurchaseOrders_5
    FOREIGN KEY (PurchaseOrderId, WarehouseId) REFERENCES dbo.PurchaseOrders (PurchaseOrderId, WarehouseId);
ALTER TABLE dbo.ExportReceipts ADD CONSTRAINT FK_ExportReceipts_SalesOrders_6
    FOREIGN KEY (SalesOrderId, WarehouseId) REFERENCES dbo.SalesOrders (SalesOrderId, WarehouseId);
ALTER TABLE dbo.ImportDetails ADD CONSTRAINT FK_ImportDetails_ImportReceipts_7
    FOREIGN KEY (ImportId, WarehouseId) REFERENCES dbo.ImportReceipts (ImportId, WarehouseId);
ALTER TABLE dbo.ExportDetails ADD CONSTRAINT FK_ExportDetails_ExportReceipts_8
    FOREIGN KEY (ExportId, WarehouseId) REFERENCES dbo.ExportReceipts (ExportId, WarehouseId);
ALTER TABLE dbo.ImportDetails ADD CONSTRAINT FK_ImportDetails_ImportReceipts_9
    FOREIGN KEY (ImportId, PurchaseOrderId) REFERENCES dbo.ImportReceipts (ImportId, PurchaseOrderId);
ALTER TABLE dbo.ExportDetails ADD CONSTRAINT FK_ExportDetails_ExportReceipts_10
    FOREIGN KEY (ExportId, SalesOrderId) REFERENCES dbo.ExportReceipts (ExportId, SalesOrderId);
ALTER TABLE dbo.ImportDetails ADD CONSTRAINT FK_ImportDetails_PurchaseOrderDetails_11
    FOREIGN KEY (OrderDetailId, PurchaseOrderId, ProductId) REFERENCES dbo.PurchaseOrderDetails (OrderDetailId, PurchaseOrderId, ProductId);
ALTER TABLE dbo.ExportDetails ADD CONSTRAINT FK_ExportDetails_SalesOrderDetails_12
    FOREIGN KEY (SalesOrderDetailId, SalesOrderId, ProductId) REFERENCES dbo.SalesOrderDetails (SalesOrderDetailId, SalesOrderId, ProductId);
ALTER TABLE dbo.ImportCheckDetails ADD CONSTRAINT FK_ImportCheckDetails_ImportChecks_13
    FOREIGN KEY (ImportCheckId, ImportId) REFERENCES dbo.ImportChecks (ImportCheckId, ImportId);
ALTER TABLE dbo.ImportCheckDetails ADD CONSTRAINT FK_ImportCheckDetails_ImportDetails_14
    FOREIGN KEY (ImportId, ImportDetailId) REFERENCES dbo.ImportDetails (ImportId, ImportDetailId);
ALTER TABLE dbo.DeliveryDetails ADD CONSTRAINT FK_DeliveryDetails_Deliveries_15
    FOREIGN KEY (DeliveryId, ExportId) REFERENCES dbo.Deliveries (DeliveryId, ExportId);
ALTER TABLE dbo.DeliveryDetails ADD CONSTRAINT FK_DeliveryDetails_ExportDetails_16
    FOREIGN KEY (ExportId, ExportDetailId) REFERENCES dbo.ExportDetails (ExportId, ExportDetailId);
ALTER TABLE dbo.StockTransferDetails ADD CONSTRAINT FK_StockTransferDetails_StockTransfers_17
    FOREIGN KEY (TransferId, FromWarehouseId, ToWarehouseId) REFERENCES dbo.StockTransfers (TransferId, FromWarehouseId, ToWarehouseId);
ALTER TABLE dbo.StockTransferDetails ADD CONSTRAINT FK_StockTransferDetails_WarehouseLocations_18
    FOREIGN KEY (FromLocationId, FromWarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.StockTransferDetails ADD CONSTRAINT FK_StockTransferDetails_WarehouseLocations_19
    FOREIGN KEY (ToLocationId, ToWarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.StockCheckDetails ADD CONSTRAINT FK_StockCheckDetails_StockChecks_20
    FOREIGN KEY (StockCheckId, WarehouseId) REFERENCES dbo.StockChecks (StockCheckId, WarehouseId);
ALTER TABLE dbo.StockAdjustments ADD CONSTRAINT FK_StockAdjustments_StockChecks_21
    FOREIGN KEY (StockCheckId, WarehouseId) REFERENCES dbo.StockChecks (StockCheckId, WarehouseId);
ALTER TABLE dbo.StockAdjustmentDetails ADD CONSTRAINT FK_StockAdjustmentDetails_StockAdjustments_22
    FOREIGN KEY (AdjustmentId, WarehouseId) REFERENCES dbo.StockAdjustments (AdjustmentId, WarehouseId);
ALTER TABLE dbo.StockAdjustmentDetails ADD CONSTRAINT FK_StockAdjustmentDetails_StockAdjustments_23
    FOREIGN KEY (AdjustmentId, StockCheckId) REFERENCES dbo.StockAdjustments (AdjustmentId, StockCheckId);
ALTER TABLE dbo.StockAdjustmentDetails ADD CONSTRAINT FK_StockAdjustmentDetails_StockCheckDetails_24
    FOREIGN KEY (StockCheckDetailId, StockCheckId, LocationId, ProductId) REFERENCES dbo.StockCheckDetails (StockCheckDetailId, StockCheckId, LocationId, ProductId);
ALTER TABLE dbo.SalesReturns ADD CONSTRAINT FK_SalesReturns_ExportReceipts_25
    FOREIGN KEY (ExportId, WarehouseId) REFERENCES dbo.ExportReceipts (ExportId, WarehouseId);
ALTER TABLE dbo.PurchaseReturns ADD CONSTRAINT FK_PurchaseReturns_ImportReceipts_26
    FOREIGN KEY (ImportId, WarehouseId) REFERENCES dbo.ImportReceipts (ImportId, WarehouseId);
ALTER TABLE dbo.ReturnDetails ADD CONSTRAINT FK_ReturnDetails_SalesReturns_27
    FOREIGN KEY (SalesReturnId, WarehouseId, ExportId) REFERENCES dbo.SalesReturns (SalesReturnId, WarehouseId, ExportId);
ALTER TABLE dbo.PurchaseReturnDetails ADD CONSTRAINT FK_PurchaseReturnDetails_PurchaseReturns_28
    FOREIGN KEY (PurchaseReturnId, WarehouseId, ImportId) REFERENCES dbo.PurchaseReturns (PurchaseReturnId, WarehouseId, ImportId);
ALTER TABLE dbo.ReturnDetails ADD CONSTRAINT FK_ReturnDetails_ExportDetails_29
    FOREIGN KEY (ExportId, ExportDetailId, ProductId) REFERENCES dbo.ExportDetails (ExportId, ExportDetailId, ProductId);
ALTER TABLE dbo.PurchaseReturnDetails ADD CONSTRAINT FK_PurchaseReturnDetails_ImportDetails_30
    FOREIGN KEY (ImportId, ImportDetailId, ProductId) REFERENCES dbo.ImportDetails (ImportId, ImportDetailId, ProductId);
ALTER TABLE dbo.ImportDetails ADD CONSTRAINT FK_ImportDetails_WarehouseLocations_31
    FOREIGN KEY (LocationId, WarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.ExportDetails ADD CONSTRAINT FK_ExportDetails_WarehouseLocations_32
    FOREIGN KEY (LocationId, WarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.StockCheckDetails ADD CONSTRAINT FK_StockCheckDetails_WarehouseLocations_33
    FOREIGN KEY (LocationId, WarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.StockAdjustmentDetails ADD CONSTRAINT FK_StockAdjustmentDetails_WarehouseLocations_34
    FOREIGN KEY (LocationId, WarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.ReturnDetails ADD CONSTRAINT FK_ReturnDetails_WarehouseLocations_35
    FOREIGN KEY (LocationId, WarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.PurchaseReturnDetails ADD CONSTRAINT FK_PurchaseReturnDetails_WarehouseLocations_36
    FOREIGN KEY (LocationId, WarehouseId) REFERENCES dbo.WarehouseLocations (LocationId, WarehouseId);
ALTER TABLE dbo.ImportDetails ADD CONSTRAINT CK_ImportDetails_OrderPair CHECK ((PurchaseOrderId IS NULL AND OrderDetailId IS NULL) OR (PurchaseOrderId IS NOT NULL AND OrderDetailId IS NOT NULL));
ALTER TABLE dbo.ExportDetails ADD CONSTRAINT CK_ExportDetails_OrderPair CHECK ((SalesOrderId IS NULL AND SalesOrderDetailId IS NULL) OR (SalesOrderId IS NOT NULL AND SalesOrderDetailId IS NOT NULL));
ALTER TABLE dbo.StockAdjustmentDetails ADD CONSTRAINT CK_StockAdjustmentDetails_CheckPair CHECK ((StockCheckId IS NULL AND StockCheckDetailId IS NULL) OR (StockCheckId IS NOT NULL AND StockCheckDetailId IS NOT NULL));
ALTER TABLE dbo.StockTransferDetails ADD CONSTRAINT CK_StockTransferDetails_DifferentLocations CHECK (FromLocationId <> ToLocationId);
CREATE UNIQUE INDEX UX_Users_Employee ON dbo.Users(EmployeeId) WHERE EmployeeId IS NOT NULL;
CREATE UNIQUE INDEX UX_ProductImages_Main ON dbo.ProductImages(ProductId) WHERE IsMain = 1;
CREATE UNIQUE INDEX UX_CustomerAddresses_Default ON dbo.CustomerAddresses(CustomerId) WHERE IsDefault = 1;
CREATE UNIQUE INDEX UX_StockAdjustments_Check ON dbo.StockAdjustments(StockCheckId)
    WHERE StockCheckId IS NOT NULL AND Status = ''''COMPLETED'''';
CREATE UNIQUE INDEX UX_StockAdjustmentDetails_CountLine ON dbo.StockAdjustmentDetails(AdjustmentId, StockCheckDetailId)
    WHERE StockCheckDetailId IS NOT NULL;
CREATE INDEX IX_ImportDetails_OrderLine ON dbo.ImportDetails(OrderDetailId) INCLUDE (Quantity);
CREATE INDEX IX_ExportDetails_OrderLine ON dbo.ExportDetails(SalesOrderDetailId) INCLUDE (Quantity);
CREATE INDEX IX_ReturnDetails_ExportLine ON dbo.ReturnDetails(ExportDetailId) INCLUDE (Quantity);
CREATE INDEX IX_PurchaseReturnDetails_ImportLine ON dbo.PurchaseReturnDetails(ImportDetailId) INCLUDE (Quantity);

-- A posted document has exactly one typed, relationally linked posting row.
CREATE TABLE dbo.StockPostings (
    PostingId BIGINT IDENTITY CONSTRAINT PK_StockPostings PRIMARY KEY,
    RequestId UNIQUEIDENTIFIER NOT NULL CONSTRAINT UQ_StockPostings_Request UNIQUE,
    ImportId INT NULL REFERENCES dbo.ImportReceipts(ImportId),
    ExportId INT NULL REFERENCES dbo.ExportReceipts(ExportId),
    TransferId INT NULL REFERENCES dbo.StockTransfers(TransferId),
    AdjustmentId INT NULL REFERENCES dbo.StockAdjustments(AdjustmentId),
    SalesReturnId INT NULL REFERENCES dbo.SalesReturns(SalesReturnId),
    PurchaseReturnId INT NULL REFERENCES dbo.PurchaseReturns(PurchaseReturnId),
    PostedBy INT NOT NULL REFERENCES dbo.Employees(EmployeeId),
    PostedAt DATETIME2(3) NOT NULL CONSTRAINT DF_StockPostings_PostedAt DEFAULT SYSUTCDATETIME(),
    CONSTRAINT CK_StockPostings_OneDocument CHECK (
        (CASE WHEN ImportId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN ExportId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN TransferId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN AdjustmentId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN SalesReturnId IS NULL THEN 0 ELSE 1 END) +
        (CASE WHEN PurchaseReturnId IS NULL THEN 0 ELSE 1 END) = 1
    )
);
CREATE UNIQUE INDEX UX_StockPostings_ImportId ON dbo.StockPostings(ImportId) WHERE ImportId IS NOT NULL;
CREATE UNIQUE INDEX UX_StockPostings_ExportId ON dbo.StockPostings(ExportId) WHERE ExportId IS NOT NULL;
CREATE UNIQUE INDEX UX_StockPostings_TransferId ON dbo.StockPostings(TransferId) WHERE TransferId IS NOT NULL;
CREATE UNIQUE INDEX UX_StockPostings_AdjustmentId ON dbo.StockPostings(AdjustmentId) WHERE AdjustmentId IS NOT NULL;
CREATE UNIQUE INDEX UX_StockPostings_SalesReturnId ON dbo.StockPostings(SalesReturnId) WHERE SalesReturnId IS NOT NULL;
CREATE UNIQUE INDEX UX_StockPostings_PurchaseReturnId ON dbo.StockPostings(PurchaseReturnId) WHERE PurchaseReturnId IS NOT NULL;

ALTER TABLE dbo.PurchaseOrders ADD CONSTRAINT UQ_PurchaseOrders_SupplierWarehouse UNIQUE (PurchaseOrderId, SupplierId, WarehouseId);
ALTER TABLE dbo.SalesOrders ADD CONSTRAINT UQ_SalesOrders_CustomerWarehouse UNIQUE (SalesOrderId, CustomerId, WarehouseId);
ALTER TABLE dbo.ImportReceipts ADD CONSTRAINT FK_ImportReceipts_OrderContext
    FOREIGN KEY (PurchaseOrderId, SupplierId, WarehouseId) REFERENCES dbo.PurchaseOrders (PurchaseOrderId, SupplierId, WarehouseId);
ALTER TABLE dbo.ExportReceipts ADD CONSTRAINT FK_ExportReceipts_OrderContext
    FOREIGN KEY (SalesOrderId, CustomerId, WarehouseId) REFERENCES dbo.SalesOrders (SalesOrderId, CustomerId, WarehouseId);
ALTER TABLE dbo.ImportReceipts ADD CONSTRAINT UQ_ImportReceipts_Supplier UNIQUE (ImportId, SupplierId);
ALTER TABLE dbo.ExportReceipts ADD CONSTRAINT UQ_ExportReceipts_Customer UNIQUE (ExportId, CustomerId);
ALTER TABLE dbo.PurchaseReturns ADD CONSTRAINT FK_PurchaseReturns_Supplier
    FOREIGN KEY (ImportId, SupplierId) REFERENCES dbo.ImportReceipts (ImportId, SupplierId);
ALTER TABLE dbo.SalesReturns ADD CONSTRAINT FK_SalesReturns_Customer
    FOREIGN KEY (ExportId, CustomerId) REFERENCES dbo.ExportReceipts (ExportId, CustomerId);
CREATE UNIQUE INDEX UX_ImportCheckDetails_Line ON dbo.ImportCheckDetails(ImportCheckId, ImportDetailId);'';

EXEC sys.sp_executesql N''CREATE VIEW dbo.StockHistory
AS
    SELECT p.PostingId, ''''IMPORT'''' AS ChangeType, l.ImportDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.ImportDetails AS l ON l.ImportId = p.ImportId
    UNION ALL
    SELECT p.PostingId, ''''EXPORT'''' AS ChangeType, l.ExportDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           -l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.ExportDetails AS l ON l.ExportId = p.ExportId
    UNION ALL
    SELECT p.PostingId, ''''TRANSFER_OUT'''' AS ChangeType, l.TransferDetailId AS DetailId,
           l.FromWarehouseId AS WarehouseId, l.FromLocationId AS LocationId, l.ProductId,
           -l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.StockTransferDetails AS l ON l.TransferId = p.TransferId
    UNION ALL
    SELECT p.PostingId, ''''TRANSFER_IN'''' AS ChangeType, l.TransferDetailId AS DetailId,
           l.ToWarehouseId AS WarehouseId, l.ToLocationId AS LocationId, l.ProductId,
           l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.StockTransferDetails AS l ON l.TransferId = p.TransferId
    UNION ALL
    SELECT p.PostingId, ''''ADJUST'''' AS ChangeType, l.AdjustmentDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           l.QuantityChange AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.StockAdjustmentDetails AS l ON l.AdjustmentId = p.AdjustmentId
    UNION ALL
    SELECT p.PostingId, ''''SALES_RETURN'''' AS ChangeType, l.ReturnDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.ReturnDetails AS l ON l.SalesReturnId = p.SalesReturnId
    UNION ALL
    SELECT p.PostingId, ''''PURCHASE_RETURN'''' AS ChangeType, l.PurchaseReturnDetailId AS DetailId,
           l.WarehouseId AS WarehouseId, l.LocationId AS LocationId, l.ProductId,
           -l.Quantity AS QuantityChange, p.PostedBy AS ChangedBy, p.PostedAt AS ChangedAt
    FROM dbo.StockPostings AS p
    JOIN dbo.PurchaseReturnDetails AS l ON l.PurchaseReturnId = p.PurchaseReturnId;'';

EXEC sys.sp_executesql N''CREATE PROCEDURE dbo.PostStockDocument
    @RequestId UNIQUEIDENTIFIER,
    @DocumentType VARCHAR(20),
    @DocumentId INT,
    @EmployeeId INT
AS
BEGIN
    SET NOCOUNT ON;
    IF @@TRANCOUNT <> 0
        THROW 51100, ''''Call PostStockDocument outside an existing transaction.'''', 1;
    SET IMPLICIT_TRANSACTIONS OFF;
    SET XACT_ABORT ON;
    SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;

    IF @RequestId IS NULL OR @DocumentId IS NULL OR @EmployeeId IS NULL OR @DocumentType IS NULL
        OR @DocumentType NOT IN (''''IMPORT'''',''''EXPORT'''',''''TRANSFER'''',''''ADJUST'''',''''SALES_RETURN'''',''''PURCHASE_RETURN'''')
        THROW 51101, ''''A request ID, valid document type, document ID and employee are required.'''', 1;

    DECLARE @PostingId BIGINT, @Status VARCHAR(20), @LockResult INT;
    DECLARE @ExistingType VARCHAR(20), @ExistingId INT, @ExistingEmployee INT;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC @LockResult = sys.sp_getapplock
            @Resource = N''''dbo.PostStockDocument'''', @LockMode = ''''Exclusive'''',
            @LockOwner = ''''Transaction'''', @LockTimeout = 15000;
        IF @LockResult < 0 THROW 51102, ''''Posting lock unavailable. Retry with the same request ID.'''', 1;

        SELECT @PostingId = PostingId, @ExistingEmployee = PostedBy,
               @ExistingType = CASE
                   WHEN ImportId IS NOT NULL THEN ''''IMPORT''''
                   WHEN ExportId IS NOT NULL THEN ''''EXPORT''''
                   WHEN TransferId IS NOT NULL THEN ''''TRANSFER''''
                   WHEN AdjustmentId IS NOT NULL THEN ''''ADJUST''''
                   WHEN SalesReturnId IS NOT NULL THEN ''''SALES_RETURN''''
                   WHEN PurchaseReturnId IS NOT NULL THEN ''''PURCHASE_RETURN''''
               END,
               @ExistingId = COALESCE(ImportId, ExportId, TransferId, AdjustmentId, SalesReturnId, PurchaseReturnId)
        FROM dbo.StockPostings WHERE RequestId = @RequestId;

        IF @PostingId IS NOT NULL
        BEGIN
            IF @ExistingType <> @DocumentType OR @ExistingId <> @DocumentId OR @ExistingEmployee <> @EmployeeId
                THROW 51103, ''''Request ID is already assigned to another posting.'''', 1;
            COMMIT;
            SELECT @PostingId AS PostingId, CAST(1 AS BIT) AS AlreadyPosted;
            RETURN;
        END;

        IF NOT EXISTS (SELECT 1 FROM dbo.Employees WHERE EmployeeId = @EmployeeId AND IsActive = 1)
            THROW 51104, ''''Posting employee must be active.'''', 1;

        IF @DocumentType = ''''IMPORT''''
            SELECT @Status = Status FROM dbo.ImportReceipts WITH (UPDLOCK, HOLDLOCK) WHERE ImportId = @DocumentId;
        ELSE IF @DocumentType = ''''EXPORT''''
            SELECT @Status = Status FROM dbo.ExportReceipts WITH (UPDLOCK, HOLDLOCK) WHERE ExportId = @DocumentId;
        ELSE IF @DocumentType = ''''TRANSFER''''
            SELECT @Status = Status FROM dbo.StockTransfers WITH (UPDLOCK, HOLDLOCK) WHERE TransferId = @DocumentId;
        ELSE IF @DocumentType = ''''ADJUST''''
            SELECT @Status = Status FROM dbo.StockAdjustments WITH (UPDLOCK, HOLDLOCK) WHERE AdjustmentId = @DocumentId;
        ELSE IF @DocumentType = ''''SALES_RETURN''''
            SELECT @Status = Status FROM dbo.SalesReturns WITH (UPDLOCK, HOLDLOCK) WHERE SalesReturnId = @DocumentId;
        ELSE IF @DocumentType = ''''PURCHASE_RETURN''''
            SELECT @Status = Status FROM dbo.PurchaseReturns WITH (UPDLOCK, HOLDLOCK) WHERE PurchaseReturnId = @DocumentId;
        IF @Status IS NULL OR (@DocumentType = ''''IMPORT'''' AND @Status <> ''''CHECKING'''')
            OR (@DocumentType <> ''''IMPORT'''' AND @Status <> ''''APPROVED'''')
            THROW 51105, ''''Document does not exist or is not ready to post.'''', 1;

        INSERT dbo.StockPostings
            (RequestId, PostedBy, ImportId, ExportId, TransferId, AdjustmentId, SalesReturnId, PurchaseReturnId)
        VALUES
            (@RequestId, @EmployeeId,
             CASE WHEN @DocumentType = ''''IMPORT'''' THEN @DocumentId END,
             CASE WHEN @DocumentType = ''''EXPORT'''' THEN @DocumentId END,
             CASE WHEN @DocumentType = ''''TRANSFER'''' THEN @DocumentId END,
             CASE WHEN @DocumentType = ''''ADJUST'''' THEN @DocumentId END,
             CASE WHEN @DocumentType = ''''SALES_RETURN'''' THEN @DocumentId END,
             CASE WHEN @DocumentType = ''''PURCHASE_RETURN'''' THEN @DocumentId END);
        SET @PostingId = CONVERT(BIGINT, SCOPE_IDENTITY());

        SELECT h.WarehouseId, h.LocationId, h.ProductId,
               CONVERT(DECIMAL(28,2), SUM(CASE WHEN h.QuantityChange < 0 THEN -h.QuantityChange ELSE 0 END)) AS OutQty,
               CONVERT(DECIMAL(28,2), SUM(CASE WHEN h.QuantityChange > 0 THEN h.QuantityChange ELSE 0 END)) AS InQty
        INTO #StockDelta
        FROM dbo.StockHistory AS h
        WHERE h.PostingId = @PostingId
        GROUP BY h.WarehouseId, h.LocationId, h.ProductId;

        IF NOT EXISTS (SELECT 1 FROM #StockDelta)
            THROW 51106, ''''At least one document line is required.'''', 1;
        IF EXISTS (
            SELECT 1 FROM #StockDelta AS d
            JOIN dbo.WarehouseLocations AS l ON l.LocationId = d.LocationId
            JOIN dbo.Warehouses AS w ON w.WarehouseId = d.WarehouseId
            JOIN dbo.Products AS p ON p.ProductId = d.ProductId
            WHERE l.IsActive = 0 OR w.IsActive = 0 OR p.IsActive = 0
               OR (@DocumentType = ''''EXPORT'''' AND l.IsQuarantine = 1)
        )
            THROW 51107, ''''Inactive product, warehouse or location, or export from quarantine.'''', 1;

        IF @DocumentType = ''''IMPORT''''
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.ImportDetails AS l
                JOIN dbo.ImportReceipts AS r ON r.ImportId = l.ImportId
                LEFT JOIN dbo.PurchaseOrders AS o ON o.PurchaseOrderId = r.PurchaseOrderId
                WHERE l.ImportId = @DocumentId AND r.PurchaseOrderId IS NOT NULL
                  AND (l.PurchaseOrderId IS NULL OR o.Status NOT IN (''''APPROVED'''',''''PARTIAL''''))
            )
                THROW 51108, ''''Import lines must match an approved or partially received purchase order.'''', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.PurchaseOrderDetails AS o
                JOIN dbo.ImportDetails AS l ON l.OrderDetailId = o.OrderDetailId
                JOIN dbo.StockPostings AS p ON p.ImportId = l.ImportId
                WHERE o.OrderDetailId IN (SELECT OrderDetailId FROM dbo.ImportDetails WHERE ImportId = @DocumentId)
                GROUP BY o.OrderDetailId, o.Quantity
                HAVING SUM(l.Quantity) > o.Quantity
            )
                THROW 51109, ''''Cumulative receipts exceed the purchase order line.'''', 1;
            -- A passing check must cover the entire receipt with no rejected units.
            IF NOT EXISTS (
                SELECT 1 FROM dbo.ImportChecks AS c
                WHERE c.ImportId = @DocumentId AND c.Result = ''''PASS''''
                  AND NOT EXISTS (
                    SELECT 1 FROM dbo.ImportDetails AS l
                    LEFT JOIN dbo.ImportCheckDetails AS cd
                        ON cd.ImportDetailId = l.ImportDetailId AND cd.ImportCheckId = c.ImportCheckId
                    WHERE l.ImportId = @DocumentId
                      AND (cd.ImportCheckDetailId IS NULL OR cd.GoodQuantity <> l.Quantity OR cd.BadQuantity <> 0)
                  )
            )
                THROW 51110, ''''Import requires a passing inspection covering every line and unit.'''', 1;
        END;

        IF @DocumentType = ''''EXPORT''''
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.ExportDetails AS l
                JOIN dbo.ExportReceipts AS r ON r.ExportId = l.ExportId
                LEFT JOIN dbo.SalesOrders AS o ON o.SalesOrderId = r.SalesOrderId
                WHERE l.ExportId = @DocumentId AND r.SalesOrderId IS NOT NULL
                  AND (l.SalesOrderId IS NULL OR o.Status NOT IN (''''APPROVED'''',''''PREPARING''''))
            )
                THROW 51111, ''''Export lines must match an approved or preparing sales order.'''', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.SalesOrderDetails AS o
                JOIN dbo.ExportDetails AS l ON l.SalesOrderDetailId = o.SalesOrderDetailId
                JOIN dbo.StockPostings AS p ON p.ExportId = l.ExportId
                WHERE o.SalesOrderDetailId IN (SELECT SalesOrderDetailId FROM dbo.ExportDetails WHERE ExportId = @DocumentId)
                GROUP BY o.SalesOrderDetailId, o.Quantity
                HAVING SUM(l.Quantity) > o.Quantity
            )
                THROW 51112, ''''Cumulative exports exceed the sales order line.'''', 1;
        END;

        IF @DocumentType = ''''SALES_RETURN''''
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.ReturnDetails AS l
                JOIN dbo.WarehouseLocations AS loc ON loc.LocationId = l.LocationId
                WHERE l.SalesReturnId = @DocumentId AND
                    (NOT EXISTS (SELECT 1 FROM dbo.StockPostings WHERE ExportId = l.ExportId)
                     OR (l.Condition = ''''DAMAGED'''' AND loc.IsQuarantine = 0))
            )
                THROW 51113, ''''Return needs a posted shipment and damaged units require quarantine.'''', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.ExportDetails AS o
                JOIN dbo.ReturnDetails AS l ON l.ExportDetailId = o.ExportDetailId
                JOIN dbo.StockPostings AS p ON p.SalesReturnId = l.SalesReturnId
                WHERE o.ExportDetailId IN (SELECT ExportDetailId FROM dbo.ReturnDetails WHERE SalesReturnId = @DocumentId)
                GROUP BY o.ExportDetailId, o.Quantity
                HAVING SUM(l.Quantity) > o.Quantity
            )
                THROW 51114, ''''Cumulative customer returns exceed the original export line.'''', 1;
        END;

        IF @DocumentType = ''''PURCHASE_RETURN''''
        BEGIN
            IF EXISTS (
                SELECT 1 FROM dbo.PurchaseReturns AS r WHERE r.PurchaseReturnId = @DocumentId
                  AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings WHERE ImportId = r.ImportId)
            )
                THROW 51115, ''''Supplier return requires a posted receipt.'''', 1;
            IF EXISTS (
                SELECT 1 FROM dbo.ImportDetails AS o
                JOIN dbo.PurchaseReturnDetails AS l ON l.ImportDetailId = o.ImportDetailId
                JOIN dbo.StockPostings AS p ON p.PurchaseReturnId = l.PurchaseReturnId
                WHERE o.ImportDetailId IN (SELECT ImportDetailId FROM dbo.PurchaseReturnDetails WHERE PurchaseReturnId = @DocumentId)
                GROUP BY o.ImportDetailId, o.Quantity
                HAVING SUM(l.Quantity) > o.Quantity
            )
                THROW 51116, ''''Cumulative supplier returns exceed the original import line.'''', 1;
        END;

        IF @DocumentType = ''''ADJUST'''' AND EXISTS (
            SELECT 1
            FROM dbo.StockAdjustments AS a
            JOIN dbo.StockAdjustmentDetails AS l ON l.AdjustmentId = a.AdjustmentId
            LEFT JOIN dbo.StockChecks AS c ON c.StockCheckId = a.StockCheckId
            LEFT JOIN dbo.StockCheckDetails AS cl ON cl.StockCheckDetailId = l.StockCheckDetailId
            LEFT JOIN dbo.Stock AS s ON s.WarehouseId = l.WarehouseId AND s.LocationId = l.LocationId AND s.ProductId = l.ProductId
            WHERE a.AdjustmentId = @DocumentId AND a.StockCheckId IS NOT NULL
              AND (c.Status <> ''''APPROVED'''' OR cl.ActualQuantity IS NULL
                   OR cl.ActualQuantity - cl.SystemQuantity <> l.QuantityChange
                   OR COALESCE(s.Quantity, 0) <> cl.SystemQuantity)
        )
            THROW 51117, ''''Count adjustment must match an approved count line and current balance.'''', 1;

        IF @DocumentType = ''''ADJUST'''' AND EXISTS (
            SELECT 1 FROM dbo.StockAdjustments AS a
            JOIN dbo.StockCheckDetails AS cl ON cl.StockCheckId = a.StockCheckId
            WHERE a.AdjustmentId = @DocumentId
              AND (cl.ActualQuantity IS NULL OR
                  (cl.ActualQuantity <> cl.SystemQuantity AND NOT EXISTS (
                      SELECT 1 FROM dbo.StockAdjustmentDetails AS l
                      WHERE l.AdjustmentId = a.AdjustmentId AND l.StockCheckDetailId = cl.StockCheckDetailId
                  )))
        )
            THROW 51119, ''''Every count line must be counted and each variance must be included.'''', 1;

        IF EXISTS (
            SELECT 1 FROM #StockDelta AS d
            LEFT JOIN dbo.Stock AS s ON s.WarehouseId = d.WarehouseId AND s.LocationId = d.LocationId AND s.ProductId = d.ProductId
            WHERE COALESCE(s.Quantity, 0) < d.OutQty
        )
            THROW 51118, ''''Insufficient stock at source location.'''', 1;

        UPDATE s
        SET Quantity = s.Quantity - d.OutQty + d.InQty, UpdatedAt = SYSUTCDATETIME()
        FROM dbo.Stock AS s
        JOIN #StockDelta AS d ON d.WarehouseId = s.WarehouseId AND d.LocationId = s.LocationId AND d.ProductId = s.ProductId;

        INSERT dbo.Stock (WarehouseId, LocationId, ProductId, Quantity)
        SELECT d.WarehouseId, d.LocationId, d.ProductId, d.InQty
        FROM #StockDelta AS d
        WHERE NOT EXISTS (
            SELECT 1 FROM dbo.Stock AS s
            WHERE s.WarehouseId = d.WarehouseId AND s.LocationId = d.LocationId AND s.ProductId = d.ProductId
        );

        IF @DocumentType = ''''IMPORT''''
            UPDATE dbo.ImportReceipts SET Status = ''''COMPLETED'''' WHERE ImportId = @DocumentId;
        ELSE IF @DocumentType = ''''EXPORT''''
            UPDATE dbo.ExportReceipts SET Status = ''''COMPLETED'''' WHERE ExportId = @DocumentId;
        ELSE IF @DocumentType = ''''TRANSFER''''
            UPDATE dbo.StockTransfers SET Status = ''''COMPLETED'''' WHERE TransferId = @DocumentId;
        ELSE IF @DocumentType = ''''ADJUST''''
            UPDATE dbo.StockAdjustments SET Status = ''''COMPLETED'''' WHERE AdjustmentId = @DocumentId;
        ELSE IF @DocumentType = ''''SALES_RETURN''''
            UPDATE dbo.SalesReturns SET Status = ''''COMPLETED'''' WHERE SalesReturnId = @DocumentId;
        ELSE IF @DocumentType = ''''PURCHASE_RETURN''''
            UPDATE dbo.PurchaseReturns SET Status = ''''COMPLETED'''' WHERE PurchaseReturnId = @DocumentId;
        COMMIT;
        SELECT @PostingId AS PostingId, CAST(0 AS BIT) AS AlreadyPosted;
    END TRY
    BEGIN CATCH
        IF XACT_STATE() <> 0 ROLLBACK;
        THROW;
    END CATCH;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_ImportReceipts_PostingGuard ON dbo.ImportReceipts
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM deleted AS d
        WHERE d.Status = ''''COMPLETED''''
    ) OR EXISTS (
        SELECT 1 FROM inserted AS i
        WHERE i.Status = ''''COMPLETED''''
          AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings AS p WHERE p.ImportId = i.ImportId)
    )
        THROW 51200, ''''Completed documents are immutable and require a stock posting.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_ImportDetails_PostingGuard ON dbo.ImportDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1
        FROM (SELECT ImportId FROM inserted UNION SELECT ImportId FROM deleted) AS affected
        JOIN dbo.ImportReceipts AS h WITH (UPDLOCK, HOLDLOCK) ON h.ImportId = affected.ImportId
        WHERE h.Status = ''''COMPLETED''''
    )
        THROW 51201, ''''Lines on a completed stock document cannot be changed.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_ExportReceipts_PostingGuard ON dbo.ExportReceipts
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM deleted AS d
        WHERE d.Status = ''''COMPLETED''''
    ) OR EXISTS (
        SELECT 1 FROM inserted AS i
        WHERE i.Status = ''''COMPLETED''''
          AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings AS p WHERE p.ExportId = i.ExportId)
    )
        THROW 51200, ''''Completed documents are immutable and require a stock posting.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_ExportDetails_PostingGuard ON dbo.ExportDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1
        FROM (SELECT ExportId FROM inserted UNION SELECT ExportId FROM deleted) AS affected
        JOIN dbo.ExportReceipts AS h WITH (UPDLOCK, HOLDLOCK) ON h.ExportId = affected.ExportId
        WHERE h.Status = ''''COMPLETED''''
    )
        THROW 51201, ''''Lines on a completed stock document cannot be changed.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_StockTransfers_PostingGuard ON dbo.StockTransfers
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM deleted AS d
        WHERE d.Status = ''''COMPLETED''''
    ) OR EXISTS (
        SELECT 1 FROM inserted AS i
        WHERE i.Status = ''''COMPLETED''''
          AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings AS p WHERE p.TransferId = i.TransferId)
    )
        THROW 51200, ''''Completed documents are immutable and require a stock posting.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_StockTransferDetails_PostingGuard ON dbo.StockTransferDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1
        FROM (SELECT TransferId FROM inserted UNION SELECT TransferId FROM deleted) AS affected
        JOIN dbo.StockTransfers AS h WITH (UPDLOCK, HOLDLOCK) ON h.TransferId = affected.TransferId
        WHERE h.Status = ''''COMPLETED''''
    )
        THROW 51201, ''''Lines on a completed stock document cannot be changed.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_StockAdjustments_PostingGuard ON dbo.StockAdjustments
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM deleted AS d
        WHERE d.Status = ''''COMPLETED''''
    ) OR EXISTS (
        SELECT 1 FROM inserted AS i
        WHERE i.Status = ''''COMPLETED''''
          AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings AS p WHERE p.AdjustmentId = i.AdjustmentId)
    )
        THROW 51200, ''''Completed documents are immutable and require a stock posting.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_StockAdjustmentDetails_PostingGuard ON dbo.StockAdjustmentDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1
        FROM (SELECT AdjustmentId FROM inserted UNION SELECT AdjustmentId FROM deleted) AS affected
        JOIN dbo.StockAdjustments AS h WITH (UPDLOCK, HOLDLOCK) ON h.AdjustmentId = affected.AdjustmentId
        WHERE h.Status = ''''COMPLETED''''
    )
        THROW 51201, ''''Lines on a completed stock document cannot be changed.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_SalesReturns_PostingGuard ON dbo.SalesReturns
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM deleted AS d
        WHERE d.Status = ''''COMPLETED''''
    ) OR EXISTS (
        SELECT 1 FROM inserted AS i
        WHERE i.Status = ''''COMPLETED''''
          AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings AS p WHERE p.SalesReturnId = i.SalesReturnId)
    )
        THROW 51200, ''''Completed documents are immutable and require a stock posting.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_ReturnDetails_PostingGuard ON dbo.ReturnDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1
        FROM (SELECT SalesReturnId FROM inserted UNION SELECT SalesReturnId FROM deleted) AS affected
        JOIN dbo.SalesReturns AS h WITH (UPDLOCK, HOLDLOCK) ON h.SalesReturnId = affected.SalesReturnId
        WHERE h.Status = ''''COMPLETED''''
    )
        THROW 51201, ''''Lines on a completed stock document cannot be changed.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_PurchaseReturns_PostingGuard ON dbo.PurchaseReturns
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM deleted AS d
        WHERE d.Status = ''''COMPLETED''''
    ) OR EXISTS (
        SELECT 1 FROM inserted AS i
        WHERE i.Status = ''''COMPLETED''''
          AND NOT EXISTS (SELECT 1 FROM dbo.StockPostings AS p WHERE p.PurchaseReturnId = i.PurchaseReturnId)
    )
        THROW 51200, ''''Completed documents are immutable and require a stock posting.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_PurchaseReturnDetails_PostingGuard ON dbo.PurchaseReturnDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1
        FROM (SELECT PurchaseReturnId FROM inserted UNION SELECT PurchaseReturnId FROM deleted) AS affected
        JOIN dbo.PurchaseReturns AS h WITH (UPDLOCK, HOLDLOCK) ON h.PurchaseReturnId = affected.PurchaseReturnId
        WHERE h.Status = ''''COMPLETED''''
    )
        THROW 51201, ''''Lines on a completed stock document cannot be changed.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_ImportChecks_PostingGuard ON dbo.ImportChecks
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM (SELECT ImportId FROM inserted UNION SELECT ImportId FROM deleted) AS a
        JOIN dbo.ImportReceipts AS r WITH (UPDLOCK, HOLDLOCK) ON r.ImportId = a.ImportId
        WHERE r.Status = ''''COMPLETED''''
    ) THROW 51202, ''''Inspection of a completed receipt cannot be changed.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_ImportCheckDetails_Validate ON dbo.ImportCheckDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM (SELECT ImportId FROM inserted UNION SELECT ImportId FROM deleted) AS a
        JOIN dbo.ImportReceipts AS r WITH (UPDLOCK, HOLDLOCK) ON r.ImportId = a.ImportId
        WHERE r.Status = ''''COMPLETED''''
    ) THROW 51202, ''''Inspection of a completed receipt cannot be changed.'''', 1;

    IF EXISTS (
        SELECT 1 FROM inserted AS i
        JOIN dbo.ImportDetails AS l ON l.ImportDetailId = i.ImportDetailId
        WHERE i.GoodQuantity + i.BadQuantity > l.Quantity
    ) THROW 51203, ''''Inspection quantity exceeds the receipt line quantity.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_DeliveryDetails_Validate ON dbo.DeliveryDetails
AFTER INSERT, UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted AS i
        WHERE NOT EXISTS (SELECT 1 FROM dbo.StockPostings WHERE ExportId = i.ExportId)
    ) THROW 51204, ''''Delivery lines require a posted export.'''', 1;

    IF EXISTS (
        SELECT 1
        FROM dbo.DeliveryDetails AS d WITH (UPDLOCK, HOLDLOCK)
        JOIN dbo.ExportDetails AS x ON x.ExportDetailId = d.ExportDetailId
        WHERE d.ExportDetailId IN (SELECT ExportDetailId FROM inserted)
        GROUP BY x.ExportDetailId, x.Quantity
        HAVING SUM(d.Quantity) > x.Quantity
    ) THROW 51205, ''''Total delivery quantity exceeds the export line.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_PurchaseOrderDetails_ProtectPostedQuantity ON dbo.PurchaseOrderDetails
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted AS i
        JOIN dbo.ImportDetails AS d ON d.OrderDetailId = i.OrderDetailId
        JOIN dbo.StockPostings AS p ON p.ImportId = d.ImportId
        GROUP BY i.OrderDetailId, i.Quantity
        HAVING SUM(d.Quantity) > i.Quantity
    ) THROW 51206, ''''Order quantity cannot fall below posted receipts.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_SalesOrderDetails_ProtectPostedQuantity ON dbo.SalesOrderDetails
AFTER UPDATE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM inserted AS i
        JOIN dbo.ExportDetails AS d ON d.SalesOrderDetailId = i.SalesOrderDetailId
        JOIN dbo.StockPostings AS p ON p.ExportId = d.ExportId
        GROUP BY i.SalesOrderDetailId, i.Quantity
        HAVING SUM(d.Quantity) > i.Quantity
    ) THROW 51206, ''''Order quantity cannot fall below posted exports.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE TRIGGER dbo.TR_StockCheckDetails_ProtectPosting ON dbo.StockCheckDetails
AFTER INSERT, UPDATE, DELETE
AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS (
        SELECT 1 FROM (SELECT StockCheckId FROM inserted UNION SELECT StockCheckId FROM deleted) AS a
        JOIN dbo.StockAdjustments AS adj WITH (UPDLOCK, HOLDLOCK) ON adj.StockCheckId = a.StockCheckId
        WHERE adj.Status = ''''COMPLETED''''
    ) THROW 51207, ''''Count lines cannot be changed after the adjustment is posted.'''', 1;
END;'';

EXEC sys.sp_executesql N''CREATE ROLE warehouse_stock_operator AUTHORIZATION dbo;
GRANT EXECUTE ON OBJECT::dbo.PostStockDocument TO warehouse_stock_operator;
GRANT SELECT ON OBJECT::dbo.Stock TO warehouse_stock_operator;
GRANT SELECT ON OBJECT::dbo.StockHistory TO warehouse_stock_operator;
DENY INSERT, UPDATE, DELETE ON OBJECT::dbo.Stock TO warehouse_stock_operator;
DENY INSERT, UPDATE, DELETE ON OBJECT::dbo.StockPostings TO warehouse_stock_operator;'';

COMMIT TRANSACTION;
SELECT DB_NAME() AS DatabaseName,
       (SELECT COUNT(*) FROM sys.tables WHERE is_ms_shipped = 0) AS TableCount,
       (SELECT COUNT(*) FROM sys.foreign_keys) AS ForeignKeyCount;
';
END TRY
BEGIN CATCH
    IF XACT_STATE() <> 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

EXEC [WarehouseManagement_Detailed].sys.sp_executesql N'SET NOCOUNT ON;
IF OBJECT_ID(N''dbo.Seq_Code_PO'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_PO AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_SO'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_SO AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_IN'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_IN AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_OUT'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_OUT AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_DEL'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_DEL AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_TR'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_TR AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_COUNT'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_COUNT AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_ADJ'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_ADJ AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_CR'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_CR AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_SR'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_SR AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_PRODUCT'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_PRODUCT AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_CUSTOMER'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_CUSTOMER AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_SUPPLIER'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_SUPPLIER AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_WH'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_WH AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_SHELF'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_SHELF AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_LOC'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_LOC AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');
IF OBJECT_ID(N''dbo.Seq_Code_EMP'',N''SO'') IS NULL EXEC(N''CREATE SEQUENCE dbo.Seq_Code_EMP AS BIGINT START WITH 1 INCREMENT BY 1 MAXVALUE 9999999999999999 NO CYCLE'');

ALTER SEQUENCE dbo.Seq_Code_PO MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_SO MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_IN MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_OUT MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_DEL MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_TR MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_COUNT MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_ADJ MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_CR MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_SR MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_PRODUCT MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_CUSTOMER MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_SUPPLIER MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_WH MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_SHELF MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_LOC MAXVALUE 9999999999999999 NO CYCLE;
ALTER SEQUENCE dbo.Seq_Code_EMP MAXVALUE 9999999999999999 NO CYCLE;
';
GO

-- Supplier workspace and product source classification.
EXEC [WarehouseManagement_Detailed].sys.sp_executesql N'SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH(''dbo.Products'',''OriginType'') IS NULL
 ALTER TABLE dbo.Products ADD OriginType varchar(12) NOT NULL CONSTRAINT DF_Products_Origin DEFAULT ''UNKNOWN'', CountryOfOrigin nvarchar(80) NULL;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name=''CK_Products_Origin'')
 EXEC(N''ALTER TABLE dbo.Products WITH CHECK ADD CONSTRAINT CK_Products_Origin CHECK(OriginType IN (''''UNKNOWN'''',''''DOMESTIC'''',''''IMPORTED'''') AND (OriginType<>''''IMPORTED'''' OR NULLIF(LTRIM(RTRIM(CountryOfOrigin)),'''''''') IS NOT NULL));'');
IF OBJECT_ID(''dbo.SupplierGroups'') IS NULL
 CREATE TABLE dbo.SupplierGroups(SupplierGroupId int IDENTITY PRIMARY KEY, GroupName nvarchar(80) NOT NULL UNIQUE);
IF COL_LENGTH(''dbo.Suppliers'',''SupplierGroupId'') IS NULL
 ALTER TABLE dbo.Suppliers ADD SupplierGroupId int NULL REFERENCES dbo.SupplierGroups(SupplierGroupId), LegalName nvarchar(200) NULL,
 PaymentTermDays int NOT NULL CONSTRAINT DF_Suppliers_Terms DEFAULT 0 CHECK(PaymentTermDays BETWEEN 0 AND 3650),
 CreditLimit decimal(18,2) NULL CHECK(CreditLimit>=0), MinimumOrderValue decimal(18,2) NULL CHECK(MinimumOrderValue>=0),
 DefaultLeadTimeDays int NOT NULL CONSTRAINT DF_Suppliers_Lead DEFAULT 0 CHECK(DefaultLeadTimeDays BETWEEN 0 AND 3650),
 ReturnPolicy nvarchar(1000) NULL, WarrantyPolicy nvarchar(1000) NULL, Notes nvarchar(1000) NULL,
 ModifiedAt datetime2 NOT NULL CONSTRAINT DF_Suppliers_Modified DEFAULT SYSUTCDATETIME(), RowVersion rowversion;
IF COL_LENGTH(''dbo.SupplierContacts'',''Position'') IS NULL
 ALTER TABLE dbo.SupplierContacts ADD Position nvarchar(80) NULL, IsPrimary bit NOT NULL CONSTRAINT DF_SupplierContacts_Primary DEFAULT 0;
IF COL_LENGTH(''dbo.SupplierAddresses'',''AddressType'') IS NULL
 ALTER TABLE dbo.SupplierAddresses ADD AddressType varchar(12) NOT NULL CONSTRAINT DF_SupplierAddresses_Type DEFAULT ''OFFICE'' CHECK(AddressType IN (''OFFICE'',''WAREHOUSE'',''INVOICE'',''RETURN'')), IsPrimary bit NOT NULL CONSTRAINT DF_SupplierAddresses_Primary DEFAULT 0;
IF OBJECT_ID(''dbo.SupplierBankAccounts'') IS NULL
 CREATE TABLE dbo.SupplierBankAccounts(SupplierBankAccountId int IDENTITY PRIMARY KEY, SupplierId int NOT NULL REFERENCES dbo.Suppliers(SupplierId),
 BankName nvarchar(120) NOT NULL, Branch nvarchar(120) NULL, AccountNumber varchar(40) NOT NULL,
 AccountHolder nvarchar(150) NOT NULL, IsPrimary bit NOT NULL DEFAULT 0, UNIQUE(SupplierId,AccountNumber,BankName));
IF COL_LENGTH(''dbo.ProductSuppliers'',''PurchasePrice'') IS NULL
 ALTER TABLE dbo.ProductSuppliers ADD PurchasePrice decimal(18,2) NULL CHECK(PurchasePrice>=0),
 MinOrderQuantity decimal(18,2) NOT NULL CONSTRAINT DF_ProductSuppliers_MOQ DEFAULT 1 CHECK(MinOrderQuantity>0),
 OrderMultiple decimal(18,2) NOT NULL CONSTRAINT DF_ProductSuppliers_Multiple DEFAULT 1 CHECK(OrderMultiple>0),
 LeadTimeDays int NOT NULL CONSTRAINT DF_ProductSuppliers_Lead DEFAULT 0 CHECK(LeadTimeDays BETWEEN 0 AND 3650),
 ValidFrom date NULL, ValidTo date NULL, IsActive bit NOT NULL CONSTRAINT DF_ProductSuppliers_Active DEFAULT 1;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name=''CK_ProductSuppliers_Dates'')
 EXEC(N''ALTER TABLE dbo.ProductSuppliers WITH CHECK ADD CONSTRAINT CK_ProductSuppliers_Dates CHECK(ValidTo IS NULL OR (ValidFrom IS NOT NULL AND ValidTo>=ValidFrom));'');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name=''UX_SupplierContacts_Primary'')
 EXEC(N''CREATE UNIQUE INDEX UX_SupplierContacts_Primary ON dbo.SupplierContacts(SupplierId) WHERE IsPrimary=1;'');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name=''UX_SupplierAddresses_Primary'')
 EXEC(N''CREATE UNIQUE INDEX UX_SupplierAddresses_Primary ON dbo.SupplierAddresses(SupplierId,AddressType) WHERE IsPrimary=1;'');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name=''UX_SupplierBanks_Primary'')
 EXEC(N''CREATE UNIQUE INDEX UX_SupplierBanks_Primary ON dbo.SupplierBankAccounts(SupplierId) WHERE IsPrimary=1;'');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name=''UX_Suppliers_TaxCode'')
BEGIN
 UPDATE dbo.Suppliers SET TaxCode=NULLIF(UPPER(LTRIM(RTRIM(TaxCode))),'''') WHERE TaxCode IS NOT NULL;
 IF EXISTS(SELECT TaxCode FROM dbo.Suppliers WHERE TaxCode IS NOT NULL GROUP BY TaxCode HAVING COUNT(*)>1)
  THROW 52901,''Duplicate supplier tax codes. Resolve duplicates before applying migration; no data was committed.'',1;
 CREATE UNIQUE INDEX UX_Suppliers_TaxCode ON dbo.Suppliers(TaxCode) WHERE TaxCode IS NOT NULL;
END;
COMMIT;

';
GO

