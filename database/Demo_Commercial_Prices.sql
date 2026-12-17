SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME()<>'QuanLyKho_Integration_Demo' THROW 51131,'Only the commercial demo uses these sample prices.',1;
UPDATE p SET ListPrice=seed.Price
FROM dbo.Products p JOIN (VALUES
    ('SP-000001',100000),('SP-000002',78000),('SP-000003',32000),
    ('SP-000004',45000),('SP-000005',22000),('SP-000006',390000),
    ('SP-000007',36000),('SP-000008',29000),('SP-000009',18000),
    ('SP-000010',25000),('SP-000011',26000),('SP-000012',42000),
    ('SP-000013',12000)
) seed(Code,Price) ON seed.Code=p.ProductCode
WHERE p.ListPrice IS NULL;

