SET NOCOUNT ON;
SET XACT_ABORT ON;
SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
BEGIN TRANSACTION;

IF COL_LENGTH('dbo.Products','ListPrice') IS NULL
BEGIN
    ALTER TABLE dbo.Products ADD ListPrice decimal(18,2) NULL
        CONSTRAINT CK_Products_ListPrice CHECK (ListPrice > 0);

    EXEC sys.sp_executesql N'
        DECLARE @today date=CONVERT(date,DATEADD(hour,7,SYSUTCDATETIME()));
        UPDATE p SET ListPrice=s.Price
        FROM dbo.Products p
        CROSS APPLY (
            SELECT TOP(1) Price FROM dbo.ProductPrices
            WHERE ProductId=p.ProductId AND PriceType=''SELL'' AND StartDate<=@today
                AND (EndDate IS NULL OR EndDate>=@today)
            ORDER BY StartDate DESC, ProductPriceId DESC
        ) s WHERE s.Price>0;';
END;

IF NOT EXISTS(SELECT 1 FROM dbo.Permissions WHERE PermissionCode='CATALOG_SELL_PRICE_EDIT')
BEGIN
    INSERT dbo.Permissions(PermissionCode,PermissionName)
    VALUES('CATALOG_SELL_PRICE_EDIT',N'Thiết lập giá niêm yết');
    INSERT dbo.RolePermissions(RoleId,PermissionId)
    SELECT r.RoleId,p.PermissionId FROM dbo.Roles r CROSS JOIN dbo.Permissions p
    WHERE r.RoleName=N'Manager' AND p.PermissionCode='CATALOG_SELL_PRICE_EDIT';
END;
COMMIT;

