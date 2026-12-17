-- Storage constraints/edit compatibility only; NOT LotExportDraftService SQL tests.
SET NOCOUNT ON;
SET XACT_ABORT ON;
SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    OR OBJECT_ID('dbo.LotExportDraftLines','U') IS NULL
    THROW 52970,'Fresh session on isolated copy with migration 017 required.',1;
DECLARE @w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @customer int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='LOT-CUST'),
    @foreignProduct int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='LOT-OTHER'),
    @foreignLocation int=(SELECT l.LocationId FROM dbo.WarehouseLocations l JOIN dbo.Warehouses w ON w.WarehouseId=l.WarehouseId WHERE w.WarehouseCode='QA-B' AND l.LocationCode='QA-B1'),
    @product int,@lot int,@location int,@version binary(8),@order int,@source int,@receipt int,@detail int,
    @case int=1,@expected int,@actual int,@phase int,@request uniqueidentifier,@code varchar(30),@lock int;
SELECT TOP(1) @product=b.ProductId,@lot=b.LotId,@location=b.LocationId,@version=b.Version
FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId AND l.ProductId=b.ProductId
JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId
WHERE b.WarehouseId=@w AND l.IsVerified=1 AND b.Quantity>0 AND loc.IsQuarantine=0 ORDER BY b.LotId;
IF @w IS NULL OR @e IS NULL OR @customer IS NULL OR @product IS NULL OR @foreignProduct IS NULL OR @foreignLocation IS NULL
    THROW 52971,'Completed R2 synthetic opening verification fixture required.',1;
WHILE @case<=7
BEGIN
    SET @expected=CASE WHEN @case IN(2,3,4) THEN 547 WHEN @case IN(5,6) THEN 2627 ELSE 0 END;
    SET @phase=0;SET @actual=0;SET @request=NEWID();SET @code='LE-'+LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12);
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52972,'Cannot lock export schema fixture.',1;
        INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,@customer,@w,'APPROVED');SET @order=SCOPE_IDENTITY();
        INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@product,1,123);SET @source=SCOPE_IDENTITY();
        INSERT dbo.ExportReceipts(ExportCode,SalesOrderId,WarehouseId,CustomerId,CreatedBy,Status) VALUES(@code,@order,@w,@customer,@e,'APPROVED');SET @receipt=SCOPE_IDENTITY();
        INSERT dbo.ExportDetails(ExportId,SalesOrderId,SalesOrderDetailId,WarehouseId,LocationId,ProductId,Quantity) VALUES(@receipt,@order,@source,@w,@location,@product,1);SET @detail=SCOPE_IDENTITY();
        INSERT dbo.LotExportDrafts(RequestId,ExportId,WarehouseId,SalesOrderId,Revision,ExpectedRevision,EmployeeId,SourceVersion,PolicyVersion,PlannedWarehouseDate,RequestHash,LineCount)
            VALUES(@request,@receipt,@w,@order,1,0,@e,REPLICATE('A',64),0x0000000000000001,'20261127',REPLICATE('B',64),1);
        SET @phase=1;
        INSERT dbo.LotExportDraftLines(RequestId,ExportId,WarehouseId,ExportDetailId,SalesOrderDetailId,ProductId,LotId,LocationId,Quantity,ExpectedBalanceVersion,UnitFactor,ApprovedUnitPrice)
        VALUES(@request,@receipt,@w,@detail,@source,CASE WHEN @case=3 THEN @foreignProduct ELSE @product END,@lot,
            CASE WHEN @case=2 THEN @foreignLocation ELSE @location END,CASE WHEN @case=4 THEN -1 ELSE 1 END,@version,1,123);
        IF @case IN(5,6)
            INSERT dbo.LotExportDrafts(RequestId,ExportId,WarehouseId,SalesOrderId,Revision,ExpectedRevision,EmployeeId,SourceVersion,PolicyVersion,PlannedWarehouseDate,RequestHash,LineCount)
            VALUES(CASE WHEN @case=5 THEN @request ELSE NEWID() END,@receipt,@w,@order,1,0,@e,REPLICATE('A',64),0x0000000000000001,'20261127',REPLICATE('B',64),1);
        SET @phase=2;
        IF @expected<>0 THROW 52973,'Expected schema rejection did not occur.',1;
        IF @case=7 DELETE dbo.ExportDetails WHERE ExportId=@receipt;
        IF NOT EXISTS(SELECT 1 FROM dbo.LotExportDraftLines WHERE RequestId=@request AND ExportDetailId=@detail AND Quantity=1 AND ExpectedBalanceVersion=@version)
            THROW 52974,'Valid snapshot or edit history not preserved.',1;
        ROLLBACK;
    END TRY
    BEGIN CATCH
        SET @actual=ERROR_NUMBER();IF XACT_STATE()<>0 ROLLBACK;
        IF @actual<>@expected OR @phase<>1 THROW;
    END CATCH;
    IF @@TRANCOUNT<>0 OR EXISTS(SELECT 1 FROM dbo.ExportReceipts WHERE ExportCode=@code)
        OR EXISTS(SELECT 1 FROM dbo.LotExportDrafts WHERE RequestId=@request)
        THROW 52975,'Export schema fixture rollback failed.',1;
    PRINT CONCAT('PASS LOT-EXPORT-SCHEMA-0',@case,' expected=',@expected,' actual=',@actual,'; fixture rolled back');
    SET @case+=1;
END;
PRINT 'LOT-EXPORT-SCHEMA-COMPLETE: all 7 storage checks and fixture rollback verified';
