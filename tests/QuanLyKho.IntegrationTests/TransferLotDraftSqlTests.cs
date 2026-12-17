using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;
using Fixture=QuanLyKho.IntegrationTests.LotCountDraftSqlTests.Fixture;

namespace QuanLyKho.IntegrationTests;

/// <summary>Prepared storage checks for M only. No dispatch provenance, posting, HTTP/UI or T06 acceptance claim.</summary>
internal static class TransferLotDraftSqlTests
{
    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_TransferDraft_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh dedicated QuanLyKho_Integration_Lots_TransferDraft_* copy through 024. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;await using var db=new WarehouseDbContext(options);
        string code="LTD-"+Guid.NewGuid().ToString("N")[..12];int passed=0;bool restore=false,restored=false,complete=false;
        void Assert(bool ok){if(!ok)throw new Exception("Transfer draft SQL assertion failed.");}
        void Pass(string name)=>Console.WriteLine($"PASS LOT-TRANSFER-DRAFT-SQL-{++passed:D2} {name}");
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.TransferLotDraftAllocations','U') IS NOT NULL
                 AND COL_LENGTH('dbo.TransferLotDraftNativeLines','ToQuarantine') IS NOT NULL
                 AND OBJECT_ID('dbo.TR_TransferLotDraftAllocations_Complete','TR') IS NOT NULL
                 AND OBJECT_ID('dbo.TR_TransferLotDraftAllocations_TestFault','TR') IS NULL
                 AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'LTD-%' OR ProductCode LIKE 'LCD-%' OR ProductCode LIKE 'LCA-%' OR ProductCode LIKE 'LCP-%')
                 AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                 AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                  AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh inactive 024 copy with trusted guard required; inspect before retrying.");
            restore=true;Fixture f=await LotCountDraftSqlTests.SeedAsync(connection,code);
            int source=await db.StockCheckDetails.Where(x=>x.StockCheckDetailId==f.DetailId).Select(x=>x.LocationId).SingleAsync();
            int target=await db.StockCheckDetails.Where(x=>x.StockCheckDetailId==f.EmptyDetailId).Select(x=>x.LocationId).SingleAsync();
            ClaimsPrincipal User(int employee)=>new(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(employee)),new(Access.WarehouseClaim,Access.InvariantId(f.WarehouseId)),
                new(Access.PermissionClaim,Access.WarehouseRead),new(Access.PermissionClaim,Access.Transfer)],"synthetic-sql"));
            var user=User(f.FirstEmployee);int suffix=0;
            async Task<int> NewTransfer()
            {
                int id=(await db.Database.SqlQuery<int>($"""
                    DECLARE @ids table(Id int);INSERT dbo.StockTransfers(TransferCode,FromWarehouseId,ToWarehouseId,CreatedBy,Status) OUTPUT INSERTED.TransferId INTO @ids
                     VALUES({code+"-"+(++suffix)},{f.WarehouseId},{f.WarehouseId},{f.FirstEmployee},'APPROVED');SELECT Id AS Value FROM @ids;
                    """).ToArrayAsync()).Single();
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity) VALUES({id},{f.WarehouseId},{f.WarehouseId},{f.ProductId},{source},{target},1)");
                return id;
            }
            async Task<TransferLotDraftPreview> Preview(int id,ClaimsPrincipal? principal=null)
            {await using var c=new WarehouseDbContext(options);return await new TransferLotDraftService(c).PreviewAsync(principal??user,id,default);}
            TransferLotDraftInput[] Input(TransferLotDraftPreview p)=>[new(p.Lines.Single().TransferDetailId,f.LotA,1,p.Balances.Single(x=>x.Lot.LotId==f.LotA).BalanceVersion)];
            async Task<string> Physical(){await using var c=new WarehouseDbContext(options);return await PhysicalAsync(c,f);}
            async Task<TransferLotDraftResult> Save(int id,Guid request,TransferLotDraftPreview p,ClaimsPrincipal? principal=null,int? revision=null,DateOnly? day=null,TransferLotDraftInput[]? input=null)
            {
                string before=await Physical();try{await using var c=new WarehouseDbContext(options);
                    return await new TransferLotDraftService(c).SaveAsync(principal??user,request,TransferLotDraftMode.Move,id,revision??p.Revision,p.SourceVersion,p.PolicyVersion,day??p.WarehouseDate,input??Input(p),default);
                }finally{Assert(await Physical()==before);}
            }
            async Task Reject(string expected,int id,Guid request,TransferLotDraftPreview p,int? revision=null,DateOnly? day=null)
            {
                try{await Save(id,request,p,revision:revision,day:day);throw new Exception("Expected transfer draft rejection "+expected);}
                catch(TransferLotValidationException e)when(e.Code==expected){Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.TransferLotDrafts WHERE RequestId={request}) THEN 1 ELSE 0 END) AS Value").SingleAsync());}
            }
            Console.WriteLine($"Transfer draft synthetic fixture {code}; WarehouseId={f.WarehouseId}; ProductId={f.ProductId}. Direct seed, no posting acceptance.");
            int first=await NewTransfer();var p=await Preview(first);Assert(p.Mode==TransferLotDraftMode.Move&&p.Revision==0&&p.Lines.Count==1&&p.SourceVersion.Length==64&&p.PolicyVersion.Length==16);
            Pass("preview-loads-complete-native-source-policy-and-base-stock");
            Guid request=Guid.NewGuid();var saved=await Save(first,request,p);Assert(saved.Revision==1&&!saved.AlreadySaved);
            Pass("save-commits-one-sealed-draft-without-changing-physical-or-native-state");
            var replay=await Save(first,request,p);Assert(replay.AlreadySaved&&replay.Revision==1);Pass("same-intent-replays-the-committed-draft-receipt");
            try{await Save(first,request,p,input:[Input(p)[0] with{Quantity=.5m}]);throw new Exception("Expected reuse denial.");}
            catch(TransferLotValidationException e)when(e.Code=="REQUEST_REUSE"){}Pass("same-request-cannot-change-allocation-intent");
            try{await Save(first,request,p,principal:User(f.SecondEmployee));throw new Exception("Expected actor reuse denial.");}
            catch(TransferLotValidationException e)when(e.Code=="REQUEST_REUSE"){}Pass("same-request-cannot-change-employee");
            await Reject("STALE_REVISION",first,Guid.NewGuid(),p);Pass("new-request-with-old-revision-leaves-no-draft");
            int stale=await NewTransfer();var s=await Preview(stale);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Stock SET UpdatedAt=DATEADD(millisecond,1,UpdatedAt) WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId} AND LocationId={source}");
            await Reject("STALE_SOURCE",stale,Guid.NewGuid(),s);Pass("native-stock-timestamp-drift-is-in-the-source-token");
            s=await Preview(stale);await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockLotBalances SET Quantity=Quantity WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId} AND LotId={f.LotA}");
            await Reject("STALE_SOURCE",stale,Guid.NewGuid(),s);Pass("lot-rowversion-drift-is-in-the-source-token");
            s=await Preview(stale);await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET PolicyEvidence=N'SYNTHETIC transfer draft policy revision' WHERE WarehouseId={f.WarehouseId}");
            await Reject("STALE_POLICY",stale,Guid.NewGuid(),s);Pass("warehouse-policy-change-is-not-silently-accepted");
            s=await Preview(stale);await Reject("STALE_DAY",stale,Guid.NewGuid(),s,day:s.WarehouseDate.AddDays(-1));Pass("warehouse-day-token-is-required");
            try{await Preview(stale,User(f.UnassignedEmployee));throw new Exception("Expected current assignment denial.");}
            catch(UnauthorizedAccessException){}Pass("forged-current-warehouse-claim-does-not-replace-server-assignment");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.WarehouseEmployees WHERE EmployeeId={f.FirstEmployee} AND WarehouseId={f.WarehouseId}");
            try{try{await Preview(stale);throw new Exception("Expected revoked assignment denial.");}catch(UnauthorizedAccessException){}}
            finally{await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({f.WarehouseId},{f.FirstEmployee})");}
            Pass("revoked-warehouse-assignment-is-rechecked-from-server");
            foreach(int n in new[]{0,1,2,3})
            {
                try
                {
                    if(n==0)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotDrafts SET NativeCount=NativeCount WHERE RequestId={request}");
                    if(n==1)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotDraftNativeLines SET Quantity=Quantity WHERE RequestId={request}");
                    if(n==2)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotDraftProducts SET ExpiryRequired=ExpiryRequired WHERE RequestId={request}");
                    if(n==3)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotDraftAllocations SET Quantity=Quantity WHERE RequestId={request}");
                    throw new Exception("Expected immutable draft audit.");
                }catch(SqlException e)when(e.Number==52406){}
            }
            Pass("all-four-draft-audit-tables-are-immutable");
            int fault=await NewTransfer();var fp=await Preview(fault);Guid retry=Guid.NewGuid();
            long headers=await db.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS Value FROM dbo.TransferLotDrafts").SingleAsync();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_TransferLotDraftAllocations_TestFault ON dbo.TransferLotDraftAllocations AFTER INSERT AS THROW 53440,'SYNTHETIC fault after allocation insert.',1;");
            try{try{await Save(fault,retry,fp);throw new Exception("Expected allocation fault.");}catch(SqlException e)when(e.Number==53440){Assert(await db.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS Value FROM dbo.TransferLotDrafts").SingleAsync()==headers);}}
            finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_TransferLotDraftAllocations_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotDraftAllocations_TestFault;");}
            Pass("fault-after-allocation-insert-rolls-back-the-header-and-children");
            Assert((await Save(fault,retry,fp)).Revision==1);Pass("same-request-can-commit-after-rollback-has-been-verified");
            int concurrent=await NewTransfer();var cp=await Preview(concurrent);
            async Task<bool> Attempt(int employee){try{await Save(concurrent,Guid.NewGuid(),cp,principal:User(employee));return true;}catch(TransferLotValidationException e)when(e.Code=="STALE_REVISION"){return false;}}
            var winners=await Task.WhenAll(Attempt(f.FirstEmployee),Attempt(f.SecondEmployee));Assert(winners.Count(x=>x)==1);Pass("two-contexts-at-one-revision-have-one-winner");
            int oldDetail=p.Lines.Single().TransferDetailId;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE dbo.StockTransferDetails WHERE TransferId={first};
                INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
                 VALUES({first},{f.WarehouseId},{f.WarehouseId},{f.ProductId},{source},{target},1);
                UPDATE dbo.InventoryLots SET LotCode=N'A-RENAMED' WHERE LotId={f.LotA};
                """);
            Assert((await Save(first,request,p)).AlreadySaved);Assert(!await db.StockTransferDetails.AnyAsync(x=>x.TransferDetailId==oldDetail));
            Pass("historical-receipt-survives-native-detail-replacement-and-live-metadata-change");
            int corrupt=await NewTransfer();var ap=await Preview(corrupt);Guid ar=Guid.NewGuid();await Save(corrupt,ar,ap);
            try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    DISABLE TRIGGER dbo.TR_TransferLotDraftAllocations_Immutable ON dbo.TransferLotDraftAllocations;
                    DELETE dbo.TransferLotDraftAllocations WHERE RequestId={ar};
                    ENABLE TRIGGER dbo.TR_TransferLotDraftAllocations_Immutable ON dbo.TransferLotDraftAllocations;
                    """);
                try{await Save(corrupt,ar,ap);throw new Exception("Expected incomplete receipt rejection.");}
                catch(TransferLotValidationException e)when(e.Code=="AUDIT"){}
            }
            finally{await db.Database.ExecuteSqlRawAsync("ENABLE TRIGGER dbo.TR_TransferLotDraftAllocations_Immutable ON dbo.TransferLotDraftAllocations;");}
            Pass("missing-committed-allocation-is-not-treated-as-a-successful-replay");complete=true;
        }
        catch(Exception e){Console.Error.WriteLine(e);}
        finally
        {
            if(restore)try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int;
                    EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                    IF @lock<0 THROW 53441,'Cannot lock transfer draft fixture restoration.',1;
                    IF OBJECT_ID('dbo.TR_TransferLotDraftAllocations_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotDraftAllocations_TestFault;
                    ENABLE TRIGGER dbo.TR_TransferLotDraftAllocations_Immutable ON dbo.TransferLotDraftAllocations;
                    UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode={code};
                    IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53442,'Another active SKU exists; leave it unchanged.',1;
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                     ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                     THROW 53443,'Trusted activation guard restoration not verified.',1;
                    COMMIT;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                    """);restored=true;
            }catch(Exception e){Console.Error.WriteLine("ACTIVATION/AUDIT RESTORATION NOT VERIFIED: "+e.Message);}
        }
        if(!complete||!restored){Console.Error.WriteLine("Transfer draft suite incomplete; retain and inspect this copy before any retry.");return 1;}
        Pass("owned-SKU-disabled-audit-enabled-and-trusted-activation-CHECK-restored");
        Console.WriteLine($"LOT-TRANSFER-DRAFT-COMPLETE: {passed} internal-move storage checks. Ship/receipt/posting/role/HTTP/UI/T06 not verified.");return 0;
    }
    private static Task<string> PhysicalAsync(WarehouseDbContext db,Fixture f)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT LocationId,Quantity,UpdatedAt FROM dbo.Stock WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId} ORDER BY LocationId FOR JSON PATH) AS Stock,
         (SELECT LocationId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),Version),2) AS Version FROM dbo.StockLotBalances WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId} ORDER BY LocationId,LotId FOR JSON PATH) AS Lots,
         (SELECT LotId,LotCode,ManufactureDate,ExpiryDate,IsVerified FROM dbo.InventoryLots WHERE ProductId={f.ProductId} ORDER BY LotId FOR JSON PATH,INCLUDE_NULL_VALUES) AS LotIdentity,
         (SELECT COUNT(*) FROM dbo.StockPostings) AS Postings,(SELECT ISNULL(SUM(Held),0) FROM dbo.SalesReservations) AS Held,
         (SELECT TransferId,Status,FromWarehouseId,ToWarehouseId FROM dbo.StockTransfers WHERE FromWarehouseId={f.WarehouseId} ORDER BY TransferId FOR JSON PATH) AS NativeHeaders,
         (SELECT d.TransferDetailId,d.Quantity,d.FromLocationId,d.ToLocationId FROM dbo.StockTransferDetails d JOIN dbo.StockTransfers h ON h.TransferId=d.TransferId WHERE h.FromWarehouseId={f.WarehouseId} ORDER BY d.TransferDetailId FOR JSON PATH) AS NativeLines
         FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();
}
