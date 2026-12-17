using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

/// <summary>Runs customer-return draft persistence against a dedicated copy through migration 020.</summary>
internal static class CustomerReturnLotDraftSqlTests
{
    private sealed record Fixture(int ProductId,int ReturnId,int DetailId,int EmployeeId,int OtherEmployeeId,int WarehouseId,
        int LocationId,int ExportId,int ExportDetailId,long OriginPostingId,int LotA,int LotB);

    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog
            .StartsWith("QuanLyKho_Integration_Lots_CustomerDraft_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh dedicated QuanLyKho_Integration_Lots_CustomerDraft_* copy with R2 and migrations through 020. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);
        string code="CDA-"+Guid.NewGuid().ToString("N")[..12];
        int passed=0;bool restoreRequired=false,restored=false,testsPassed=false;
        void Assert(bool value,string message){if(!value)throw new Exception(message);}
        void Pass(string name){Console.WriteLine($"PASS LOT-CUSTOMER-DRAFT-SQL-{++passed:D2} {name}");}
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.LotExportDraftLines','U') IS NOT NULL
                    AND OBJECT_ID('dbo.ExportLotPostingLines','U') IS NOT NULL
                    AND OBJECT_ID('dbo.SalesReturnLotDraftLines','U') IS NOT NULL
                    AND OBJECT_ID('dbo.ApplyLotCustomerReturn','P') IS NOT NULL
                    AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'CDA-%')
                    AND NOT EXISTS(SELECT 1 FROM dbo.SalesReturns WHERE ReturnCode LIKE 'CDA-%')
                    THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh copy through 020, no CDA fixture, no active tracking and trusted activation guard required. Inspect before retrying.");
            restoreRequired=true;
            var f=await SeedAsync(connection,code);
            Console.WriteLine($"Customer return draft fixture retained: {code}; ProductId={f.ProductId}; ReturnId={f.ReturnId}. TEST DATABASE ONLY.");
            var user=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,Access.InvariantId(f.EmployeeId))],"sql-test"));
            async Task<LotCustomerReturnDraftPreview> Preview(ClaimsPrincipal? principal=null)
            {
                await using var context=new WarehouseDbContext(options);
                return await new LotCustomerReturnDraftService(context).PreviewAsync(principal??user,f.ReturnId,default);
            }
            CustomerReturnLotInput[] Input()=>[new(f.DetailId,f.OriginPostingId,f.LotA,1.25m),new(f.DetailId,f.OriginPostingId,f.LotB,.75m)];
            async Task<LotCustomerReturnDraftResult> Save(Guid request,LotCustomerReturnDraftPreview preview,
                CustomerReturnLotInput[]? input=null,int? revision=null,string? source=null,ClaimsPrincipal? principal=null)
            {
                await using var context=new WarehouseDbContext(options);
                return await new LotCustomerReturnDraftService(context).SaveAsync(principal??user,request,f.ReturnId,
                    revision??preview.Revision,source??preview.SourceVersion,input??Input(),default);
            }
            async Task Reject(string expected,Guid request,Func<Task> action)
            {
                try{await action();}catch(CustomerReturnLotValidationException error)when(error.Code==expected)
                {
                    Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.SalesReturnLotDrafts WHERE RequestId={request}) THEN 1 ELSE 0 END) AS Value").SingleAsync(),
                        "Rejected request left a persisted header.");return;
                }
                throw new Exception("Expected customer draft rejection "+expected);
            }
            async Task<string> StockAndPostings()=>await db.Database.SqlQuery<string>($"""
                SELECT (SELECT WarehouseId,LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId FOR JSON PATH)
                    +(SELECT WarehouseId,LocationId,ProductId,LotId,Quantity FROM dbo.StockLotBalances WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId,LotId FOR JSON PATH)
                    +(SELECT PostingId,RequestId,ExportId,SalesReturnId FROM dbo.StockPostings WHERE ExportId={f.ExportId} OR SalesReturnId={f.ReturnId} ORDER BY PostingId FOR JSON PATH) AS Value
                """).SingleAsync();

            string before=await StockAndPostings();
            var preview=await Preview();
            Assert(preview.Revision==0&&preview.Sources.Single().Quantity==2&&preview.Origins.Count==2
                &&preview.Origins.Sum(row=>row.ExportedQuantity)==10&&preview.Sources.Single().ProductLabel.StartsWith(code,StringComparison.Ordinal),
                "Preview must load the native return line, verified export origins and product label.");
            Pass("preview-reads-real-return-and-original-export-lot-context");

            Guid first=Guid.NewGuid();var initial=preview;
            var saved=await Save(first,initial);
            Assert(saved.Revision==1&&!saved.AlreadySaved
                &&await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.SalesReturnLotDraftLines WHERE RequestId={first}").SingleAsync()==2
                &&await db.Database.SqlQuery<decimal>($"SELECT SUM(Quantity) AS Value FROM dbo.SalesReturnLotDraftLines WHERE RequestId={first}").SingleAsync()==2m,
                "First save must persist exact original lots and quantity.");
            Pass("save-persists-original-lots-and-first-revision");

            saved=await Save(first,initial);
            Assert(saved.AlreadySaved&&saved.Revision==1
                &&await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.SalesReturnLotDrafts WHERE SalesReturnId={f.ReturnId}").SingleAsync()==1,
                "Same immutable request must replay the saved revision without a second header.");
            Pass("same-request-replays-the-previously-saved-revision");

            try{await Save(first,initial,[new(f.DetailId,f.OriginPostingId,f.LotA,2m)]);throw new Exception("Changed request reuse was accepted.");}
            catch(CustomerReturnLotValidationException error)when(error.Code=="REQUEST_REUSE"){}
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.SalesReturnLotDraftLines WHERE RequestId={first} AND LotId={f.LotA} AND Quantity=1.25").SingleAsync()==1,
                "Changed request reuse must not overwrite the original lines.");
            Pass("changed-payload-cannot-reuse-or-overwrite-request");

            Guid request=Guid.NewGuid();await Reject("STALE_REVISION",request,async()=>{await Save(request,initial,revision:0);});
            Pass("stale-revision-is-rejected-before-insert");

            var otherUser=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),
                new(Access.EmployeeClaim,Access.InvariantId(f.OtherEmployeeId))],"sql-test"));
            request=Guid.NewGuid();
            try{await Save(first,initial,principal:otherUser);throw new Exception("A different employee replayed another actor's draft.");}
            catch(CustomerReturnLotValidationException error)when(error.Code=="REQUEST_REUSE"){}
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.SalesReturnLotDrafts WHERE RequestId={first} AND EmployeeId={f.EmployeeId}").SingleAsync()==1,
                "Replay by a different active employee must preserve the original actor.");
            Pass("replay-is-bound-to-the-original-active-employee");

            preview=await Preview();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ReturnDetails SET Quantity=2.01 WHERE ReturnDetailId={f.DetailId}");
            request=Guid.NewGuid();await Reject("STALE_SOURCE",request,async()=>{await Save(request,preview);});
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ReturnDetails SET Quantity=2.00 WHERE ReturnDetailId={f.DetailId}");
            Pass("changed-native-return-line-invalidates-source-snapshot");

            var scopeLimited=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(f.EmployeeId)),
                new(Access.PermissionClaim,Access.WarehouseRead),new(Access.PermissionClaim,Access.ReturnWrite)],"sql-test"));
            request=Guid.NewGuid();
            try{await Save(request,initial,principal:scopeLimited);throw new Exception("Missing warehouse assignment accepted.");}
            catch(UnauthorizedAccessException){}
            Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.SalesReturnLotDrafts WHERE RequestId={request}) THEN 1 ELSE 0 END) AS Value").SingleAsync(),
                "Out-of-scope employee must not create a draft.");
            Pass("current-warehouse-assignment-is-rechecked-against-real-return");

            var raceSnapshot=await Preview();var gate=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            async Task<string> Race()
            {
                Guid requestId=Guid.NewGuid();await gate.Task;
                try{var result=await Save(requestId,raceSnapshot);Assert(result.Revision==2&&!result.AlreadySaved,"The winning concurrent save must create revision 2 once.");return "saved";}
                catch(CustomerReturnLotValidationException error)when(error.Code=="STALE_REVISION"){return "stale";}
            }
            Task<string> one=Race(),two=Race();gate.SetResult();string[] outcomes=await Task.WhenAll(one,two);
            Assert(outcomes.Count(value=>value=="saved")==1&&outcomes.Count(value=>value=="stale")==1
                &&await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.SalesReturnLotDrafts WHERE SalesReturnId={f.ReturnId} AND Revision=2").SingleAsync()==1,
                "Two contexts at the same revision must yield exactly one save and one stale rejection.");
            Pass("two-contexts-same-revision-save-exactly-one-draft");

            Assert(before==await StockAndPostings(),"Preview and draft saves must not change native stock or posting rows.");
            Pass("preview-and-draft-save-do-not-mutate-stock-lots-or-postings");
            Assert(passed==10,"All ten customer draft SQL scenarios must complete.");testsPassed=true;
        }
        catch(Exception error){Console.Error.WriteLine("Customer return draft SQL suite failed: "+error);}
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
                            IF @lock<0 THROW 53038,'Cannot lock customer draft activation restoration.',1;
                            UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode LIKE 'CDA-%';
                            IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53039,'A tracking setting remains active; inspect this test copy.',1;
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                                AND name='CK_ProductLotSettings_ActivationPending')
                                ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                                AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                                THROW 53040,'Activation CHECK restoration was not verified.',1;
                            COMMIT;
                        END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                        """);
                    restored=true;
                }
                catch(Exception error){Console.Error.WriteLine("ACTIVATION RESTORATION NOT VERIFIED: "+error.Message);}
            }
        }
        if(!testsPassed||!restored){Console.Error.WriteLine("Suite incomplete; preserve database state and inspect before any retry.");return 1;}
        Pass("test-product-disabled-and-trusted-activation-CHECK-restored");
        Console.WriteLine($"LOT-CUSTOMER-DRAFT-SQL-COMPLETE {passed}/11 receipts: ten adapter/service scenarios plus activation-guard restoration. Synthetic fixtures retained; no HTTP or full PostStockDocument acceptance claim.");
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
                    @other int,@c int=(SELECT CustomerId FROM dbo.Customers WHERE CustomerCode='LOT-CUST'),
                    @unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),@g int,@q int,@p int,@order int,@orderLine int,
                    @export int,@detail int,@posting bigint,@exportDraft uniqueidentifier=NEWID(),@ret int,@retDetail int,@a int,@b int;
                EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @lock<0 THROW 53030,'Cannot lock customer draft fixture seed.',1;
                SELECT @g=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1' AND IsActive=1;
                SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q' AND IsActive=1;
                SELECT TOP(1) @other=EmployeeId FROM dbo.Employees WHERE IsActive=1 AND EmployeeId<>@e ORDER BY EmployeeId;
                IF @w IS NULL OR @e IS NULL OR @c IS NULL OR @unit IS NULL OR @g IS NULL OR @q IS NULL OR @other IS NULL
                    OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'CDA-%')
                    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                    THROW 53031,'Fresh customer draft copy through 020 and QA-A fixtures required.',1;
                INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES((SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@unit,@code,N'SYNTHETIC customer draft fixture');SET @p=SCOPE_IDENTITY();
                INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired,TrackingEnabled) VALUES(@p,1,0);
                INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
                    VALUES(NEWID(),@w,@p,1,@e,0,0,0,0);
                INSERT dbo.InventoryLots(ProductId,LotCode,ManufactureDate,ExpiryDate,IsVerified)
                    VALUES(@p,N'A',DATEADD(day,-100,CONVERT(date,SYSUTCDATETIME())),DATEADD(day,30,CONVERT(date,SYSUTCDATETIME())),1);SET @a=SCOPE_IDENTITY();
                INSERT dbo.InventoryLots(ProductId,LotCode,ManufactureDate,ExpiryDate,IsVerified)
                    VALUES(@p,N'B',DATEADD(day,-90,CONVERT(date,SYSUTCDATETIME())),DATEADD(day,60,CONVERT(date,SYSUTCDATETIME())),1);SET @b=SCOPE_IDENTITY();
                INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES(@code,@c,@w,'APPROVED');SET @order=SCOPE_IDENTITY();
                INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@p,10,100);SET @orderLine=SCOPE_IDENTITY();
                INSERT dbo.ExportReceipts(ExportCode,SalesOrderId,WarehouseId,CustomerId,CreatedBy,Status) VALUES(@code,@order,@w,@c,@e,'APPROVED');SET @export=SCOPE_IDENTITY();
                INSERT dbo.ExportDetails(ExportId,ProductId,SalesOrderId,SalesOrderDetailId,LocationId,WarehouseId,Quantity)
                    VALUES(@export,@p,@order,@orderLine,@g,@w,10);SET @detail=SCOPE_IDENTITY();
                INSERT dbo.StockPostings(RequestId,PostedBy,ExportId) VALUES(NEWID(),@e,@export);SET @posting=SCOPE_IDENTITY();
                INSERT dbo.LotExportDrafts(RequestId,ExportId,WarehouseId,SalesOrderId,Revision,ExpectedRevision,EmployeeId,SourceVersion,PolicyVersion,PlannedWarehouseDate,RequestHash,LineCount)
                    VALUES(@exportDraft,@export,@w,@order,1,0,@e,REPLICATE('A',64),0x0000000000000001,CONVERT(date,SYSUTCDATETIME()),REPLICATE('B',64),2);
                INSERT dbo.LotExportDraftLines(RequestId,ExportId,WarehouseId,ExportDetailId,SalesOrderDetailId,ProductId,LotId,LocationId,Quantity,ExpectedBalanceVersion,UnitFactor,ApprovedUnitPrice)
                    VALUES(@exportDraft,@export,@w,@detail,@orderLine,@p,@a,@g,6,0x0000000000000001,1,100),
                        (@exportDraft,@export,@w,@detail,@orderLine,@p,@b,@g,4,0x0000000000000001,1,100);
                INSERT dbo.ExportLotPostings(PostingId,ExportId,WarehouseId,DraftRequestId) VALUES(@posting,@export,@w,@exportDraft);
                INSERT dbo.ExportLotPostingLines(PostingId,ExportId,WarehouseId,ExportDetailId,ProductId,LotId,LocationId,Quantity,SourceBalanceVersion)
                    VALUES(@posting,@export,@w,@detail,@p,@a,@g,6,0x0000000000000001),(@posting,@export,@w,@detail,@p,@b,@g,4,0x0000000000000001);
                UPDATE dbo.ExportReceipts SET Status='COMPLETED' WHERE ExportId=@export;
                INSERT dbo.SalesReturns(ReturnCode,CustomerId,ExportId,WarehouseId,CreatedBy,Status) VALUES(@code,@c,@export,@w,@e,'APPROVED');SET @ret=SCOPE_IDENTITY();
                INSERT dbo.ReturnDetails(SalesReturnId,ProductId,WarehouseId,LocationId,ExportId,ExportDetailId,Quantity,Condition)
                    VALUES(@ret,@p,@w,@g,@export,@detail,2,'GOOD');SET @retDetail=SCOPE_IDENTITY();
                ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
                UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@p;
                COMMIT;
                SELECT @p,@ret,@retDetail,@e,@other,@w,@g,@export,@detail,@posting,@a,@b;
            END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
            """;
        await using var reader=await command.ExecuteReaderAsync();if(!await reader.ReadAsync())throw new Exception("Customer draft fixture returned no identifiers.");
        return new(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2),reader.GetInt32(3),reader.GetInt32(4),reader.GetInt32(5),
            reader.GetInt32(6),reader.GetInt32(7),reader.GetInt32(8),reader.GetInt64(9),reader.GetInt32(10),reader.GetInt32(11));
    }
}
