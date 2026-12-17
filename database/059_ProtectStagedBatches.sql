SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
IF @lock<0 THROW 55900,N'Kho đang ghi sổ. Hãy thử lại qua trình nâng cấp.',1;
IF COL_LENGTH('dbo.DepartmentPickNotes','ProtectAfterExpiry') IS NULL
BEGIN
    ALTER TABLE dbo.DepartmentPickNotes ADD ProtectAfterExpiry bit NOT NULL
        CONSTRAINT DF_DepartmentPickNotes_ProtectAfterExpiry DEFAULT 1 WITH VALUES;
    -- Holds released before deployment cannot be recreated safely.
    EXEC sys.sp_executesql N'UPDATE n SET ProtectAfterExpiry=0 FROM dbo.DepartmentPickNotes n
        JOIN dbo.DepartmentBatches b ON b.BatchId=n.BatchId WHERE b.ExpiresAt<=SYSUTCDATETIME();';
END;
GO
CREATE OR ALTER VIEW dbo.DepartmentProtectedBatches AS
SELECT b.BatchId,b.WarehouseId
FROM dbo.DepartmentBatches b
WHERE b.State='PICKING' AND (b.ExpiresAt>SYSUTCDATETIME()
    OR EXISTS(SELECT 1 FROM dbo.DepartmentPickNotes n WHERE n.BatchId=b.BatchId AND n.ProtectAfterExpiry=1));
GO
CREATE OR ALTER VIEW dbo.DepartmentPickHolds AS
SELECT b.WarehouseId,p.LocationId,p.ProductId,SUM(p.Quantity) Quantity
FROM dbo.DepartmentBatchPicks p JOIN dbo.DepartmentProtectedBatches b ON b.BatchId=p.BatchId
GROUP BY b.WarehouseId,p.LocationId,p.ProductId;
GO
CREATE OR ALTER TRIGGER dbo.TR_DepartmentIssues_ProtectPicks ON dbo.DepartmentIssues AFTER INSERT AS
BEGIN
    SET NOCOUNT ON;
    IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.DepartmentBatchPicks p ON p.RequestId=i.DepartmentRequestId
        JOIN dbo.DepartmentProtectedBatches b ON b.BatchId=p.BatchId)
        THROW 53202,N'Yêu cầu đã có người nhận soạn hoặc có hàng trong khay chờ kiểm.',1;
END;
GO
COMMIT;
GO
