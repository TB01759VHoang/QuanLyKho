-- Negative tests for the explicit adapter transaction opt-in. No committed writes.
SET NOCOUNT ON;SET XACT_ABORT ON;SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
 OR ISNULL(CHARINDEX('LOT-RECEIVE-AMBIENT-027',OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument'))),0)=0
 THROW 53900,'Fresh isolated copy with revised 025/027 required.',1;
DECLARE @request uniqueidentifier,@document int,@employee int,@type varchar(20),@originalType varchar(20),
 @case int=1,@actual int,@lock int,@flag bit,@callRequest uniqueidentifier,@callDocument int,@callEmployee int,
 @before bigint=(SELECT COUNT_BIG(*) FROM dbo.StockPostings);
SELECT TOP(1) @request=RequestId,@document=TransferId,@employee=EmployeeId,
 @originalType=CASE WHEN Mode='M' THEN 'TRANSFER' ELSE 'TRANSFER_SHIP' END
FROM dbo.TransferLotDrafts ORDER BY RequestId;
IF @request IS NULL THROW 53901,'Completed synthetic transfer suite source required.',1;
WHILE @case<=8
BEGIN
 SET @actual=0;SET @flag=CASE WHEN @case=1 THEN 0 ELSE 1 END;
 SET @callRequest=CASE WHEN @case=5 THEN NEWID() ELSE @request END;
 SET @callDocument=CASE WHEN @case=8 THEN 2147483647 ELSE @document END;
 SET @callEmployee=CASE WHEN @case=6 THEN 0 ELSE @employee END;
 SET @type=CASE WHEN @case=7 THEN 'IMPORT' ELSE @originalType END;
 IF @case=4 SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
 ELSE SET TRANSACTION ISOLATION LEVEL SERIALIZABLE;
 BEGIN TRY
  IF @case<>2 BEGIN TRANSACTION;
  IF @case NOT IN(2,3)
  BEGIN
   EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
   IF @lock<0 THROW 53902,'Cannot acquire test lock.',1;
  END;
  EXEC dbo.PostStockDocument @RequestId=@callRequest,@DocumentType=@type,@DocumentId=@callDocument,
   @EmployeeId=@callEmployee,@LotAdapterTransaction=@flag;
  THROW 53903,'Invalid ambient posting context was accepted.',1;
 END TRY
 BEGIN CATCH
  SET @actual=ERROR_NUMBER();IF XACT_STATE()<>0 ROLLBACK;
  IF @actual<>51100 THROW;
 END CATCH;
 IF @@TRANCOUNT<>0 OR (SELECT COUNT_BIG(*) FROM dbo.StockPostings)<>@before
  THROW 53904,'Guard test left a transaction or posting.',1;
 PRINT CONCAT('PASS LOT-ADAPTER-GUARD-0',@case,' expected=51100 actual=',@actual);
 SET @case+=1;
END;
SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
IF NOT EXISTS(SELECT 1 FROM dbo.StockLotBalances)
 OR EXISTS(SELECT 1 FROM dbo.StockLotBalances WHERE LEN(CONVERT(varchar(16),CONVERT(binary(8),Version),2))<>16
  OR CONVERT(binary(8),CONVERT(varchar(16),CONVERT(binary(8),Version),2),2)<>CONVERT(binary(8),Version))
 THROW 53905,'Rowversion must round-trip as sixteen hexadecimal characters.',1;
IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
 OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
 THROW 53906,'Trusted activation guard must remain intact.',1;
PRINT 'PASS LOT-ADAPTER-GUARD-09 rowversion hexadecimal round-trip and activation guard';
PRINT 'LOT-ADAPTER-GUARD-COMPLETE: all 9 additional regression checks passed';
