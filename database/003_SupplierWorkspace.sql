SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.Products','OriginType') IS NULL
 ALTER TABLE dbo.Products ADD OriginType varchar(12) NOT NULL CONSTRAINT DF_Products_Origin DEFAULT 'UNKNOWN', CountryOfOrigin nvarchar(80) NULL;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_Products_Origin')
 EXEC(N'ALTER TABLE dbo.Products WITH CHECK ADD CONSTRAINT CK_Products_Origin CHECK(OriginType IN (''UNKNOWN'',''DOMESTIC'',''IMPORTED'') AND (OriginType<>''IMPORTED'' OR NULLIF(LTRIM(RTRIM(CountryOfOrigin)),'''') IS NOT NULL));');
IF OBJECT_ID('dbo.SupplierGroups') IS NULL
 CREATE TABLE dbo.SupplierGroups(SupplierGroupId int IDENTITY PRIMARY KEY, GroupName nvarchar(80) NOT NULL UNIQUE);
IF COL_LENGTH('dbo.Suppliers','SupplierGroupId') IS NULL
 ALTER TABLE dbo.Suppliers ADD SupplierGroupId int NULL REFERENCES dbo.SupplierGroups(SupplierGroupId), LegalName nvarchar(200) NULL,
 PaymentTermDays int NOT NULL CONSTRAINT DF_Suppliers_Terms DEFAULT 0 CHECK(PaymentTermDays BETWEEN 0 AND 3650),
 CreditLimit decimal(18,2) NULL CHECK(CreditLimit>=0), MinimumOrderValue decimal(18,2) NULL CHECK(MinimumOrderValue>=0),
 DefaultLeadTimeDays int NOT NULL CONSTRAINT DF_Suppliers_Lead DEFAULT 0 CHECK(DefaultLeadTimeDays BETWEEN 0 AND 3650),
 ReturnPolicy nvarchar(1000) NULL, WarrantyPolicy nvarchar(1000) NULL, Notes nvarchar(1000) NULL,
 ModifiedAt datetime2 NOT NULL CONSTRAINT DF_Suppliers_Modified DEFAULT SYSUTCDATETIME(), RowVersion rowversion;
IF COL_LENGTH('dbo.SupplierContacts','Position') IS NULL
 ALTER TABLE dbo.SupplierContacts ADD Position nvarchar(80) NULL, IsPrimary bit NOT NULL CONSTRAINT DF_SupplierContacts_Primary DEFAULT 0;
IF COL_LENGTH('dbo.SupplierAddresses','AddressType') IS NULL
 ALTER TABLE dbo.SupplierAddresses ADD AddressType varchar(12) NOT NULL CONSTRAINT DF_SupplierAddresses_Type DEFAULT 'OFFICE' CHECK(AddressType IN ('OFFICE','WAREHOUSE','INVOICE','RETURN')), IsPrimary bit NOT NULL CONSTRAINT DF_SupplierAddresses_Primary DEFAULT 0;
IF OBJECT_ID('dbo.SupplierBankAccounts') IS NULL
 CREATE TABLE dbo.SupplierBankAccounts(SupplierBankAccountId int IDENTITY PRIMARY KEY, SupplierId int NOT NULL REFERENCES dbo.Suppliers(SupplierId),
 BankName nvarchar(120) NOT NULL, Branch nvarchar(120) NULL, AccountNumber varchar(40) NOT NULL,
 AccountHolder nvarchar(150) NOT NULL, IsPrimary bit NOT NULL DEFAULT 0, UNIQUE(SupplierId,AccountNumber,BankName));
IF COL_LENGTH('dbo.ProductSuppliers','PurchasePrice') IS NULL
 ALTER TABLE dbo.ProductSuppliers ADD PurchasePrice decimal(18,2) NULL CHECK(PurchasePrice>=0),
 MinOrderQuantity decimal(18,2) NOT NULL CONSTRAINT DF_ProductSuppliers_MOQ DEFAULT 1 CHECK(MinOrderQuantity>0),
 OrderMultiple decimal(18,2) NOT NULL CONSTRAINT DF_ProductSuppliers_Multiple DEFAULT 1 CHECK(OrderMultiple>0),
 LeadTimeDays int NOT NULL CONSTRAINT DF_ProductSuppliers_Lead DEFAULT 0 CHECK(LeadTimeDays BETWEEN 0 AND 3650),
 ValidFrom date NULL, ValidTo date NULL, IsActive bit NOT NULL CONSTRAINT DF_ProductSuppliers_Active DEFAULT 1;
IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductSuppliers_Dates')
 EXEC(N'ALTER TABLE dbo.ProductSuppliers WITH CHECK ADD CONSTRAINT CK_ProductSuppliers_Dates CHECK(ValidTo IS NULL OR (ValidFrom IS NOT NULL AND ValidTo>=ValidFrom));');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='UX_SupplierContacts_Primary')
 EXEC(N'CREATE UNIQUE INDEX UX_SupplierContacts_Primary ON dbo.SupplierContacts(SupplierId) WHERE IsPrimary=1;');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='UX_SupplierAddresses_Primary')
 EXEC(N'CREATE UNIQUE INDEX UX_SupplierAddresses_Primary ON dbo.SupplierAddresses(SupplierId,AddressType) WHERE IsPrimary=1;');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='UX_SupplierBanks_Primary')
 EXEC(N'CREATE UNIQUE INDEX UX_SupplierBanks_Primary ON dbo.SupplierBankAccounts(SupplierId) WHERE IsPrimary=1;');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE name='UX_Suppliers_TaxCode')
BEGIN
 UPDATE dbo.Suppliers SET TaxCode=NULLIF(UPPER(LTRIM(RTRIM(TaxCode))),'') WHERE TaxCode IS NOT NULL;
 IF EXISTS(SELECT TaxCode FROM dbo.Suppliers WHERE TaxCode IS NOT NULL GROUP BY TaxCode HAVING COUNT(*)>1)
  THROW 52901,'Duplicate supplier tax codes. Resolve duplicates before applying migration; no data was committed.',1;
 CREATE UNIQUE INDEX UX_Suppliers_TaxCode ON dbo.Suppliers(TaxCode) WHERE TaxCode IS NOT NULL;
END;
COMMIT;

