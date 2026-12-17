using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;
using Fixture=QuanLyKho.IntegrationTests.LotCountDraftSqlTests.Fixture;

namespace QuanLyKho.IntegrationTests;

/// <summary>Dedicated synthetic approval tests; never full posting or HTTP/UI acceptance.</summary>
internal static class LotCountApprovalSqlTests
{
    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_CountApproval_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh dedicated QuanLyKho_Integration_Lots_CountApproval_* copy through 022. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);string code="LCA-"+Guid.NewGuid().ToString("N")[..12];
        int passed=0;bool restoreRequired=false,restored=false,testsPassed=false;
        void Assert(bool ok){if(!ok)throw new Exception("Count approval SQL assertion failed.");}
        void Pass(string name)=>Console.WriteLine($"PASS LOT-COUNT-APPROVAL-SQL-{++passed:D2} {name}");
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.LotCountApprovedLots','U') IS NOT NULL AND OBJECT_ID('dbo.LotCountApprovedProducts','U') IS NOT NULL
                    AND OBJECT_ID('dbo.TR_LotCountCommands_ApprovalSeal','TR') IS NOT NULL
                    AND OBJECT_ID('dbo.TR_StockChecks_LotApprovalTestFault','TR') IS NULL
                    AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'LCA-%' OR ProductCode LIKE 'LCD-%')
                    AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh dedicated 022 copy with trusted activation guard required. Inspect before retrying.");
            restoreRequired=true;var initial=await LotCountDraftSqlTests.SeedAsync(connection,code);
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({initial.WarehouseId},{initial.UnassignedEmployee})");
            Console.WriteLine($"Approval fixture retained: {code}; ProductId={initial.ProductId}; WarehouseId={initial.WarehouseId}. Direct synthetic seed, not posting acceptance.");
            ClaimsPrincipal User(int employee,string permission)=>new(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(employee)),
                new(Access.PermissionClaim,Access.WarehouseRead),new(Access.PermissionClaim,permission),new(Access.WarehouseClaim,Access.InvariantId(initial.WarehouseId))],"sql-test"));
            var first=User(initial.FirstEmployee,Access.Count);var second=User(initial.SecondEmployee,Access.Count);
            var reviewer=User(initial.UnassignedEmployee,Access.ApproveCount);
            async Task<LotCountApprovalPreview> Preview(Fixture f)
            {await using var ctx=new WarehouseDbContext(options);return await new LotCountDraftService(ctx).PreviewApprovalAsync(reviewer,f.CountId,default);}
            async Task<LotCountApprovalResult> Approve(Fixture f,Guid request,LotCountApprovalPreview p,ClaimsPrincipal? actor=null,
                int? revision=null,string? review=null,string reason="SYNTHETIC independent approval")
            {
                await using var ctx=new WarehouseDbContext(options);
                return await new LotCountDraftService(ctx).ApproveAsync(actor??reviewer,request,f.CountId,revision??p.RoundRevision,p.SourceVersion,review??p.ReviewVersion,
                    p.PolicyVersion,p.WarehouseDate,reason,default);
            }
            async Task Reject(string expected,Guid request,Func<Task> action)
            {
                try{await action();}catch(LotCountValidationException error)when(error.Code==expected)
                {
                    Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.LotCountApprovals WHERE RequestId={request}) THEN 1 ELSE 0 END) AS Value").SingleAsync());return;
                }
                throw new Exception("Expected approval rejection: "+expected);
            }
            async Task Prepare(Fixture f,decimal finalA,decimal finalB)
            {
                async Task<LotCountDraftPreview> Draft()
                {await using var ctx=new WarehouseDbContext(options);return await new LotCountDraftService(ctx).PreviewAsync(first,f.CountId,default);}
                var d=await Draft();
                await using(var ctx=new WarehouseDbContext(options))await new LotCountDraftService(ctx).CaptureAsync(first,Guid.NewGuid(),f.CountId,d.SourceVersion,d.PolicyVersion,d.WarehouseDate,default);
                foreach(var step in new[]{(f.DetailId,LotCountRound.First,new LotCountQuantity[]{new(f.LotA,6),new(f.LotB,4)},first),
                    (f.EmptyDetailId,LotCountRound.First,new LotCountQuantity[]{new(null,0)},first),
                    (f.DetailId,LotCountRound.Second,new LotCountQuantity[]{new(f.LotA,finalA),new(f.LotB,finalB)},second),
                    (f.EmptyDetailId,LotCountRound.Second,new LotCountQuantity[]{new(null,0)},second)})
                {
                    d=await Draft();await using var ctx=new WarehouseDbContext(options);
                    await new LotCountDraftService(ctx).SaveRoundAsync(step.Item4,Guid.NewGuid(),f.CountId,step.Item1,step.Item2,d.Revision,d.SourceVersion,d.PolicyVersion,d.WarehouseDate,step.Item3,default);
                }
            }
            async Task<Fixture> Clone(string suffix)
            {
                string name=code+suffix;
                int id=(await db.Database.SqlQuery<int>($"""
                    DECLARE @ids table(Id int);
                    INSERT dbo.StockChecks(CheckCode,WarehouseId,Status,CreatedBy,EnforceRecount) OUTPUT INSERTED.StockCheckId INTO @ids
                    VALUES({name},{initial.WarehouseId},'COUNTING',{initial.FirstEmployee},1);
                    SELECT Id AS Value FROM @ids;
                    """).ToArrayAsync()).Single();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.StockCheckDetails(StockCheckId,ProductId,LocationId,WarehouseId,SystemQuantity,SnapshotStockVersion)
                    SELECT {id},ProductId,LocationId,WarehouseId,Quantity,UpdatedAt FROM dbo.Stock WHERE WarehouseId={initial.WarehouseId} AND ProductId={initial.ProductId};
                    """);
                var ids=await db.StockCheckDetails.AsNoTracking().Where(x=>x.StockCheckId==id).ToArrayAsync();
                return initial with{CountId=id,DetailId=ids.Single(x=>x.SystemQuantity==10).StockCheckDetailId,EmptyDetailId=ids.Single(x=>x.SystemQuantity==0).StockCheckDetailId};
            }
            var f=initial;string physicalBefore=await PhysicalAsync(db,f);await Prepare(f,5,5);var p=await Preview(f);
            Assert(p.Plan.RequiresPosting&&p.Plan.NativeDeltaCount==0&&p.Plan.Lots.Deltas.Count==2);Pass("pure-lot-net-zero-review-requires-adjustment");
            Guid bad=Guid.NewGuid();await Reject("INDEPENDENT_REVIEW",bad,()=>Approve(f,bad,p,actor:User(f.FirstEmployee,Access.ApproveCount)));
            bad=Guid.NewGuid();await Reject("INDEPENDENT_REVIEW",bad,()=>Approve(f,bad,p,actor:User(f.SecondEmployee,Access.ApproveCount)));
            Pass("creator-first-and-second-counters-cannot-self-approve");
            bad=Guid.NewGuid();await Reject("STALE_REVISION",bad,()=>Approve(f,bad,p,revision:p.RoundRevision+1));
            bad=Guid.NewGuid();await Reject("STALE_REVIEW",bad,()=>Approve(f,bad,p,review:new('D',64)));Pass("stale-round-and-review-token-leave-no-approval");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET PolicyEvidence=N'SYNTHETIC policy revision for approval test' WHERE WarehouseId={f.WarehouseId}");
            bad=Guid.NewGuid();await Reject("STALE_POLICY",bad,()=>Approve(f,bad,p));p=await Preview(f);Pass("policy-change-between-preview-and-approval-is-blocked");
            Guid request=Guid.NewGuid();string before=await StateAsync(db,f);
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_StockChecks_LotApprovalTestFault ON dbo.StockChecks AFTER UPDATE AS THROW 53240,'SYNTHETIC approval fault after native updates.',1;");
            try
            {
                try{await Approve(f,request,p);throw new Exception("Expected native update fault.");}
                catch(SqlException error)when(error.Number==53240){Assert(await StateAsync(db,f)==before);}
            }
            finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_StockChecks_LotApprovalTestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockChecks_LotApprovalTestFault;");}
            Pass("fault-after-native-updates-rolls-back-approval-audit-adjustment-and-native-count");
            var result=await Approve(f,request,p);Assert(result.AdjustmentId.HasValue&&!result.ClosedWithoutPosting&&!result.AlreadyApproved);
            Assert(await db.StockAdjustmentDetails.CountAsync(x=>x.AdjustmentId==result.AdjustmentId)==0);
            Assert(await db.StockChecks.AnyAsync(x=>x.StockCheckId==f.CountId&&x.Status=="APPROVED"));Pass("net-zero-approval-keeps-header-without-fake-native-delta-lines");
            var replay=await Approve(f,request,p);Assert(replay.AlreadyApproved&&replay.AdjustmentId==result.AdjustmentId&&replay.RoundRevision==p.RoundRevision);
            try{await Approve(f,request,p,reason:"DIFFERENT INTENT");throw new Exception("Expected approval request reuse denial.");}
            catch(LotCountValidationException error)when(error.Code=="REQUEST_REUSE"){}
            Pass("same-request-replays-committed-result-and-changed-intent-is-rejected");
            bad=Guid.NewGuid();await Reject("APPROVAL_EXISTS",bad,()=>Approve(f,bad,p));Pass("new-request-cannot-create-second-approval-or-adjustment");
            try{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.LotCountApprovals SET Reason=Reason WHERE StockCheckId={f.CountId}");throw new Exception("Expected immutable approval.");}
            catch(SqlException error)when(error.Number==52213){}
            Pass("approval-audit-is-immutable");
            var unchanged=await Clone("-Z");await Prepare(unchanged,6,4);var z=await Preview(unchanged);
            var closed=await Approve(unchanged,Guid.NewGuid(),z);Assert(closed.ClosedWithoutPosting&&closed.AdjustmentId is null);
            Assert(await db.StockChecks.AnyAsync(x=>x.StockCheckId==unchanged.CountId&&x.Status=="CLOSED"));Pass("unchanged-count-closes-without-an-adjustment");
            var changed=await Clone("-D");await Prepare(changed,5,4);var d=await Preview(changed);Guid deltaRequest=Guid.NewGuid();var adjusted=await Approve(changed,deltaRequest,d);
            var line=await db.StockAdjustmentDetails.SingleAsync(x=>x.AdjustmentId==adjusted.AdjustmentId);
            Assert(line.QuantityChange==-1&&line.StockCheckDetailId==changed.DetailId);Pass("native-variance-is-linked-to-the-correct-approved-cell");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM dbo.StockAdjustmentDetails WHERE AdjustmentId={adjusted.AdjustmentId}");
            try{await Approve(changed,deltaRequest,d);throw new Exception("Expected missing native variance audit denial.");}
            catch(LotCountValidationException error)when(error.Code=="AUDIT"){}
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.StockAdjustmentDetails(AdjustmentId,StockCheckId,StockCheckDetailId,WarehouseId,LocationId,ProductId,QuantityChange)
                SELECT {adjusted.AdjustmentId},StockCheckId,StockCheckDetailId,WarehouseId,LocationId,ProductId,SecondQuantity-SystemQuantity
                FROM dbo.LotCountApprovedCells WHERE RequestId={deltaRequest} AND SecondQuantity<>SystemQuantity;
                """);
            Assert((await Approve(changed,deltaRequest,d)).AlreadyApproved);Pass("replay-rejects-a-missing-native-variance-line");
            var race=await Clone("-R");await Prepare(race,6,4);var r=await Preview(race);
            using(var gate=new SemaphoreSlim(0,2))
            {
                async Task<bool> Race(){await gate.WaitAsync();try{await Approve(race,Guid.NewGuid(),r);return true;}
                    catch(LotCountValidationException error)when(error.Code=="APPROVAL_EXISTS"){return false;}}
                var left=Race();var right=Race();gate.Release(2);var outcomes=await Task.WhenAll(left,right);Assert(outcomes.Count(x=>x)==1);
            }
            Pass("two-approval-contexts-have-exactly-one-winner");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockCheckDetails SET ActualQuantity=ActualQuantity+.01 WHERE StockCheckDetailId={f.DetailId}");
            try{await Approve(f,request,p);throw new Exception("Expected receipt audit drift denial.");}catch(LotCountValidationException error)when(error.Code=="AUDIT"){}
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE d SET ActualQuantity=a.SecondQuantity FROM dbo.StockCheckDetails d JOIN dbo.LotCountApprovedCells a ON a.StockCheckDetailId=d.StockCheckDetailId
                WHERE a.RequestId={request} AND d.StockCheckDetailId={f.DetailId};
                """);
            Assert((await Approve(f,request,p)).AlreadyApproved);Pass("replay-checks-native-audit-completeness-before-acknowledging");
            bool stockUnchanged=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN (SELECT SUM(Quantity) FROM dbo.Stock WHERE ProductId={f.ProductId})=10
                    AND(SELECT SUM(Quantity) FROM dbo.StockLotBalances WHERE ProductId={f.ProductId})=10
                    AND NOT EXISTS(SELECT 1 FROM dbo.StockPostings posting JOIN dbo.StockAdjustments adj ON adj.AdjustmentId=posting.AdjustmentId
                        WHERE adj.WarehouseId={f.WarehouseId}) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            Assert(stockUnchanged&&await PhysicalAsync(db,f)==physicalBefore);Pass("approvals-do-not-post-or-change-physical-stock");testsPassed=true;
        }
        catch(Exception error){Console.Error.WriteLine(error);}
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
                            IF @lock<0 THROW 53241,'Cannot lock approval fixture restoration.',1;
                            IF OBJECT_ID('dbo.TR_StockChecks_LotApprovalTestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockChecks_LotApprovalTestFault;
                            UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode={code};
                            IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53242,'Another active SKU exists; do not alter it.',1;
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                                ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                                AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0) THROW 53243,'Activation guard restoration not verified.',1;
                            COMMIT;
                        END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                        """);restored=true;
                }
                catch(Exception error){Console.Error.WriteLine("ACTIVATION RESTORATION NOT VERIFIED: "+error.Message);}
            }
        }
        if(!testsPassed||!restored){Console.Error.WriteLine("Approval suite incomplete. Preserve this copy and inspect before retrying.");return 1;}
        Pass("owned-SKU-disabled-and-trusted-activation-guard-restored");
        Console.WriteLine($"LOT-COUNT-APPROVAL-COMPLETE: {passed} SQL approval checks. No posting, HTTP/UI or T07 acceptance claim.");return 0;
    }

    private static Task<string> PhysicalAsync(WarehouseDbContext db,Fixture f)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock WHERE WarehouseId={f.WarehouseId} ORDER BY LocationId,ProductId FOR JSON PATH) AS Stock,
            (SELECT LocationId,ProductId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),Version),2) AS Version FROM dbo.StockLotBalances
                WHERE WarehouseId={f.WarehouseId} ORDER BY LocationId,ProductId,LotId FOR JSON PATH) AS Lots,
            (SELECT COUNT(*) FROM dbo.StockPostings posting JOIN dbo.StockAdjustments adj ON adj.AdjustmentId=posting.AdjustmentId WHERE adj.WarehouseId={f.WarehouseId}) AS Postings,
            (SELECT ISNULL(SUM(r.Held),0) FROM dbo.SalesReservations r JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId
                JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId WHERE o.WarehouseId={f.WarehouseId}) AS Held
            FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();

    private static Task<string> StateAsync(WarehouseDbContext db,Fixture f)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT Status,ApprovedByEmployeeId,ReviewedAt FROM dbo.StockChecks WHERE StockCheckId={f.CountId} FOR JSON PATH,INCLUDE_NULL_VALUES) AS Head,
            (SELECT StockCheckDetailId,ActualQuantity,CountedByEmployeeId,CountedAt FROM dbo.StockCheckDetails WHERE StockCheckId={f.CountId} ORDER BY StockCheckDetailId FOR JSON PATH,INCLUDE_NULL_VALUES) AS Lines,
            (SELECT r.* FROM dbo.StockCheckRecounts r JOIN dbo.StockCheckDetails d ON d.StockCheckDetailId=r.StockCheckDetailId WHERE d.StockCheckId={f.CountId} ORDER BY r.StockCheckDetailId FOR JSON PATH) AS Recounts,
            (SELECT COUNT(*) FROM dbo.StockAdjustments WHERE StockCheckId={f.CountId}) AS Adjustments,
            (SELECT COUNT(*) FROM dbo.LotCountApprovals WHERE StockCheckId={f.CountId}) AS Approvals,
            (SELECT COUNT(*) FROM dbo.LotCountApprovedCells WHERE StockCheckId={f.CountId}) AS Cells,
            (SELECT COUNT(*) FROM dbo.LotCountApprovedLots WHERE StockCheckId={f.CountId}) AS Lots
            ,(SELECT COUNT(*) FROM dbo.LotCountApprovedProducts WHERE StockCheckId={f.CountId}) AS Policies
            FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();
}
