
SET NOCOUNT ON;
DECLARE @Export int=(SELECT ExportId FROM dbo.ExportReceipts WHERE ExportCode='RE-$(Tag)-$(Index)'),
 @Employee int=(SELECT EmployeeId FROM dbo.Users WHERE UserName='admin'),
 @Request uniqueidentifier=NEWID();
WAITFOR TIME '$(StartTime)';
BEGIN TRY
 EXEC dbo.PostStockDocument @Request,'EXPORT',@Export,@Employee;
 PRINT 'POSTED';
END TRY
BEGIN CATCH
 IF ERROR_NUMBER()<>51118 THROW;
 PRINT 'INSUFFICIENT';
END CATCH;


