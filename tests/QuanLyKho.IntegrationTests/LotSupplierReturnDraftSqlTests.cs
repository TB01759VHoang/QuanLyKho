using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

/// <summary>Retains committed synthetic evidence in a dedicated disposable copy; restores the activation CHECK in finally.</summary>
internal static class LotSupplierReturnDraftSqlTests
{
    internal static async Task SeedHttpCopyAsync(string connection)
    {
        if(new SqlConnectionStringBuilder(connection).InitialCatalog!="QuanLyKho_Integration_Lots_SupplierDraft_Http_20261202_Run02")
            throw new InvalidOperationException("Fresh HTTP fixture requires the exact new Run02 copy.");
        var f=await SeedAsync(connection,"SDA-HTTP-"+Guid.NewGuid().ToString("N")[..8]);
        await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var command=sql.CreateCommand();
        command.Parameters.AddWithValue("@product",f.ProductId);
        command.CommandText="""
            SET XACT_ABORT ON;BEGIN TRANSACTION;
            UPDATE dbo.ProductLotSettings SET TrackingEnabled=0 WHERE ProductId=@product;
            ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
            COMMIT;
            """;
        await command.ExecuteNonQueryAsync();
        Console.WriteLine("HTTP-SUPPLIER-FIXTURE-READY no deliberately corrupt legacy return was inserted");
    }
    private sealed record Fixture(int ProductId,int ReturnId,int DetailId,int EmployeeId,int WarehouseId,int LocationId,int ImportId,int ImportDetailId,long OriginPostingId,int LotA,int LotB,int SalesLineId);

    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog
            .StartsWith("QuanLyKho_Integration_Lots_SupplierDraft_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh dedicated QuanLyKho_Integration_Lots_SupplierDraft_* copy with R2 and migrations through 020. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);
        string code="SDA-"+Guid.NewGuid().ToString("N")[..12];
        int passed=0;bool restoreRequired=false,restored=false,testsPassed=false;
        void Assert(bool value){if(!value)throw new Exception("Supplier draft SQL assertion failed.");}
        void Pass(string name){Console.WriteLine($"PASS LOT-SUPPLIER-DRAFT-SQL-{++passed:D2} {name}");}
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.PurchaseReturnLotDraftLines','U') IS NOT NULL
                    AND OBJECT_ID('dbo.ApplyLotSupplierReturn','P') IS NOT NULL
                    AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'SDA-%')
                    AND NOT EXISTS(SELECT 1 FROM dbo.WarehouseLotPolicies policy JOIN dbo.Warehouses w ON w.WarehouseId=policy.WarehouseId WHERE w.WarehouseCode='QA-A')
                    THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh R2 copy through 020, no prior SDA fixture, no QA-A lot policy and intact activation guard required. Inspect state; do not replay a prior run.");
            restoreRequired=true;
            var f=await SeedAsync(connection,code);
            Console.WriteLine($"Supplier draft fixture retained: {code}; ProductId={f.ProductId}; ReturnId={f.ReturnId}. TEST DATABASE ONLY.");
            var user=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,Access.InvariantId(f.EmployeeId))],"sql-test"));
            async Task<LotSupplierReturnDraftPreview> Preview(ClaimsPrincipal? principal=null)
            {
                await using var context=new WarehouseDbContext(options);
                return await new LotSupplierReturnDraftService(context).PreviewAsync(principal??user,f.ReturnId,default);
            }
            SupplierReturnLotInput[] Input(LotSupplierReturnDraftPreview p,int? lot=null)=>[new(f.DetailId,f.OriginPostingId,lot??f.LotA,1,
                p.Balances.Single(row=>row.Lot.LotId==(lot??f.LotA)&&row.Lot.LocationId==f.LocationId).BalanceVersion)];
            async Task<LotSupplierReturnDraftResult> Save(Guid request,LotSupplierReturnDraftPreview p,SupplierReturnLotInput[]? input=null,
                int? revision=null,string? source=null,string? policy=null,DateOnly? date=null,ClaimsPrincipal? principal=null)
            {
                await using var context=new WarehouseDbContext(options);
                return await new LotSupplierReturnDraftService(context).SaveAsync(principal??user,request,f.ReturnId,revision??p.Revision,
                    source??p.SourceVersion,policy??p.PolicyVersion,date??p.WarehouseDate,input??Input(p),default);
            }
            async Task Reject(string expected,Guid request,Func<Task> action)
            {
                try{await action();}catch(SupplierReturnLotValidationException error)when(error.Code==expected)
                {
                    Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.PurchaseReturnLotDrafts WHERE RequestId={request}) THEN 1 ELSE 0 END) AS Value").SingleAsync());return;
                }
                throw new Exception("Expected supplier draft rejection "+expected);
            }
            async Task<string> Stock()=>await db.Database.SqlQuery<string>($"""
                SELECT (SELECT WarehouseId,LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId FOR JSON PATH)
                    +(SELECT WarehouseId,LocationId,ProductId,LotId,Quantity FROM dbo.StockLotBalances WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId,LotId FOR JSON PATH)
                    +(SELECT p.PostingId,p.RequestId FROM dbo.StockPostings p WHERE p.ImportId={f.ImportId}
                        OR EXISTS(SELECT 1 FROM dbo.PurchaseReturns r WHERE r.PurchaseReturnId=p.PurchaseReturnId AND r.ImportId={f.ImportId}) ORDER BY p.PostingId FOR JSON PATH)
                    +(SELECT SalesOrderDetailId,Held,Cancelled FROM dbo.SalesReservations WHERE SalesOrderDetailId={f.SalesLineId} FOR JSON PATH) AS Value
                """).SingleAsync();
            string before=await Stock();
            var preview=await Preview();
            Assert(preview.Revision==0&&preview.Sources.Single().Quantity==1&&preview.Receipts.Single().BadQuantity==2
                &&preview.Origins.Count==2&&preview.ProtectedHeld[f.ProductId]==8
                &&preview.Balances.Where(row=>row.Lot.IsVerified).All(row=>row.ReceivedAt is not null&&row.HasKnownAge));
            Pass("preview-loads-real-source-quality-age-holds-and-versions");
            Guid first=Guid.NewGuid();var initial=preview;
            var result=await Save(first,initial);Assert(result.Revision==1&&!result.AlreadySaved);
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.PurchaseReturnLotDraftLines WHERE RequestId={first} AND LotId={f.LotA} AND SourcePostingId={f.OriginPostingId} AND Quantity=1 AND FromRejected=1").SingleAsync()==1);
            Pass("save-persists-original-rejected-lot-and-revision");
            result=await Save(first,initial);Assert(result.AlreadySaved&&result.Revision==1);
            Pass("same-request-replays-immutable-saved-revision");
            try{await Save(first,initial,Input(initial,f.LotB));throw new Exception("Changed reuse accepted.");}
            catch(SupplierReturnLotValidationException error)when(error.Code=="REQUEST_REUSE"){}
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.PurchaseReturnLotDraftLines WHERE RequestId={first} AND LotId={f.LotA}").SingleAsync()==1);
            Pass("changed-intent-cannot-reuse-request-or-overwrite-old-lines");
            Guid request=Guid.NewGuid();await Reject("STALE_REVISION",request,async()=>{await Save(request,initial);});
            Pass("stale-revision-creates-no-draft-header");
            var foreign=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(f.EmployeeId)),
                new(Access.PermissionClaim,Access.WarehouseRead),new(Access.PermissionClaim,Access.ReturnWrite),new(Access.WarehouseClaim,"0")],"sql-test"));
            request=Guid.NewGuid();
            try{await Save(request,initial,principal:foreign);throw new Exception("Foreign warehouse accepted.");}catch(UnauthorizedAccessException){}
            Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.PurchaseReturnLotDrafts WHERE RequestId={request}) THEN 1 ELSE 0 END) AS Value").SingleAsync());
            Pass("current-warehouse-authorization-is-checked-on-database-path");
            preview=await Preview();await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.PurchaseReturnDetails SET Quantity=2 WHERE PurchaseReturnDetailId={f.DetailId}");
            request=Guid.NewGuid();await Reject("STALE_SOURCE",request,async()=>{await Save(request,preview);});
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.PurchaseReturnDetails SET Quantity=1 WHERE PurchaseReturnDetailId={f.DetailId}");
            Pass("changed-native-return-source-invalidates-new-save");
            preview=await Preview();await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET PolicyEvidence=N'SYNTHETIC supplier draft policy changed' WHERE WarehouseId={f.WarehouseId}");
            request=Guid.NewGuid();await Reject("STALE_POLICY",request,async()=>{await Save(request,preview);});
            Pass("changed-policy-version-invalidates-new-save");
            preview=await Preview();request=Guid.NewGuid();await Reject("STALE_DAY",request,async()=>{await Save(request,preview,date:preview.WarehouseDate.AddDays(-1));});
            Pass("old-warehouse-day-invalidates-new-save");
            preview=await Preview();var stale=Input(preview);
            // Explicit fixture fault: quantities remain identical, but SQL generates a new rowversion.
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockLotBalances SET Quantity=Quantity WHERE WarehouseId={f.WarehouseId} AND LocationId={f.LocationId} AND ProductId={f.ProductId} AND LotId={f.LotA}");
            request=Guid.NewGuid();await Reject("STALE_BALANCE",request,async()=>{await Save(request,preview,stale);});
            Pass("changed-rowversion-rejected-even-when-quantity-is-unchanged");
            preview=await Preview();var raceSnapshot=preview;var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<string> Race()
            {
                await gate.Task;
                try{var saved=await Save(Guid.NewGuid(),raceSnapshot);Assert(saved.Revision==2&&!saved.AlreadySaved);return "saved";}
                catch(SupplierReturnLotValidationException error)when(error.Code=="STALE_REVISION"){return "stale";}
            }
            var one=Race();var two=Race();gate.SetResult();var race=await Task.WhenAll(one,two);
            Assert(race.Count(row=>row=="saved")==1&&race.Count(row=>row=="stale")==1);
            Pass("two-contexts-same-revision-save-exactly-one-new-draft");
            Assert(before==await Stock());
            Pass("drafts-do-not-change-physical-quantities-postings-or-reservations");
            // A synthetic posted legacy return changes stock deliberately; it must block later preparation.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SET XACT_ABORT ON;BEGIN TRY
                    BEGIN TRANSACTION;DECLARE @lock int,@r int;
                    EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                    IF @lock<0 THROW 53015,'Cannot lock legacy supplier fixture.',1;
                    INSERT dbo.PurchaseReturns(ReturnCode,SupplierId,ImportId,WarehouseId,CreatedBy,Status)
                        SELECT {code+"-OLD"},SupplierId,ImportId,WarehouseId,{f.EmployeeId},'APPROVED' FROM dbo.ImportReceipts WHERE ImportId={f.ImportId};SET @r=SCOPE_IDENTITY();
                    INSERT dbo.PurchaseReturnDetails(PurchaseReturnId,ProductId,WarehouseId,LocationId,ImportId,ImportDetailId,Quantity)
                        VALUES(@r,{f.ProductId},{f.WarehouseId},{f.LocationId},{f.ImportId},{f.ImportDetailId},1);
                    INSERT dbo.StockPostings(RequestId,PostedBy,PurchaseReturnId) VALUES(NEWID(),{f.EmployeeId},@r);
                    UPDATE dbo.Stock SET Quantity=Quantity-1 WHERE WarehouseId={f.WarehouseId} AND LocationId={f.LocationId} AND ProductId={f.ProductId};
                    UPDATE dbo.StockLotBalances SET Quantity=Quantity-1 WHERE WarehouseId={f.WarehouseId} AND LocationId={f.LocationId} AND ProductId={f.ProductId} AND LotId={f.LotB};
                    UPDATE dbo.PurchaseReturns SET Status='COMPLETED' WHERE PurchaseReturnId=@r;
                    COMMIT;
                END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                """);
            try{await Preview();throw new Exception("Legacy source accepted.");}catch(SupplierReturnLotValidationException error)when(error.Code=="LEGACY_ORIGIN"){}
            Pass("posted-legacy-return-without-lot-provenance-blocks-preparation");
            Assert(passed==13);testsPassed=true;
        }
        catch(Exception error){Console.Error.WriteLine("Supplier draft SQL suite failed: "+error);}
        finally
        {
            if(restoreRequired)
            {
                try
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        SET XACT_ABORT ON;BEGIN TRY
                            BEGIN TRANSACTION;DECLARE @lock int;
                            EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                            IF @lock<0 THROW 53016,'Cannot lock activation guard restoration.',1;
                            UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode={code};
                            IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53017,'Another active test SKU exists; do not alter its state.',1;
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                                ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                                AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                                THROW 53018,'Activation guard was not restored/trusted; inspect this dedicated copy.',1;
                            COMMIT;
                        END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                        """);
                    restored=true;
                }
                catch(Exception error){Console.Error.WriteLine("ACTIVATION RESTORATION NOT VERIFIED: "+error.Message);}
            }
        }
        if(!testsPassed||!restored){Console.Error.WriteLine("Suite incomplete. Preserve evidence and inspect the dedicated copy before any retry.");return 1;}
        Pass("owned-test-SKU-disabled-and-trusted-activation-CHECK-restored");
        Console.WriteLine($"LOT-SUPPLIER-DRAFT-COMPLETE: {passed}/14 SQL adapter checks. Synthetic fixtures retained; no HTTP/UI or full PostStockDocument acceptance claims.");
        return 0;
    }

    private static async Task<Fixture> SeedAsync(string connection,string code)
    {
        await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var command=sql.CreateCommand();
        command.CommandTimeout=90;command.Parameters.AddWithValue("@code",code);
        command.CommandText="""
            SET NOCOUNT ON;SET XACT_ABORT ON;
            BEGIN TRY
                BEGIN TRANSACTION;DECLARE @lock int,@w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
                    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER' AND IsActive=1),
                    @supplier int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='LOT-SUP'),
                    @customer int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='LOT-CUST'),
                    @unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),@g int,@q int,@p int,@po int,@pol int,@i int,@d int,@c int,
                    @posting bigint,@draft uniqueidentifier=NEWID(),@a int,@b int,@so int,@sl int,@r int,@rd int,
                    @today date=CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'SE Asia Standard Time');
                EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @lock<0 THROW 53010,'Cannot lock supplier adapter fixture.',1;
                SELECT @g=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1';
                SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q';
                IF @w IS NULL OR @e IS NULL OR @supplier IS NULL OR @customer IS NULL OR @unit IS NULL OR @g IS NULL OR @q IS NULL
                    OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'SDA-%')
                    OR EXISTS(SELECT 1 FROM dbo.WarehouseLotPolicies WHERE WarehouseId=@w)
                    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                    THROW 53011,'Fresh dedicated supplier draft copy and R2 fixture required.',1;
                INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES((SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@unit,@code,N'SYNTHETIC supplier draft service fixture');SET @p=SCOPE_IDENTITY();
                INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired,TrackingEnabled) VALUES(@p,1,0);
                INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
                    VALUES(NEWID(),@w,@p,1,@e,0,0,0,0);
                INSERT dbo.WarehouseLotPolicies(WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,UpdatedBy)
                    VALUES(@w,N'SE Asia Standard Time',1,1,1,N'SYNTHETIC supplier draft test only; not PO approval',@e);
                INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES(@code,@supplier,@w,'APPROVED');SET @po=SCOPE_IDENTITY();
                INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) VALUES(@po,@p,10,100);SET @pol=SCOPE_IDENTITY();
                INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status) VALUES(@code,@po,@w,@supplier,@e,'CHECKING');SET @i=SCOPE_IDENTITY();
                INSERT dbo.ImportDetails(ImportId,PurchaseOrderId,OrderDetailId,ProductId,WarehouseId,LocationId,Quantity,UnitCost) VALUES(@i,@po,@pol,@p,@w,@g,10,100);SET @d=SCOPE_IDENTITY();
                INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES(@i,@e,'PARTIAL');SET @c=SCOPE_IDENTITY();
                INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity,QuarantineLocationId) VALUES(@c,@i,@d,8,2,@q);
                INSERT dbo.LotReceiptDrafts(RequestId,ImportId,WarehouseId,ImportCheckId,Revision,ExpectedRevision,EmployeeId,RequestHash,LineCount)
                    VALUES(@draft,@i,@w,@c,1,0,@e,REPLICATE('A',64),2);
                INSERT dbo.LotReceiptDraftLines(RequestId,ImportId,WarehouseId,ImportDetailId,ProductId,LotCode,ExpiryDate,GoodLocationId,QuarantineLocationId,GoodQuantity,BadQuantity,UnitFactor,ApprovedUnitPrice)
                    VALUES(@draft,@i,@w,@d,@p,N'A',DATEADD(day,30,@today),@g,@q,4,1,1,100),
                        (@draft,@i,@w,@d,@p,N'B',DATEADD(day,60,@today),@g,@q,4,1,1,100);
                ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
                UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@p;
                INSERT dbo.StockPostings(RequestId,PostedBy,ImportId,ImportCheckId) VALUES(NEWID(),@e,@i,@c);SET @posting=SCOPE_IDENTITY();
                SELECT h.WarehouseId,h.LocationId,h.ProductId,CONVERT(decimal(28,2),0) AS OutQty,CONVERT(decimal(28,2),SUM(h.QuantityChange)) AS InQty
                    INTO #StockDelta FROM dbo.StockHistory h WHERE PostingId=@posting GROUP BY h.WarehouseId,h.LocationId,h.ProductId;
                INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) SELECT WarehouseId,LocationId,ProductId,InQty FROM #StockDelta;
                EXEC dbo.ApplyLotStockPosting @posting,'IMPORT',@i,@c;
                UPDATE dbo.ImportReceipts SET Status='COMPLETED' WHERE ImportId=@i;
                SELECT @a=LotId FROM dbo.InventoryLots WHERE ProductId=@p AND LotCode=N'A';SELECT @b=LotId FROM dbo.InventoryLots WHERE ProductId=@p AND LotCode=N'B';
                INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code+'-S',@customer,@w,'APPROVED');SET @so=SCOPE_IDENTITY();
                INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@so,@p,8,100);SET @sl=SCOPE_IDENTITY();
                INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES(@sl,8);
                INSERT dbo.PurchaseReturns(ReturnCode,SupplierId,ImportId,WarehouseId,CreatedBy,Status) VALUES(@code,@supplier,@i,@w,@e,'APPROVED');SET @r=SCOPE_IDENTITY();
                INSERT dbo.PurchaseReturnDetails(PurchaseReturnId,ProductId,WarehouseId,LocationId,ImportId,ImportDetailId,Quantity) VALUES(@r,@p,@w,@q,@i,@d,1);SET @rd=SCOPE_IDENTITY();
                COMMIT;SELECT @p,@r,@rd,@e,@w,@q,@i,@d,@posting,@a,@b,@sl;
            END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
            """;
        await using var reader=await command.ExecuteReaderAsync();if(!await reader.ReadAsync())throw new Exception("Supplier fixture returned no identifiers.");
        return new(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2),reader.GetInt32(3),reader.GetInt32(4),reader.GetInt32(5),
            reader.GetInt32(6),reader.GetInt32(7),reader.GetInt64(8),reader.GetInt32(9),reader.GetInt32(10),reader.GetInt32(11));
    }
}
