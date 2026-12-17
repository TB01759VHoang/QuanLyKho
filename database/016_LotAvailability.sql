-- Isolated, inactive preparation. No policy defaults, no SKU activation.
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    THROW 51600,'Fresh session on isolated lot integration database required.',1;
IF OBJECT_ID('dbo.ImportLotPostingLines','U') IS NULL OR OBJECT_ID('dbo.LotPostingModuleBackups','U') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    THROW 51601,'Migration 015 and intact activation guard required.',1;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 51602,'Cannot lock lot availability installation.',1;
IF OBJECT_ID('dbo.WarehouseLotPolicies','U') IS NULL
    CREATE TABLE dbo.WarehouseLotPolicies(
        WarehouseId int NOT NULL PRIMARY KEY REFERENCES dbo.Warehouses(WarehouseId),
        WindowsTimeZoneId sysname NOT NULL CHECK(LEN(WindowsTimeZoneId)>0 AND DATALENGTH(WindowsTimeZoneId)=DATALENGTH(LTRIM(RTRIM(WindowsTimeZoneId)))),
        ExpiryDayInclusive bit NOT NULL,
        OpeningCohortFifoAllowed bit NOT NULL,
        PolicyApproved bit NOT NULL DEFAULT(0),
        PolicyEvidence nvarchar(500) NULL,
        UpdatedBy int NOT NULL REFERENCES dbo.Employees(EmployeeId),
        UpdatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),
        Version rowversion NOT NULL,
        CONSTRAINT CK_WarehouseLotPolicies_Evidence CHECK(PolicyApproved=0 OR (PolicyEvidence IS NOT NULL AND LEN(LTRIM(RTRIM(PolicyEvidence)))>0))
    );
GO
CREATE OR ALTER VIEW dbo.LotWarehouseAges AS
    SELECT WarehouseId,ProductId,LotId,MIN(SortAt) AS ReceivedAt,
        CONVERT(bit,MAX(OpeningCohort)) AS HasOpeningCohort
    FROM(
        SELECT l.WarehouseId,l.ProductId,l.LotId,p.PostedAt AS SortAt,0 AS OpeningCohort
        FROM dbo.ImportLotPostingLines l JOIN dbo.StockPostings p ON p.PostingId=l.PostingId
        UNION ALL
        -- Preparation cohort, not a fabricated historical physical arrival timestamp.
        SELECT v.WarehouseId,v.ProductId,v.ToLotId,r.PreparedAt,1
        FROM dbo.LotOpeningVerifications v JOIN dbo.LotMigrationRuns r ON r.RequestId=v.MigrationRequestId
    ) ages GROUP BY WarehouseId,ProductId,LotId;
GO
CREATE OR ALTER VIEW dbo.LotEligibleBalances AS
    WITH balances AS(
        SELECT b.*,SUM(b.Quantity) OVER(PARTITION BY b.WarehouseId,b.LocationId,b.ProductId) AS PhysicalLots
        FROM dbo.StockLotBalances b
    ), days AS(
        SELECT c.WarehouseId,c.ExpiryDayInclusive,c.OpeningCohortFifoAllowed,c.WindowsTimeZoneId,
            CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE
                (CASE WHEN z.name IS NOT NULL THEN z.name ELSE N'UTC' END)) AS WarehouseDate
        FROM dbo.WarehouseLotPolicies c LEFT JOIN sys.time_zone_info z ON z.name=c.WindowsTimeZoneId
        WHERE c.PolicyApproved=1 AND z.name IS NOT NULL
    )
    SELECT b.WarehouseId,b.LocationId,b.ProductId,b.LotId,b.Quantity AS EligibleQuantity,b.Version AS BalanceVersion,
        l.ExpiryDate,a.ReceivedAt,a.HasOpeningCohort,d.WarehouseDate,d.ExpiryDayInclusive,d.WindowsTimeZoneId
    FROM balances b
    JOIN dbo.Stock s ON s.WarehouseId=b.WarehouseId AND s.LocationId=b.LocationId AND s.ProductId=b.ProductId AND s.Quantity=b.PhysicalLots
    JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=b.ProductId AND cfg.TrackingEnabled=1
    JOIN dbo.Products p ON p.ProductId=b.ProductId AND p.IsActive=1
    JOIN dbo.Warehouses w ON w.WarehouseId=b.WarehouseId AND w.IsActive=1
    JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId AND loc.IsActive=1 AND loc.IsQuarantine=0
    JOIN dbo.InventoryLots l ON l.LotId=b.LotId AND l.ProductId=b.ProductId AND l.IsVerified=1
    JOIN dbo.LotWarehouseAges a ON a.WarehouseId=b.WarehouseId AND a.ProductId=b.ProductId AND a.LotId=b.LotId
    JOIN days d ON d.WarehouseId=b.WarehouseId
    WHERE b.Quantity>0 AND (a.HasOpeningCohort=0 OR d.OpeningCohortFifoAllowed=1)
        AND ((l.ExpiryDate IS NULL AND cfg.ExpiryRequired=0) OR l.ExpiryDate>d.WarehouseDate
            OR (d.ExpiryDayInclusive=1 AND l.ExpiryDate=d.WarehouseDate));
GO
-- Replace only the legacy eligible-quantity expression, preserving all current
-- warehouse/product/location filters and the exact existing held-stock branch.
DECLARE @availabilityOriginal nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.SalesAvailability'));
DECLARE @availabilityDefinition nvarchar(max)=@availabilityOriginal;
DECLARE @availabilityAnchor nvarchar(max)=N's.Quantity Eligible';
-- Bound the CASE before Eligible-Held: a SUM is decimal(38,2), whose subtraction
-- could otherwise lose a fractional digit through SQL precision/scale reduction.
DECLARE @availabilityHook nvarchar(max)=N'CONVERT(decimal(28,2),CASE WHEN EXISTS(SELECT 1 FROM dbo.ProductLotSettings ps WHERE ps.ProductId=s.ProductId AND ps.TrackingEnabled=1) THEN ISNULL((SELECT SUM(lb.EligibleQuantity) FROM dbo.LotEligibleBalances lb WHERE lb.WarehouseId=s.WarehouseId AND lb.LocationId=s.LocationId AND lb.ProductId=s.ProductId),0) ELSE s.Quantity END) Eligible /* LOT-AVAIL-016 */';
IF @availabilityOriginal IS NULL THROW 51603,'Sales availability definition unavailable.',1;
IF NOT EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='016-AVAIL')
BEGIN
    IF CHARINDEX(N'LOT-AVAIL-016',@availabilityOriginal)>0 THROW 51603,'Availability hook lacks original backup.',1;
    INSERT dbo.LotPostingModuleBackups(MigrationId,DefinitionText,DefinitionHash)
        VALUES('016-AVAIL',@availabilityOriginal,HASHBYTES('SHA2_256',CONVERT(varbinary(max),@availabilityOriginal)));
END;
IF EXISTS(SELECT 1 FROM dbo.LotPostingModuleBackups WHERE MigrationId='016-AVAIL'
    AND DefinitionHash<>HASHBYTES('SHA2_256',CONVERT(varbinary(max),DefinitionText)))
    THROW 51603,'Availability module backup integrity check failed.',1;
IF CHARINDEX(N'LOT-AVAIL-016',@availabilityDefinition)=0
BEGIN
    IF (LEN(@availabilityDefinition)-LEN(REPLACE(@availabilityDefinition,@availabilityAnchor,N'')))/LEN(@availabilityAnchor)<>1
        THROW 51603,'Availability expression drift; inspect before updating.',1;
    SET @availabilityDefinition=REPLACE(@availabilityDefinition,@availabilityAnchor,@availabilityHook);
END
ELSE IF (LEN(@availabilityDefinition)-LEN(REPLACE(@availabilityDefinition,@availabilityHook,N'')))/LEN(@availabilityHook)<>1
    OR (LEN(@availabilityDefinition)-LEN(REPLACE(@availabilityDefinition,N'LOT-AVAIL-016',N'')))/LEN(N'LOT-AVAIL-016')<>1
    THROW 51603,'Availability hook differs from reviewed integration.',1;
DECLARE @viewStart int=CHARINDEX(N'VIEW',UPPER(@availabilityDefinition));
IF @viewStart NOT BETWEEN 1 AND 40 THROW 51603,'Unexpected availability view declaration.',1;
SET @availabilityDefinition=N'ALTER '+SUBSTRING(@availabilityDefinition,@viewStart,LEN(@availabilityDefinition));
EXEC sys.sp_executesql @availabilityDefinition;
COMMIT;
