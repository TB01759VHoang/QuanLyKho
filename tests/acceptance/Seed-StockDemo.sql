-- Optional fixture for the two-warehouse, 13-product preview after Seed-DashboardDemo.sql.
-- sqlcmd -S .\SQLEXPRESS -E -C -b -I -f 65001 -d <marked QA database> -i tests/acceptance/Seed-StockDemo.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF NOT EXISTS (SELECT 1 FROM sys.extended_properties WHERE class=0 AND name=N'QLK.UpgradeRun'
    AND DB_NAME()=N'QuanLyKho_Integration_Upgrade_'+CONVERT(nvarchar(32),value))
    THROW 55410,'Requires a marked upgrade QA database.',1;

DECLARE @lock int, @receipts nvarchar(1000), @day char(8)=CONVERT(char(8),DATEADD(hour,7,SYSUTCDATETIME()),112),
        @wh int, @vendor int, @employee int, @po int, @receipt int, @inspection int, @code varchar(30), @request uniqueidentifier;
EXEC @lock=sys.sp_getapplock @Resource=N'QLK.StockDemoV1',@LockMode='Exclusive',@LockOwner='Session',@LockTimeout=5000;
IF @lock<0 THROW 55411,'Stock demo is already running.',1;
SELECT @receipts=CONVERT(nvarchar(1000),value) FROM sys.extended_properties WHERE class=0 AND name=N'QLK.StockDemoV1';
IF @receipts=N'complete'
BEGIN
    PRINT 'Stock demo already complete. No changes.';
    EXEC sys.sp_releaseapplock @Resource=N'QLK.StockDemoV1',@LockOwner='Session';
    RETURN;
END;

IF @receipts IS NULL
BEGIN
    BEGIN TRANSACTION;
    IF (SELECT COUNT(*) FROM dbo.Products WITH(UPDLOCK,HOLDLOCK))<>13
       OR (SELECT COUNT(*) FROM dbo.Products WHERE IsActive=1 AND ProductId BETWEEN 1 AND 13
            AND ProductCode=CONCAT('SP-',RIGHT('000000'+CONVERT(varchar(8),ProductId),6)))<>13
       OR (SELECT COUNT(*) FROM dbo.WarehouseLocations WHERE IsActive=1 AND IsQuarantine=0
            AND ((LocationId IN(1,2) AND WarehouseId=1) OR (LocationId=4 AND WarehouseId=2)))<>3
       OR EXISTS(SELECT 1 FROM dbo.WarehouseSupplyRules WITH(UPDLOCK,HOLDLOCK))
       OR NOT EXISTS(SELECT 1 FROM dbo.Users WHERE UserName='manager' AND UserId=2)
       OR (SELECT COUNT(*) FROM dbo.Users WHERE (UserName='operator' AND EmployeeId=3)
               OR (UserName='operator-b' AND EmployeeId=4))<>2
       THROW 55412,'Unexpected preview data or thresholds already configured.',1;

    DECLARE @new table (Sku int PRIMARY KEY, Name nvarchar(120), CategoryId int, UnitId int, Price int, Details nvarchar(200));
    INSERT @new VALUES
    (14,N'Giấy in A3 80gsm',1,5,188000,N'500 tờ mỗi ram, dùng in sơ đồ và bản vẽ.'),
    (15,N'Bút lông bảng xanh đầu tròn',2,21,16000,N'Nét 2 mm, lau khô trên bảng trắng.'),
    (16,N'Ghim bấm số 10',3,2,6500,N'Hộp 1.000 kim cho máy bấm văn phòng cỡ nhỏ.'),
    (17,N'Khay tài liệu 3 tầng A4',4,17,145000,N'Bộ ba khay nhựa xếp chồng, kèm trụ đỡ.'),
    (18,N'Keo dán giấy 50 mL',3,9,9500,N'Chai keo nước có đầu lăn, dùng dán giấy.'),
    (19,N'Giấy in nhiệt K80 × 45 mm',1,6,15500,N'Cuộn khổ 80 mm cho máy in hóa đơn tại quầy.'),
    (20,N'Túi zip trong 15 × 20 cm',4,12,39500,N'Gói 100 túi khóa kéo dùng đóng gói hàng nhỏ.');
    -- Match new records by name so gaps in identity or code sequences are harmless.
    INSERT dbo.Products(ProductCode,ProductName,CategoryId,UnitId,ListPrice,Description,MinStock,OriginType,CountryOfOrigin)
    SELECT 'SP-'+RIGHT('000000'+CONVERT(varchar(20),NEXT VALUE FOR dbo.Seq_Code_PRODUCT OVER(ORDER BY Sku)),6),
           Name,CategoryId,UnitId,Price,Details,0,'DOMESTIC',N'Việt Nam' FROM @new;
    DECLARE @sku table(Sku int PRIMARY KEY, ProductId int UNIQUE);
    INSERT @sku SELECT COALESCE(n.Sku,p.ProductId),p.ProductId FROM dbo.Products p LEFT JOIN @new n ON n.Name=p.ProductName;

    -- A second supplier sells single toner cartridges. Keep the existing bulk offer.
    INSERT dbo.ProductSuppliers(ProductId,SupplierId,SupplierProductCode,PurchasePrice,MinOrderQuantity,OrderMultiple,LeadTimeDays,ValidFrom,IsActive)
    SELECT s.ProductId,v.SupplierId,CONCAT('VP-',p.ProductCode),v.Cost,v.Pack,v.Pack,v.Days,CONVERT(date,@day,112),1
    FROM (VALUES (6,1,295000,1,2),(13,1,7000,5,2),(14,2,139000,5,3),(15,1,9800,10,2),
                 (16,1,4000,10,2),(17,3,98000,1,4),(18,1,6000,5,2),(19,2,10200,10,3),(20,3,26500,5,4))
         v(Sku,SupplierId,Cost,Pack,Days) JOIN @sku s ON s.Sku=v.Sku JOIN dbo.Products p ON p.ProductId=s.ProductId;

    -- Each warehouse has its own desired on-hand quantity, safety, min, replenishment target and max.
    DECLARE @plan table(Sku int PRIMARY KEY, HQty int, HSafe int, HMin int, HTarget int, HMax int,
                                            DQty int, DSafe int, DMin int, DTarget int, DMax int);
    INSERT @plan VALUES
    ( 1,  28,15,50,130,200,   30,10,35, 80,120),
    ( 2, 238,20,50,180,300,   30, 8,20, 60,100),
    ( 3, 212,35,80,190,280,   76,12,30, 80,140),
    ( 4, 194, 5,10,120,220,   25, 4,10, 36, 60),
    ( 5, 236,40,90,210,320,   84,15,35, 90,150),
    ( 6,   1, 5,20, 28, 40,    9, 2, 5, 12, 18),
    ( 7, 207,12,30, 90,150,   36, 6,15, 35, 55),
    ( 8, 225,30,70,180,260,   92,10,25, 70,110),
    ( 9, 254,30,65,170,240,   68,12,30, 75,110),
    (10, 218,40,85,200,300,   54,20,45,100,160),
    (11, 243,35,75,200,320,  136,15,35, 90,120),
    (12, 216,25,60,160,240,   47,12,25, 65,100),
    (13,  65,10,25, 70,120,   20, 5,12, 30, 50),
    (14,  20,10,25, 60, 90,   15, 5,10, 25, 40),
    (15, 140,30,60,150,220,   10,15,30, 70,100),
    (16, 180,40,80,200,300,   60,15,35, 90,130),
    (17,  24, 4,10, 25, 36,    7, 3, 8, 14, 22),
    (18,  45,10,25, 60,100,   25, 5,10, 30, 50),
    (19, 310,60,120,300,450, 160,30,75,180,260),
    (20,  85,15,35,100,150,   40,10,20, 55, 85);

    SELECT t.WarehouseId,s.ProductId,t.Qty,t.Safety,t.Minimum,t.Target,t.Maximum,
           CASE WHEN t.WarehouseId=1 AND s.Sku=6 THEN 1 WHEN s.Sku IN(6,9,12,14,19) THEN 2
                WHEN s.Sku IN(5,10,11,17,20) THEN 3 ELSE 1 END SupplierId,
           CASE WHEN t.WarehouseId=2 THEN 4 WHEN s.Sku IN(5,7,8,10,12,13,16,17,18,20) THEN 2 ELSE 1 END LocationId
    INTO #rules FROM @plan r JOIN @sku s ON s.Sku=r.Sku
    CROSS APPLY (VALUES(1,HQty,HSafe,HMin,HTarget,HMax),(2,DQty,DSafe,DMin,DTarget,DMax))
         t(WarehouseId,Qty,Safety,Minimum,Target,Maximum);

    INSERT dbo.SourcingActions(WarehouseId,ProductId,Kind,Actor,Reason,Minimum,Target,Enabled,PreviousMinimum,PreviousTarget,
                               PreviousEnabled,Accepted,DecidedAt,DecidedBy,Safety,Maximum,PreviousSafety,PreviousMaximum)
    SELECT r.WarehouseId,r.ProductId,'RULE',2,N'Thiết lập ngưỡng mẫu theo nhu cầu từng kho',r.Minimum,r.Target,1,
           w.Minimum,w.Target,w.Enabled,1,SYSUTCDATETIME(),2,r.Safety,r.Maximum,0,NULL
    FROM #rules r JOIN dbo.WarehouseSupply w ON w.ProductId=r.ProductId AND w.WarehouseId=r.WarehouseId;
    IF @@ROWCOUNT<>40 THROW 55413,'Incomplete warehouse coverage.',1;
    UPDATE p SET MinStock=r.Minimum FROM dbo.Products p JOIN #rules r ON r.ProductId=p.ProductId
    WHERE r.WarehouseId=1 AND p.MinStock=0;
    INSERT dbo.WarehouseSupplyRules(WarehouseId,ProductId,Minimum,Target,Enabled,UpdatedBy,Safety,Maximum)
    SELECT WarehouseId,ProductId,Minimum,Target,1,2,Safety,Maximum FROM #rules;

    SELECT r.WarehouseId,r.ProductId,r.SupplierId,r.LocationId,r.Qty-b.Eligible Qty,
           v.PurchasePrice,v.MinOrderQuantity,v.OrderMultiple
    INTO #incoming FROM #rules r JOIN dbo.StockBands b ON b.WarehouseId=r.WarehouseId AND b.ProductId=r.ProductId
    LEFT JOIN dbo.ProductSuppliers v ON v.ProductId=r.ProductId AND v.SupplierId=r.SupplierId AND v.IsActive=1
    WHERE r.Qty>b.Eligible;
    IF EXISTS(SELECT 1 FROM #incoming WHERE PurchasePrice IS NULL OR Qty<MinOrderQuantity OR Qty%OrderMultiple<>0)
       OR EXISTS(SELECT 1 FROM #incoming i JOIN dbo.StockCheckDetails d ON d.WarehouseId=i.WarehouseId
          AND d.LocationId=i.LocationId AND d.ProductId=i.ProductId JOIN dbo.StockChecks c ON c.StockCheckId=d.StockCheckId
          WHERE c.Status='COUNTING')
       THROW 55414,'Check supplier terms or open count lines before loading.',1;

    -- Save the exact receipt IDs in the same transaction. Posting owns its transaction,
    -- so an interrupted run can resume without recreating orders or topping stock up again.
    DECLARE deliveries CURSOR LOCAL FAST_FORWARD FOR
        SELECT DISTINCT WarehouseId,SupplierId FROM #incoming ORDER BY WarehouseId,SupplierId;
    OPEN deliveries;
    FETCH NEXT FROM deliveries INTO @wh,@vendor;
    WHILE @@FETCH_STATUS=0
    BEGIN
        SET @employee=CASE @wh WHEN 1 THEN 3 ELSE 4 END;
        SET @code='DM-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),NEXT VALUE FOR dbo.Seq_Code_PO),6);
        INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES(@code,@vendor,@wh,'APPROVED');
        SET @po=SCOPE_IDENTITY();
        INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice)
        SELECT @po,ProductId,Qty,PurchasePrice FROM #incoming WHERE WarehouseId=@wh AND SupplierId=@vendor;
        SET @code='PN-'+@day+'-'+RIGHT('000000'+CONVERT(varchar(20),NEXT VALUE FOR dbo.Seq_Code_IN),6);
        INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status)
        VALUES(@code,@po,@wh,@vendor,@employee,'CHECKING');
        SET @receipt=SCOPE_IDENTITY();
        INSERT dbo.ImportDetails(ImportId,ProductId,PurchaseOrderId,OrderDetailId,LocationId,WarehouseId,Quantity,UnitCost)
        SELECT @receipt,d.ProductId,@po,d.OrderDetailId,i.LocationId,@wh,d.Quantity,d.UnitPrice
        FROM dbo.PurchaseOrderDetails d JOIN #incoming i ON i.ProductId=d.ProductId AND i.WarehouseId=@wh
        WHERE d.PurchaseOrderId=@po;
        INSERT dbo.ImportChecks(ImportId,CheckedBy,Result,Note)
        VALUES(@receipt,@employee,'PASS',N'Đã đối chiếu đủ số lượng, bao bì nguyên vẹn. Đợt nhập mẫu bổ sung văn phòng phẩm.');
        SET @inspection=SCOPE_IDENTITY();
        INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity)
        SELECT @inspection,@receipt,ImportDetailId,Quantity,0 FROM dbo.ImportDetails WHERE ImportId=@receipt;
        SET @receipts=CONCAT_WS(',',@receipts,@receipt);
        FETCH NEXT FROM deliveries INTO @wh,@vendor;
    END;
    CLOSE deliveries;
    DEALLOCATE deliveries;
    IF @receipts IS NULL THROW 55415,'No incoming stock.',1;
    EXEC sys.sp_addextendedproperty @name=N'QLK.StockDemoV1',@value=@receipts;
    COMMIT;
END;

DECLARE pending CURSOR LOCAL FAST_FORWARD FOR
    SELECT i.ImportId,i.CreatedBy FROM dbo.ImportReceipts i
    JOIN STRING_SPLIT(@receipts,',') ids ON i.ImportId=CONVERT(int,ids.value)
    WHERE i.Status='CHECKING' ORDER BY i.ImportId;
OPEN pending;
FETCH NEXT FROM pending INTO @receipt,@employee;
WHILE @@FETCH_STATUS=0
BEGIN
    SET @request=NEWID();
    EXEC dbo.PostStockDocument @request,'IMPORT',@receipt,@employee;
    FETCH NEXT FROM pending INTO @receipt,@employee;
END;
CLOSE pending;
DEALLOCATE pending;

IF EXISTS(SELECT 1 FROM STRING_SPLIT(@receipts,',') ids LEFT JOIN dbo.ImportReceipts i ON i.ImportId=CONVERT(int,ids.value)
          LEFT JOIN dbo.StockPostings p ON p.ImportId=i.ImportId WHERE p.PostingId IS NULL OR i.Status<>'COMPLETED')
    THROW 55416,'Unposted receipt.',1;
IF (SELECT COUNT(*) FROM dbo.StockBands WHERE Eligible>0 AND Safety>0 AND Safety<Minimum AND Minimum<Target AND Target<Maximum)<>40
    THROW 55417,'Check stock and thresholds.',1;
IF EXISTS(SELECT 1 FROM dbo.Stock s FULL JOIN
    (SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) Qty FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId) h
    ON s.WarehouseId=h.WarehouseId AND s.LocationId=h.LocationId AND s.ProductId=h.ProductId
    WHERE COALESCE(s.Quantity,0)<>COALESCE(h.Qty,0))
    THROW 55418,'Stock does not reconcile with posting history.',1;
EXEC sys.sp_updateextendedproperty @name=N'QLK.StockDemoV1',@value=N'complete';
EXEC sys.sp_releaseapplock @Resource=N'QLK.StockDemoV1',@LockOwner='Session';
SELECT WarehouseId,Band,COUNT(*) Products FROM dbo.StockBands GROUP BY WarehouseId,Band ORDER BY WarehouseId,Band;
