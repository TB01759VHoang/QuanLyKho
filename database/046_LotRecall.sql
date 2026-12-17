SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.ReceiptPriority') IS NULL THROW 54600,'Apply 045 before 046.',1;
IF OBJECT_ID('dbo.LotTransferTransit') IS NOT NULL AND OBJECT_ID('dbo.LotRecalls') IS NULL
BEGIN
 CREATE TABLE dbo.LotRecalls(RecallId int IDENTITY PRIMARY KEY,LotId int NOT NULL UNIQUE REFERENCES dbo.InventoryLots,Actor int NOT NULL REFERENCES dbo.Users,
   Reference nvarchar(250) NOT NULL,CreatedAt datetime2 NOT NULL DEFAULT SYSUTCDATETIME(),ClosedAt datetime2 NULL,ClosedBy int NULL REFERENCES dbo.Users);
 CREATE TABLE dbo.RecallWork(TaskId int IDENTITY PRIMARY KEY,RecallId int NOT NULL REFERENCES dbo.LotRecalls,WarehouseId int NOT NULL REFERENCES dbo.Warehouses,
   Place nvarchar(250) NOT NULL,Quantity decimal(18,2) NOT NULL CHECK(Quantity>0),Recovered decimal(18,2) NOT NULL DEFAULT 0,
   Consumed decimal(18,2) NOT NULL DEFAULT 0,ConfirmedBy int NULL REFERENCES dbo.Users,Evidence nvarchar(250) NULL,ConfirmedAt datetime2 NULL,
   CHECK(Recovered>=0 AND Consumed>=0 AND Recovered+Consumed<=Quantity));
END;
IF OBJECT_ID('dbo.LotRecalls') IS NOT NULL
BEGIN
 EXEC sys.sp_executesql N'CREATE OR ALTER TRIGGER dbo.TR_StockLotBalances_Recalls ON dbo.StockLotBalances AFTER UPDATE,DELETE,INSERT AS
 BEGIN
    SET NOCOUNT ON;
    IF EXISTS(SELECT 1 FROM deleted d JOIN dbo.LotRecalls r ON d.LotId=r.LotId
      LEFT JOIN inserted i ON i.LotId=d.LotId AND i.LocationId=d.LocationId AND i.WarehouseId=d.WarehouseId AND i.ProductId=d.ProductId
      WHERE ISNULL(i.Quantity,0)<d.Quantity)
      THROW 54601,N''Lô bị thu hồi. Không cấp hoặc chuyển tiếp.'',1;
    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.LotRecalls r ON i.LotId=r.LotId
      JOIN dbo.WarehouseLocations l ON l.LocationId=i.LocationId
      LEFT JOIN deleted d ON d.LotId=i.LotId AND d.LocationId=i.LocationId AND d.WarehouseId=i.WarehouseId AND d.ProductId=i.ProductId
      WHERE i.Quantity>ISNULL(d.Quantity,0) AND l.IsQuarantine=0)
      THROW 54601,N''Hàng thu hồi chỉ nhận vào cách ly.'',1;
 END;';
 DECLARE @body nvarchar(max)=OBJECT_DEFINITION(OBJECT_ID('dbo.LotEligibleBalances'));
 IF @body IS NULL OR CHARINDEX('VIEW dbo.LotEligibleBalances',@body)=0 OR CHARINDEX('WHERE b.Quantity>0',@body)=0 THROW 54602,'Review lot eligibility definition.',1;
 IF CHARINDEX('dbo.LotRecalls',@body)=0
 BEGIN
  SET @body=N'CREATE OR ALTER '+SUBSTRING(@body,CHARINDEX('VIEW dbo.LotEligibleBalances',@body),LEN(@body));
  SET @body=REPLACE(@body,'WHERE b.Quantity>0','WHERE b.Quantity>0 AND NOT EXISTS(SELECT 1 FROM dbo.LotRecalls r WHERE r.LotId=b.LotId)');
  EXEC sys.sp_executesql @body;
 END;
END;
COMMIT;
GO
