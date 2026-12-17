using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;
using Fixture=QuanLyKho.IntegrationTests.LotCountDraftSqlTests.Fixture;

namespace QuanLyKho.IntegrationTests;

/// <summary>Prepared full PostStockDocument count checks. Runs only on a new dedicated 023 copy.</summary>
internal static class LotCountPostingSqlTests
{
    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_CountPosting_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh dedicated QuanLyKho_Integration_Lots_CountPosting_* copy through 023. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);string code="LCP-"+Guid.NewGuid().ToString("N")[..12];
        int passed=0;bool restore=false,restored=false,completed=false;
        void Assert(bool value){if(!value)throw new Exception("Lot count posting SQL assertion failed.");}
        void Pass(string name)=>Console.WriteLine($"PASS LOT-COUNT-POST-SQL-{++passed:D2} {name}");
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.ApplyLotCountPosting','P') IS NOT NULL
                    AND OBJECT_ID('dbo.CountLotPostingLines','U') IS NOT NULL AND OBJECT_ID('dbo.LotCountApprovedProducts','U') IS NOT NULL
                    AND CHARINDEX('LOT-COUNT-PREPARE-023',OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument')))>0
                    AND CHARINDEX('LOT-COUNT-DISPATCH-023',OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting')))>0
                    AND OBJECT_ID('dbo.TR_StockLotBalances_CountPostingFault','TR') IS NULL
                    AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'LCP-%' OR ProductCode LIKE 'LCD-%' OR ProductCode LIKE 'LCA-%')
                    AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh isolated 023 copy, intact guard and no previous count fixture required. Inspect before retrying.");
            restore=true;var initial=await LotCountDraftSqlTests.SeedAsync(connection,code);
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({initial.WarehouseId},{initial.UnassignedEmployee})");
            int ordinaryLocation=await db.StockCheckDetails.Where(x=>x.StockCheckDetailId==initial.DetailId).Select(x=>x.LocationId).SingleAsync();
            Console.WriteLine($"Count posting synthetic fixture: {code}; ProductId={initial.ProductId}; WarehouseId={initial.WarehouseId}. Retain this copy.");
            ClaimsPrincipal User(int employee,string permission)=>new(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(employee)),new(Access.PermissionClaim,Access.WarehouseRead),
                new(Access.PermissionClaim,permission),new(Access.WarehouseClaim,Access.InvariantId(initial.WarehouseId))],"sql-test"));
            var first=User(initial.FirstEmployee,Access.Count);var second=User(initial.SecondEmployee,Access.Count);var reviewer=User(initial.UnassignedEmployee,Access.ApproveCount);
            int suffix=0;
            async Task<(int CountId,int AdjustmentId)> Prepare(decimal a,decimal b)
            {
                int count=(await db.Database.SqlQuery<int>($"""
                    DECLARE @ids table(Id int);
                    INSERT dbo.StockChecks(CheckCode,WarehouseId,Status,CreatedBy,EnforceRecount) OUTPUT INSERTED.StockCheckId INTO @ids
                    VALUES({code+"-"+(++suffix)},{initial.WarehouseId},'COUNTING',{initial.FirstEmployee},1);
                    SELECT Id AS Value FROM @ids;
                    """).ToArrayAsync()).Single();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.StockCheckDetails(StockCheckId,ProductId,LocationId,WarehouseId,SystemQuantity,SnapshotStockVersion)
                    SELECT {count},ProductId,LocationId,WarehouseId,Quantity,UpdatedAt FROM dbo.Stock WHERE WarehouseId={initial.WarehouseId} AND ProductId={initial.ProductId};
                    """);
                async Task<LotCountDraftPreview> Preview(){await using var c=new WarehouseDbContext(options);return await new LotCountDraftService(c).PreviewAsync(first,count,default);}
                var p=await Preview();
                await using(var c=new WarehouseDbContext(options))await new LotCountDraftService(c).CaptureAsync(first,Guid.NewGuid(),count,p.SourceVersion,p.PolicyVersion,p.WarehouseDate,default);
                foreach(var round in new[]{LotCountRound.First,LotCountRound.Second})
                foreach(var cell in p.Snapshot.Cells)
                {
                    var rows=p.Snapshot.Balances.Where(x=>x.StockCheckDetailId==cell.StockCheckDetailId).ToArray();
                    LotCountQuantity[] input=rows.Length==0?[new(null,0)]:rows.Select(x=>new LotCountQuantity(x.LotId,
                        round==LotCountRound.First?x.Quantity:x.LotId==initial.LotA?a:b)).ToArray();
                    var current=await Preview();await using var c=new WarehouseDbContext(options);
                    await new LotCountDraftService(c).SaveRoundAsync(round==LotCountRound.First?first:second,Guid.NewGuid(),count,cell.StockCheckDetailId,round,
                        current.Revision,current.SourceVersion,current.PolicyVersion,current.WarehouseDate,input,default);
                }
                await using var approveContext=new WarehouseDbContext(options);var service=new LotCountDraftService(approveContext);var review=await service.PreviewApprovalAsync(reviewer,count,default);
                var approved=await service.ApproveAsync(reviewer,Guid.NewGuid(),count,review.RoundRevision,review.SourceVersion,review.ReviewVersion,review.PolicyVersion,review.WarehouseDate,"SYNTHETIC posting test",default);
                return(count,approved.AdjustmentId??throw new Exception("Posting fixture requires a real lot/native variance."));
            }
            async Task Post(int adjustment,Guid request,int? employee=null)
            {await using var c=new WarehouseDbContext(options);await new StockPostingService(c).PostAsync("ADJUST",adjustment,employee??initial.FirstEmployee,request,default);}
            async Task Reject(int error,int adjustment,Guid request)
            {
                string before=await StateAsync(db,initial);
                try{await Post(adjustment,request);throw new Exception("Expected SQL rejection "+error);}
                catch(SqlException e)when(e.Number==error)
                {
                    Assert(await StateAsync(db,initial)==before);
                    Assert(!await db.StockPostings.AnyAsync(x=>x.RequestId==request));
                }
            }
            var zero=await Prepare(5,5);Guid original=Guid.NewGuid();await Post(zero.AdjustmentId,original);
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.CountLotPostingLines l JOIN dbo.CountLotPostings p ON p.PostingId=l.PostingId WHERE p.AdjustmentId={zero.AdjustmentId}").SingleAsync()==2);
            Assert(await db.Stock.Where(x=>x.WarehouseId==initial.WarehouseId&&x.ProductId==initial.ProductId).SumAsync(x=>x.Quantity)==10);
            Pass("full-native-post-supports-lot-net-zero-with-two-real-ledger-lines");
            string stable=await StateAsync(db,initial);await Post(zero.AdjustmentId,original);Assert(await StateAsync(db,initial)==stable);Pass("same-request-replay-leaves-both-stock-levels-and-ledger-unchanged");
            try{await Post(zero.AdjustmentId,original,initial.SecondEmployee);throw new Exception("Expected request actor rejection.");}
            catch(SqlException e)when(e.Number==51103){}Assert(await StateAsync(db,initial)==stable);Pass("request-cannot-be-reused-by-another-posting-actor");
            await Reject(51105,zero.AdjustmentId,Guid.NewGuid());Pass("new-request-cannot-post-completed-adjustment-again");
            var stockVersion=await Prepare(4.99m,5.01m);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Stock SET UpdatedAt=DATEADD(millisecond,1,UpdatedAt) WHERE WarehouseId={initial.WarehouseId} AND ProductId={initial.ProductId} AND LocationId={ordinaryLocation}");
            await Reject(51117,stockVersion.AdjustmentId,Guid.NewGuid());Pass("unchanged-native-quantity-with-stale-stock-timestamp-is-rejected");
            var stale=await Prepare(4.99m,5.01m);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockLotBalances SET Quantity=Quantity WHERE WarehouseId={initial.WarehouseId} AND ProductId={initial.ProductId} AND LotId={initial.LotA}");
            await Reject(52311,stale.AdjustmentId,Guid.NewGuid());Pass("rowversion-only-drift-rolls-back-posting-before-any-balance-change");
            var metadata=await Prepare(4.99m,5.01m);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.InventoryLots SET LotCode=N'A-RENAMED' WHERE LotId={initial.LotA}");
            await Reject(52311,metadata.AdjustmentId,Guid.NewGuid());Pass("lot-label-edit-without-balance-version-change-is-detected");
            var added=await Prepare(4.99m,5.01m);
            int emptyLocation=await db.StockCheckDetails.Where(x=>x.StockCheckDetailId==initial.EmptyDetailId).Select(x=>x.LocationId).SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity) VALUES({initial.WarehouseId},{emptyLocation},{initial.ProductId},{initial.LotA},0)");
            try{await Reject(52311,added.AdjustmentId,Guid.NewGuid());}
            finally{await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.StockLotBalances WHERE WarehouseId={initial.WarehouseId} AND LocationId={emptyLocation} AND ProductId={initial.ProductId} AND LotId={initial.LotA} AND Quantity=0");}
            Pass("new-zero-lot-row-invalidates-the-complete-approved-snapshot");
            var policy=await Prepare(4.99m,5.01m);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ProductLotSettings SET ExpiryRequired=0 WHERE ProductId={initial.ProductId}");
            await Reject(52308,policy.AdjustmentId,Guid.NewGuid());
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ProductLotSettings SET ExpiryRequired=1 WHERE ProductId={initial.ProductId}");
            Pass("SKU-expiry-rule-cannot-change-after-approval");
            try{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.LotCountApprovedProducts SET ExpiryRequired=ExpiryRequired WHERE StockCheckId={policy.CountId}");throw new Exception("Expected immutable frozen SKU policy.");}
            catch(SqlException e)when(e.Number==52213){}Pass("frozen-SKU-policy-audit-cannot-be-edited");
            var warehousePolicy=await Prepare(4.99m,5.01m);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET PolicyEvidence=N'SYNTHETIC changed after count approval' WHERE WarehouseId={initial.WarehouseId}");
            await Reject(52309,warehousePolicy.AdjustmentId,Guid.NewGuid());Pass("warehouse-policy-rowversion-is-rechecked-after-approval");
            var holds=await Prepare(4.99m,5.01m);
            // Inject a new hold after approval. Direct-seeded lots have no arrival provenance;
            // physical stock cannot cover this hold as eligible stock. This is a fault, not reservation acceptance.
            int heldLine=(await db.Database.SqlQuery<int>($"""
                DECLARE @customer int,@order int,@line int;
                INSERT dbo.Customers(CustomerCode,CustomerName) VALUES({code+"-C"},N'SYNTHETIC count posting customer');SET @customer=SCOPE_IDENTITY();
                INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES({code+"-S"},@customer,{initial.WarehouseId},'APPROVED');SET @order=SCOPE_IDENTITY();
                INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,{initial.ProductId},.01,100);SET @line=SCOPE_IDENTITY();
                INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES(@line,.01);SELECT @line AS Value;
                """).ToArrayAsync()).Single();
            try{await Reject(52312,holds.AdjustmentId,Guid.NewGuid());}
            finally{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SalesReservations SET Held=0 WHERE SalesOrderDetailId={heldLine}");}
            Pass("new-hold-cannot-be-covered-by-physical-lots-without-eligible-arrival-provenance");
            var fault=await Prepare(4.5m,5);Guid retry=Guid.NewGuid();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_StockLotBalances_CountPostingFault ON dbo.StockLotBalances AFTER UPDATE AS THROW 53340,'SYNTHETIC failure after lot mutation.',1;");
            try{await Reject(53340,fault.AdjustmentId,retry);}
            finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_StockLotBalances_CountPostingFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockLotBalances_CountPostingFault;");}
            Pass("failure-after-lot-write-rolls-back-native-stock-lots-posting-ledger-and-status");
            await Post(fault.AdjustmentId,retry);
            Assert(await db.Stock.Where(x=>x.WarehouseId==initial.WarehouseId&&x.ProductId==initial.ProductId).SumAsync(x=>x.Quantity)==9.5m);
            Pass("same-request-after-verified-rollback-can-commit-one-native-variance");
            var fraction=await Prepare(.03m,.01m);await Post(fraction.AdjustmentId,Guid.NewGuid());
            Assert(await db.Stock.Where(x=>x.WarehouseId==initial.WarehouseId&&x.ProductId==initial.ProductId).SumAsync(x=>x.Quantity)==.04m);
            Assert(await db.Database.SqlQuery<decimal>($"SELECT SUM(Quantity) AS Value FROM dbo.StockLotBalances WHERE WarehouseId={initial.WarehouseId} AND ProductId={initial.ProductId}").SingleAsync()==.04m);
            Pass("fractional-count-retains-two-decimal-places-through-both-stock-levels");
            string manualCode=code+"-MAN";
            int manual=(await db.Database.SqlQuery<int>($"""
                DECLARE @ids table(Id int);INSERT dbo.StockAdjustments(AdjustmentCode,WarehouseId,Reason,CreatedBy,Status) OUTPUT INSERTED.AdjustmentId INTO @ids
                VALUES({manualCode},{initial.WarehouseId},N'SYNTHETIC unsupported manual adjustment',{initial.FirstEmployee},'APPROVED');SELECT Id AS Value FROM @ids;
                """).ToArrayAsync()).Single();
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.StockAdjustmentDetails(AdjustmentId,ProductId,WarehouseId,LocationId,QuantityChange) VALUES({manual},{initial.ProductId},{initial.WarehouseId},{ordinaryLocation},.01)");
            await Reject(52305,manual,Guid.NewGuid());Pass("manual-tracked-adjustment-cannot-bypass-two-round-approval");
            Assert(!await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.WarehouseId={initial.WarehouseId} AND s.ProductId={initial.ProductId}
                    AND(s.Quantity<0 OR s.Quantity<>ISNULL((SELECT SUM(Quantity) FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId),0)))
                    OR EXISTS(SELECT 1 FROM dbo.StockLotBalances WHERE WarehouseId={initial.WarehouseId} AND ProductId={initial.ProductId} AND Quantity<0)
                    THEN 1 ELSE 0 END) AS Value
                """).SingleAsync());Pass("every-cell-and-lot-total-reconciles-without-negative-balances");completed=true;
        }
        catch(Exception e){Console.Error.WriteLine(e);}
        finally
        {
            if(restore)
            {
                try
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"""
                        SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int;
                        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                        IF @lock<0 THROW 53341,'Cannot lock count posting restoration.',1;
                        IF OBJECT_ID('dbo.TR_StockLotBalances_CountPostingFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockLotBalances_CountPostingFault;
                        UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode={code};
                        IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53342,'Another active SKU exists; do not alter it.',1;
                        IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                         ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                        IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                         THROW 53343,'Count posting activation guard restoration not verified.',1;
                        COMMIT;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                        """);restored=true;
                }
                catch(Exception e){Console.Error.WriteLine("ACTIVATION RESTORATION NOT VERIFIED: "+e.Message);}
            }
        }
        if(!completed||!restored){Console.Error.WriteLine("Count posting suite incomplete; preserve the copy and inspect before retrying.");return 1;}
        Pass("owned-SKU-disabled-and-trusted-activation-CHECK-restored");
        Console.WriteLine($"LOT-COUNT-POST-COMPLETE: {passed} SQL posting checks; synthetic direct seed, no HTTP/UI or real-world T07 acceptance.");return 0;
    }

    private static Task<string> StateAsync(WarehouseDbContext db,Fixture f)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT LocationId,Quantity,UpdatedAt FROM dbo.Stock WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId} ORDER BY LocationId FOR JSON PATH) AS Stock,
            (SELECT LocationId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),Version),2) AS Version FROM dbo.StockLotBalances WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId} ORDER BY LocationId,LotId FOR JSON PATH) AS Lots,
            (SELECT COUNT(*) FROM dbo.StockPostings) AS Postings,(SELECT COUNT(*) FROM dbo.CountLotPostings) AS LotPostings,(SELECT COUNT(*) FROM dbo.CountLotPostingLines) AS LotLines,
            (SELECT ISNULL(SUM(Held),0) FROM dbo.SalesReservations) AS Held,
            (SELECT StockCheckId,Status,ApprovedByEmployeeId,ReviewedAt FROM dbo.StockChecks WHERE WarehouseId={f.WarehouseId} ORDER BY StockCheckId FOR JSON PATH,INCLUDE_NULL_VALUES) AS Counts,
            (SELECT d.StockCheckDetailId,d.ActualQuantity,d.CountedByEmployeeId,d.CountedAt FROM dbo.StockCheckDetails d JOIN dbo.StockChecks c ON c.StockCheckId=d.StockCheckId
                WHERE c.WarehouseId={f.WarehouseId} ORDER BY d.StockCheckDetailId FOR JSON PATH,INCLUDE_NULL_VALUES) AS NativeCounts,
            (SELECT AdjustmentId,Status FROM dbo.StockAdjustments WHERE WarehouseId={f.WarehouseId} ORDER BY AdjustmentId FOR JSON PATH) AS Statuses
            FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();
}
