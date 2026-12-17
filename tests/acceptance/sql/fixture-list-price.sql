IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]%'
    THROW 51132,'Requires an isolated test database.',1;
UPDATE dbo.Products SET ListPrice=100000 WHERE ProductCode='QA-PROD' AND ListPrice IS NULL;
IF NOT EXISTS(SELECT 1 FROM dbo.Units WHERE UnitName=N'Tệp (400 tờ)')
    INSERT dbo.Units(UnitName) VALUES(N'Tệp (400 tờ)');

