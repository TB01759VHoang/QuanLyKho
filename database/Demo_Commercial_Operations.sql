SET NOCOUNT ON;
IF DB_NAME()<>'QuanLyKho_Integration_Demo' THROW 52810,'Wrong database.',1;
DECLARE @day char(8)=CONVERT(char(8),DATEADD(hour,7,SYSUTCDATETIME()),112),@n bigint,@code varchar(30),@id int,@line int,@adj int,@r uniqueidentifier;
SET @n=NEXT VALUE FOR dbo.Seq_Code_CR;SET @code='TK-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.SalesReturns(ReturnCode,CustomerId,ExportId,WarehouseId,CreatedBy,Status,Reason) VALUES(@code,1,1,1,3,'APPROVED',N'Khách trả một ram giấy do đặt dư.');
SET @id=SCOPE_IDENTITY();SELECT @line=ExportDetailId FROM dbo.ExportDetails WHERE ExportId=1 AND ProductId=1;
INSERT dbo.ReturnDetails(SalesReturnId,ProductId,WarehouseId,LocationId,ExportId,ExportDetailId,Quantity,Condition) VALUES(@id,1,1,1,1,@line,1,'GOOD');
SET @r=NEWID();EXEC dbo.PostStockDocument @r,'SALES_RETURN',@id,2;
SET @n=NEXT VALUE FOR dbo.Seq_Code_SR;SET @code='TN-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.PurchaseReturns(ReturnCode,SupplierId,ImportId,WarehouseId,CreatedBy,Status,Reason) VALUES(@code,1,1,1,3,'APPROVED',N'Đổi hai ram giấy bị móp bao bì.');
SET @id=SCOPE_IDENTITY();SELECT @line=ImportDetailId FROM dbo.ImportDetails WHERE ImportId=1 AND ProductId=1;
INSERT dbo.PurchaseReturnDetails(PurchaseReturnId,ProductId,WarehouseId,LocationId,ImportId,ImportDetailId,Quantity) VALUES(@id,1,1,1,1,@line,2);
SET @r=NEWID();EXEC dbo.PostStockDocument @r,'PURCHASE_RETURN',@id,2;
SET @n=NEXT VALUE FOR dbo.Seq_Code_COUNT;SET @code='KK-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.StockChecks(CheckCode,WarehouseId,Status,CreatedBy) VALUES(@code,1,'APPROVED',3);SET @id=SCOPE_IDENTITY();
INSERT dbo.StockCheckDetails(StockCheckId,ProductId,LocationId,WarehouseId,SystemQuantity,ActualQuantity)
SELECT @id,ProductId,LocationId,WarehouseId,Quantity,Quantity+CASE WHEN ProductId=6 THEN 3 ELSE 0 END FROM dbo.Stock WHERE WarehouseId=1;
SELECT @line=StockCheckDetailId FROM dbo.StockCheckDetails WHERE StockCheckId=@id AND ProductId=6;
SET @n=NEXT VALUE FOR dbo.Seq_Code_ADJ;SET @code='DC-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.StockAdjustments(AdjustmentCode,StockCheckId,WarehouseId,Reason,CreatedBy,Status) VALUES(@code,@id,1,N'Đối chiếu bổ sung ba hộp mực trong kiểm kê đầu kỳ.',2,'APPROVED');SET @adj=SCOPE_IDENTITY();
INSERT dbo.StockAdjustmentDetails(AdjustmentId,StockCheckId,StockCheckDetailId,ProductId,LocationId,WarehouseId,QuantityChange) VALUES(@adj,@id,@line,6,1,1,3);
SET @r=NEWID();EXEC dbo.PostStockDocument @r,'ADJUST',@adj,2;
UPDATE dbo.StockChecks SET Status='CLOSED' WHERE StockCheckId=@id;
SET @n=NEXT VALUE FOR dbo.Seq_Code_COUNT;SET @code='KK-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),@n),6);
INSERT dbo.StockChecks(CheckCode,WarehouseId,Status,CreatedBy) VALUES(@code,2,'COUNTING',4);SET @id=SCOPE_IDENTITY();
INSERT dbo.StockCheckDetails(StockCheckId,ProductId,LocationId,WarehouseId,SystemQuantity) SELECT @id,ProductId,LocationId,WarehouseId,Quantity FROM dbo.Stock WHERE WarehouseId=2;
IF EXISTS(SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId EXCEPT SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.Stock)
 OR EXISTS(SELECT WarehouseId,LocationId,ProductId,Quantity FROM dbo.Stock EXCEPT SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId) THROW 52811,'Ledger mismatch.',1;
DBCC CHECKCONSTRAINTS WITH ALL_CONSTRAINTS;
SELECT 'Commercial demo complete' Result,(SELECT COUNT(*) FROM dbo.Products) Products,(SELECT COUNT(*) FROM dbo.StockPostings) Postings;

