-- Dispatcher/helper tests only. Export provenance is SEEDED, not produced by the export pipeline.
-- Fresh isolated copy through 019; all fixture rows, temporary activation and fault DDL roll back.
SET NOCOUNT ON;SET XACT_ABORT ON;SET IMPLICIT_TRANSACTIONS OFF;
IF @@TRANCOUNT<>0 OR DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]%'
    OR OBJECT_ID('dbo.ApplyLotCustomerReturn','P') IS NULL
    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
    OR OBJECT_ID('tempdb..#StockDelta') IS NOT NULL
    OR OBJECT_ID('dbo.TR_LotCustomerRollbackFault','TR') IS NOT NULL
    THROW 52991,'Fresh isolated copy through 019 and intact activation guard required.',1;
DECLARE @case int=1,@expected int,@actual int,@phase int,@code varchar(30),@lock int,
    @w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
    @customer int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='LOT-CUST'),
    @unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),@g int,@q int,@product int,@a int,@b int,
    @order int,@source int,@export int,@exportDetail int,@otherDetail int,@origin bigint,@exportDraft uniqueidentifier,
    @return int,@goodDetail int,@badDetail int,@posting bigint,@draft uniqueidentifier,@request uniqueidentifier,
    @priorReturn int,@priorDetail int,@priorPosting bigint,@priorDraft uniqueidentifier,@priorQty decimal(18,2),@priorLocation int,
    @good decimal(18,2),@bad decimal(18,2),@goodA decimal(18,2),@goodB decimal(18,2),@badA decimal(18,2),@goodLocation int;
SELECT @g=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1';
SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q';
IF @w IS NULL OR @e IS NULL OR @customer IS NULL OR @unit IS NULL OR @g IS NULL OR @q IS NULL
    THROW 52992,'Synthetic R2 fixture required.',1;
WHILE @case<=18
BEGIN
    SET @expected=CASE WHEN @case IN(1,14,15,16) THEN 0 WHEN @case IN(2,3,7,9) THEN 51907
        WHEN @case IN(4,5,13,17,18) THEN 51908 WHEN @case=6 THEN 51909 WHEN @case=8 THEN 52990
        WHEN @case=10 THEN 51905 WHEN @case=11 THEN 51906 WHEN @case=12 THEN 51910 END;
    SET @phase=0;SET @actual=0;SET @code='LC-'+LEFT(REPLACE(CONVERT(varchar(36),NEWID()),'-',''),12);
    SET @draft=NEWID();SET @exportDraft=NEWID();SET @request=NEWID();SET @priorDraft=NEWID();
    SET @good=CASE WHEN @case=4 THEN 6 WHEN @case=15 THEN .03 ELSE 3 END;
    SET @bad=CASE WHEN @case=15 THEN .01 ELSE 1 END;
    SET @goodA=CASE WHEN @case=4 THEN 6 WHEN @case=15 THEN .02 ELSE 2 END;
    SET @goodB=CASE WHEN @case=4 THEN 0 WHEN @case=15 THEN .01 ELSE 1 END;
    SET @badA=@bad;SET @goodLocation=CASE WHEN @case IN(2,16) THEN @q ELSE @g END;
    SET @priorQty=CASE WHEN @case=13 THEN 5 WHEN @case=14 THEN 3 WHEN @case IN(5,17,18) THEN 1 ELSE 0 END;
    SET @priorLocation=CASE WHEN @case=17 THEN @q ELSE @g END;
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52993,'Cannot lock customer return fixture.',1;
        INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES((SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@unit,@code,N'Rollback-only customer return fixture');SET @product=SCOPE_IDENTITY();
        INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired,TrackingEnabled) VALUES(@product,1,0);
        INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) VALUES(@w,@g,@product,21),(@w,@q,@product,0);
        INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
            VALUES(NEWID(),@w,@product,1,@e,21,0,0,0);
        -- Expired original A must retain its identity on return; no manufactured replacement lot/date.
        INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'A',DATEADD(day,-1,CONVERT(date,SYSUTCDATETIME())),1);SET @a=SCOPE_IDENTITY();
        INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@product,N'B',DATEADD(day,30,CONVERT(date,SYSUTCDATETIME())),1);SET @b=SCOPE_IDENTITY();
        INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,@customer,@w,'APPROVED');SET @order=SCOPE_IDENTITY();
        INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@product,11,100);SET @source=SCOPE_IDENTITY();
        INSERT dbo.ExportReceipts(ExportCode,SalesOrderId,WarehouseId,CustomerId,CreatedBy,Status) VALUES(@code,@order,@w,@customer,@e,'APPROVED');SET @export=SCOPE_IDENTITY();
        INSERT dbo.ExportDetails(ExportId,SalesOrderId,SalesOrderDetailId,WarehouseId,LocationId,ProductId,Quantity) VALUES(@export,@order,@source,@w,@g,@product,10);SET @exportDetail=SCOPE_IDENTITY();
        INSERT dbo.ExportDetails(ExportId,SalesOrderId,SalesOrderDetailId,WarehouseId,LocationId,ProductId,Quantity) VALUES(@export,@order,@source,@w,@g,@product,1);SET @otherDetail=SCOPE_IDENTITY();
        INSERT dbo.StockPostings(RequestId,PostedBy,ExportId) VALUES(NEWID(),@e,@export);SET @origin=SCOPE_IDENTITY();
        INSERT dbo.LotExportDrafts(RequestId,ExportId,WarehouseId,SalesOrderId,Revision,ExpectedRevision,EmployeeId,SourceVersion,PolicyVersion,PlannedWarehouseDate,RequestHash,LineCount)
            VALUES(@exportDraft,@export,@w,@order,1,0,@e,REPLICATE('A',64),0x0000000000000001,CONVERT(date,SYSUTCDATETIME()),REPLICATE('B',64),3);
        INSERT dbo.LotExportDraftLines(RequestId,ExportId,WarehouseId,ExportDetailId,SalesOrderDetailId,ProductId,LotId,LocationId,Quantity,ExpectedBalanceVersion,UnitFactor,ApprovedUnitPrice)
            VALUES(@exportDraft,@export,@w,@exportDetail,@source,@product,@a,@g,6,0x0000000000000001,1,100),
                (@exportDraft,@export,@w,@exportDetail,@source,@product,@b,@g,4,0x0000000000000001,1,100),
                (@exportDraft,@export,@w,@otherDetail,@source,@product,@a,@g,1,0x0000000000000001,1,100);
        INSERT dbo.ExportLotPostings(PostingId,ExportId,WarehouseId,DraftRequestId) VALUES(@origin,@export,@w,@exportDraft);
        INSERT dbo.ExportLotPostingLines(PostingId,ExportId,WarehouseId,ExportDetailId,ProductId,LotId,LocationId,Quantity,SourceBalanceVersion)
            VALUES(@origin,@export,@w,@exportDetail,@product,@a,@g,6,0x0000000000000001),
                (@origin,@export,@w,@exportDetail,@product,@b,@g,4,0x0000000000000001),
                (@origin,@export,@w,@otherDetail,@product,@a,@g,1,0x0000000000000001);
        UPDATE dbo.ExportReceipts SET Status='COMPLETED' WHERE ExportId=@export;
        UPDATE dbo.Stock SET Quantity=10 WHERE WarehouseId=@w AND LocationId=@g AND ProductId=@product;
        INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity) VALUES(@w,@g,@product,@a,4),(@w,@g,@product,@b,6);
        IF @priorQty>0
        BEGIN
            INSERT dbo.SalesReturns(ReturnCode,CustomerId,ExportId,WarehouseId,CreatedBy,Status) VALUES(@code+'-P',@customer,@export,@w,@e,'APPROVED');SET @priorReturn=SCOPE_IDENTITY();
            INSERT dbo.ReturnDetails(SalesReturnId,ProductId,WarehouseId,LocationId,ExportId,ExportDetailId,Quantity,Condition)
                VALUES(@priorReturn,@product,@w,@priorLocation,@export,@exportDetail,@priorQty,'GOOD');SET @priorDetail=SCOPE_IDENTITY();
            INSERT dbo.StockPostings(RequestId,PostedBy,SalesReturnId) VALUES(NEWID(),@e,@priorReturn);SET @priorPosting=SCOPE_IDENTITY();
            UPDATE dbo.Stock SET Quantity=Quantity+@priorQty WHERE WarehouseId=@w AND LocationId=@priorLocation AND ProductId=@product;
            UPDATE dbo.StockLotBalances SET Quantity=Quantity+@priorQty WHERE WarehouseId=@w AND LocationId=@priorLocation AND ProductId=@product AND LotId=@a;
            IF @@ROWCOUNT=0 INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity) VALUES(@w,@priorLocation,@product,@a,@priorQty);
            IF @case<>5 -- case 5: physically balanced old return, but its source-lot provenance is missing
            BEGIN
                INSERT dbo.SalesReturnLotDrafts(RequestId,SalesReturnId,WarehouseId,SourceExportId,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,LineCount)
                    VALUES(@priorDraft,@priorReturn,@w,@export,1,0,@e,REPLICATE('A',64),REPLICATE('B',64),1);
                INSERT dbo.SalesReturnLotDraftLines(RequestId,SalesReturnId,WarehouseId,SourceExportId,ReturnDetailId,ProductId,LotId,SourcePostingId,SourceExportDetailId,LocationId,Condition,Quantity)
                    VALUES(@priorDraft,@priorReturn,@w,@export,@priorDetail,@product,@a,@origin,@exportDetail,@priorLocation,'GOOD',@priorQty);
                INSERT dbo.SalesReturnLotPostings(PostingId,SalesReturnId,WarehouseId,SourceExportId,DraftRequestId) VALUES(@priorPosting,@priorReturn,@w,@export,@priorDraft);
                INSERT dbo.SalesReturnLotPostingLines(PostingId,SalesReturnId,WarehouseId,SourceExportId,ReturnDetailId,ProductId,LotId,SourcePostingId,SourceExportDetailId,LocationId,Condition,Quantity)
                    VALUES(@priorPosting,@priorReturn,@w,@export,@priorDetail,@product,@a,@origin,@exportDetail,@priorLocation,'GOOD',@priorQty);
            END;
        END;
        IF @case=17 UPDATE dbo.ReturnDetails SET Condition='DAMAGED' WHERE ReturnDetailId=@priorDetail;
        IF @case=18 UPDATE dbo.ReturnDetails SET ExportDetailId=@otherDetail WHERE ReturnDetailId=@priorDetail;
        IF @priorQty>0 UPDATE dbo.SalesReturns SET Status='COMPLETED' WHERE SalesReturnId=@priorReturn;
        INSERT dbo.SalesReturns(ReturnCode,CustomerId,ExportId,WarehouseId,CreatedBy,Status) VALUES(@code,@customer,@export,@w,@e,'APPROVED');SET @return=SCOPE_IDENTITY();
        INSERT dbo.ReturnDetails(SalesReturnId,ProductId,WarehouseId,LocationId,ExportId,ExportDetailId,Quantity,Condition)
            VALUES(@return,@product,@w,@goodLocation,@export,@exportDetail,@good,'GOOD');SET @goodDetail=SCOPE_IDENTITY();
        INSERT dbo.ReturnDetails(SalesReturnId,ProductId,WarehouseId,LocationId,ExportId,ExportDetailId,Quantity,Condition)
            VALUES(@return,@product,@w,@q,@export,@exportDetail,@bad,'DAMAGED');SET @badDetail=SCOPE_IDENTITY();
        INSERT dbo.SalesReturnLotDrafts(RequestId,SalesReturnId,WarehouseId,SourceExportId,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,LineCount)
            VALUES(@draft,@return,@w,@export,1,0,@e,REPLICATE('A',64),REPLICATE('B',64),CASE WHEN @goodB=0 THEN 2 ELSE 3 END);
        INSERT dbo.SalesReturnLotDraftLines(RequestId,SalesReturnId,WarehouseId,SourceExportId,ReturnDetailId,ProductId,LotId,SourcePostingId,SourceExportDetailId,LocationId,Condition,Quantity)
            VALUES(@draft,@return,@w,@export,@goodDetail,@product,@a,@origin,@exportDetail,@goodLocation,'GOOD',@goodA),
                (@draft,@return,@w,@export,@badDetail,@product,@a,@origin,@exportDetail,@q,'DAMAGED',@badA);
        IF @goodB>0 INSERT dbo.SalesReturnLotDraftLines(RequestId,SalesReturnId,WarehouseId,SourceExportId,ReturnDetailId,ProductId,LotId,SourcePostingId,SourceExportDetailId,LocationId,Condition,Quantity)
            VALUES(@draft,@return,@w,@export,@goodDetail,@product,@b,@origin,@exportDetail,@goodLocation,'GOOD',@goodB);
        IF @case=2 UPDATE dbo.ReturnDetails SET Condition='DAMAGED' WHERE ReturnDetailId=@goodDetail; -- Q destination remains valid: only condition snapshot changed
        IF @case=3
        BEGIN
            UPDATE dbo.ReturnDetails SET LocationId=@g WHERE ReturnDetailId=@badDetail;
            UPDATE dbo.SalesReturnLotDraftLines SET LocationId=@g WHERE RequestId=@draft AND ReturnDetailId=@badDetail;
        END;
        IF @case=6 UPDATE dbo.StockLotBalances SET Quantity=Quantity+.01 WHERE ProductId=@product AND LotId=@a;
        IF @case=7 UPDATE dbo.SalesReturnLotDraftLines SET Quantity=Quantity+.01 WHERE RequestId=@draft AND ReturnDetailId=@badDetail;
        IF @case=9 UPDATE dbo.SalesReturnLotDraftLines SET SourceExportDetailId=@otherDetail WHERE RequestId=@draft AND ReturnDetailId=@goodDetail AND LotId=@a;
        IF @case=11
        BEGIN
            DELETE dbo.SalesReturnLotDraftLines WHERE RequestId=@draft;DELETE dbo.SalesReturnLotDrafts WHERE RequestId=@draft;
        END;
        ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
        UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
        INSERT dbo.StockPostings(RequestId,PostedBy,SalesReturnId) VALUES(@request,@e,@return);SET @posting=SCOPE_IDENTITY();
        SELECT h.WarehouseId,h.LocationId,h.ProductId,
            CONVERT(decimal(28,2),SUM(CASE WHEN h.QuantityChange<0 THEN -h.QuantityChange ELSE 0 END)) AS OutQty,
            CONVERT(decimal(28,2),SUM(CASE WHEN h.QuantityChange>0 THEN h.QuantityChange ELSE 0 END)) AS InQty
        INTO #StockDelta FROM dbo.StockHistory h WHERE PostingId=@posting GROUP BY h.WarehouseId,h.LocationId,h.ProductId;
        IF @case=12 UPDATE #StockDelta SET InQty=InQty-1 WHERE LocationId=@g;
        UPDATE s SET Quantity=s.Quantity-d.OutQty+d.InQty FROM dbo.Stock s JOIN #StockDelta d
            ON d.WarehouseId=s.WarehouseId AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId;
        IF @case=8 EXEC(N'CREATE TRIGGER dbo.TR_LotCustomerRollbackFault ON dbo.SalesReturnLotPostingLines AFTER INSERT AS THROW 52990,''Injected failure after customer return ledger insert.'',1;');
        SET @phase=1;
        EXEC dbo.ApplyLotStockPosting @posting,'SALES_RETURN',@return,NULL;
        IF @case=10 EXEC dbo.ApplyLotStockPosting @posting,'SALES_RETURN',@return,NULL; -- helper guards duplicate; full request replay belongs to PostStockDocument
        SET @phase=2;
        IF @expected<>0 THROW 52994,'Expected customer return rejection did not occur.',1;
        IF (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product)<>10+@priorQty+@good+@bad
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.Stock WHERE ProductId=@product)<>10+@priorQty+@good+@bad
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product AND LocationId=@q)<>@bad+CASE WHEN @goodLocation=@q THEN @good ELSE 0 END
            OR (SELECT ISNULL(SUM(Quantity),-1) FROM dbo.StockLotBalances WHERE ProductId=@product AND LotId=@a)<>4+@priorQty+@goodA+@badA
            OR (SELECT ISNULL(SUM(QuantityChange),-1) FROM dbo.LotStockHistory WHERE PostingId=@posting)<>@good+@bad
            OR (SELECT COUNT(*) FROM dbo.InventoryLots WHERE ProductId=@product)<>2
            OR (SELECT COUNT(*) FROM dbo.SalesReturnLotPostingLines WHERE PostingId=@posting AND Condition='DAMAGED')<>1
            THROW 52995,'Returned original lot, condition, quarantine, aggregate or history mismatch.',1;
        DROP TABLE #StockDelta;
        ROLLBACK;
    END TRY
    BEGIN CATCH
        SET @actual=ERROR_NUMBER();IF XACT_STATE()<>0 ROLLBACK;
        IF @actual<>@expected OR @phase<>1 THROW;
    END CATCH;
    IF OBJECT_ID('tempdb..#StockDelta') IS NOT NULL DROP TABLE #StockDelta;
    IF @@TRANCOUNT<>0 OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode=@code)
        OR EXISTS(SELECT 1 FROM dbo.StockPostings WHERE RequestId=@request)
        OR EXISTS(SELECT 1 FROM dbo.SalesReturnLotDrafts WHERE RequestId IN(@draft,@priorDraft))
        OR OBJECT_ID('dbo.TR_LotCustomerRollbackFault','TR') IS NOT NULL
        OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
        OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
        THROW 52996,'Customer return fixture or activation guard not fully rolled back.',1;
    PRINT CONCAT('PASS LOT-CUSTOMER-POST-SQL-',RIGHT('00'+CONVERT(varchar(2),@case),2),' expected=',@expected,' actual=',@actual,'; fixture rolled back');
    SET @case+=1;
END;
PRINT 'LOT-CUSTOMER-POST-COMPLETE: all 18 dispatcher/helper checks and rollback verified';
