SET NOCOUNT ON;
SET XACT_ABORT ON;
IF OBJECT_ID('dbo.ReceiptActions','U') IS NULL THROW 55300,'Apply 052 before 053.',1;
BEGIN TRANSACTION;
-- Keep all existing unit IDs, conversions and historical snapshots.
INSERT dbo.Units(UnitName)
SELECT v.Name FROM (VALUES (N'Cái'),(N'Chai'),(N'Cuộn'),(N'Lốc'),(N'Vỉ'),(N'Thùng'),(N'Hộp'),
 (N'Gói'),(N'Bao'),(N'Túi'),(N'Lon'),(N'Can'),(N'Bộ'),(N'Đôi'),(N'Kiện'),(N'Tờ'),(N'Ram'),
 (N'Quyển'),(N'Tập'),(N'Cây'),(N'Chiếc'),(N'kg'),(N'g'),(N'L'),(N'mL'),(N'm'),(N'cm')) v(Name)
WHERE NOT EXISTS (SELECT 1 FROM dbo.Units u WITH(UPDLOCK,HOLDLOCK)
 WHERE LOWER(LTRIM(RTRIM(u.UnitName)))=LOWER(v.Name));
IF COL_LENGTH('dbo.WarehouseSupplyRules','Safety') IS NULL
 ALTER TABLE dbo.WarehouseSupplyRules ADD Safety decimal(18,2) NOT NULL CONSTRAINT DF_RuleSafety DEFAULT 0, Maximum decimal(18,2) NULL;
IF COL_LENGTH('dbo.SourcingActions','Safety') IS NULL
 ALTER TABLE dbo.SourcingActions ADD Safety decimal(18,2) NOT NULL CONSTRAINT DF_ActionSafety DEFAULT 0,
 Maximum decimal(18,2) NULL,PreviousSafety decimal(18,2) NOT NULL CONSTRAINT DF_OldSafety DEFAULT 0,PreviousMaximum decimal(18,2) NULL;
GO
IF OBJECT_ID('dbo.CK_StockBands','C') IS NULL
 ALTER TABLE dbo.WarehouseSupplyRules ADD CONSTRAINT CK_StockBands CHECK(
  Safety>=0 AND Safety<=Minimum AND Safety=FLOOR(Safety) AND
  (Maximum IS NULL OR (Maximum>=Target AND Maximum=FLOOR(Maximum))));
IF OBJECT_ID('dbo.CK_SourcingBands','C') IS NULL
 ALTER TABLE dbo.SourcingActions ADD CONSTRAINT CK_SourcingBands CHECK(
  Safety>=0 AND Safety<=Minimum AND Minimum<=Target AND Safety=FLOOR(Safety) AND
  (Maximum IS NULL OR (Maximum>=Target AND Maximum=FLOOR(Maximum))));
GO
CREATE OR ALTER VIEW dbo.StockBands AS
SELECT s.WarehouseId,s.ProductId,s.Minimum,s.Target,s.Eligible,ISNULL(r.Safety,0) Safety,r.Maximum,
  CASE WHEN s.Eligible<ISNULL(r.Safety,0) THEN 'SAFETY'
       WHEN s.Eligible<s.Minimum THEN 'MIN'
       WHEN s.Eligible>r.Maximum THEN 'MAX'
       WHEN r.Maximum IS NULL AND s.Minimum=0 THEN 'UNSET'
       ELSE 'OK' END Band
FROM dbo.WarehouseSupply s LEFT JOIN dbo.WarehouseSupplyRules r
 ON r.WarehouseId=s.WarehouseId AND r.ProductId=s.ProductId;
GO
COMMIT;
GO
