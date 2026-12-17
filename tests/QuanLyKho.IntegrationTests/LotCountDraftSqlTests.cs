using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

/// <summary>Unrun until SQL access is available. Own synthetic warehouse; committed audit is retained in a disposable copy.</summary>
internal static class LotCountDraftSqlTests
{
    internal sealed record Fixture(int ProductId,int CountId,int DetailId,int EmptyDetailId,int FirstEmployee,int SecondEmployee,int UnassignedEmployee,int WarehouseId,int LotA,int LotB);

    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_CountDraft_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh dedicated QuanLyKho_Integration_Lots_CountDraft_* copy with migrations through 021. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);
        string code="LCD-"+Guid.NewGuid().ToString("N")[..12];int passed=0;bool restoreRequired=false,restored=false,testsPassed=false;
        void Assert(bool ok){if(!ok)throw new Exception("Count draft SQL assertion failed.");}
        void Pass(string name)=>Console.WriteLine($"PASS LOT-COUNT-DRAFT-SQL-{++passed:D2} {name}");
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.LotCountObservations','U') IS NOT NULL
                    AND OBJECT_ID('dbo.TR_LotCountCommands_Phase','TR') IS NOT NULL
                    AND OBJECT_ID('dbo.TR_LotCountObservations_Complete','TR') IS NOT NULL
                    AND OBJECT_ID('dbo.TR_LotCountObservations_CountTestFault','TR') IS NULL
                    AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'LCD-%') THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Dedicated fresh copy through 021 and intact CHECK required. Inspect prior state; never replay a prior fixture.");
            restoreRequired=true;var f=await SeedAsync(connection,code);
            Console.WriteLine($"Count draft fixture retained: {code}; CountId={f.CountId}; WarehouseId={f.WarehouseId}; ProductId={f.ProductId}. SYNTHETIC ONLY, direct fixture seed, not PostStockDocument.");
            ClaimsPrincipal User(int employee)=>new(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(employee)),new(Access.PermissionClaim,Access.WarehouseRead),
                new(Access.PermissionClaim,Access.Count),new(Access.WarehouseClaim,Access.InvariantId(f.WarehouseId))],"sql-test"));
            var first=User(f.FirstEmployee);var second=User(f.SecondEmployee);
            async Task<LotCountDraftPreview> Preview()
            {await using var ctx=new WarehouseDbContext(options);return await new LotCountDraftService(ctx).PreviewAsync(first,f.CountId,default);}
            async Task<LotCountDraftResult> Capture(Guid request,LotCountDraftPreview p,string? source=null)
            {await using var ctx=new WarehouseDbContext(options);return await new LotCountDraftService(ctx).CaptureAsync(first,request,f.CountId,source??p.SourceVersion,p.PolicyVersion,p.WarehouseDate,default);}
            async Task<LotCountDraftResult> Save(Guid request,LotCountDraftPreview p,int detail,LotCountRound round,LotCountQuantity[] input,
                ClaimsPrincipal? actor=null,int? revision=null,string? source=null,string? policy=null,DateOnly? day=null)
            {
                await using var ctx=new WarehouseDbContext(options);
                return await new LotCountDraftService(ctx).SaveRoundAsync(actor??first,request,f.CountId,detail,round,revision??p.Revision,source??p.SourceVersion,
                    policy??p.PolicyVersion,day??p.WarehouseDate,input,default);
            }
            async Task<bool> Has(Guid request)=>await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.LotCountCommands WHERE RequestId={request}").SingleAsync()!=0;
            async Task Reject(string code,Guid request,Func<Task> action)
            {
                try{await action();}catch(LotCountValidationException error)when(error.Code==code){Assert(!await Has(request));return;}
                throw new Exception("Expected count draft rejection: "+code);
            }
            async Task Deny(Guid request,Func<Task> action)
            {
                try{await action();}catch(UnauthorizedAccessException){Assert(!await Has(request));return;}
                throw new Exception("Expected count draft authorization denial.");
            }
            LotCountQuantity[] quantities=[new(f.LotA,6),new(f.LotB,4)];LotCountQuantity[] empty=[new(null,0)];
            string before=await InvariantsAsync(db,f);
            var p=await Preview();Assert(!p.IsCaptured&&p.Revision==0&&p.Snapshot.Cells.Count==2&&p.Snapshot.Balances.Count==2);
            Assert(p.FirstCounts.Count==0&&p.SecondCounts.Count==0);Pass("preview-loads-entire-tracked-SKU-and-empty-cell");
            Guid capture=Guid.NewGuid();Assert(!(await Capture(capture,p)).AlreadySaved);
            var replay=await Capture(capture,p);Assert(replay.AlreadySaved&&replay.Revision==0);Pass("capture-and-same-intent-replay");
            try{await Capture(capture,p,new('C',64));throw new Exception("Expected request reuse.");}catch(LotCountValidationException error)when(error.Code=="REQUEST_REUSE"){}
            Guid duplicate=Guid.NewGuid();await Reject("CAPTURE_EXISTS",duplicate,()=>Capture(duplicate,p));Pass("capture-reuse-and-resnapshot-cannot-overwrite-audit");
            p=await Preview();Assert(p.IsCaptured);
            Guid bad=Guid.NewGuid();await Reject("ITEMS",bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,[quantities[0]]));
            bad=Guid.NewGuid();await Reject("REQUEST",bad,()=>Save(bad,p,f.EmptyDetailId,LotCountRound.First,[new(null,1)]));Pass("partial-cell-or-positive-empty-observation-leaves-no-command");
            bad=Guid.NewGuid();await Reject("STALE_REVISION",bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,quantities,revision:1));
            bad=Guid.NewGuid();await Reject("STALE_SOURCE",bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,quantities,source:new('C',64)));
            bad=Guid.NewGuid();await Reject("STALE_POLICY",bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,quantities,policy:new('0',16)));
            bad=Guid.NewGuid();await Reject("STALE_DAY",bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,quantities,day:p.WarehouseDate.AddDays(-1)));
            Pass("revision-source-policy-and-day-rejections-are-atomic");
            bad=Guid.NewGuid();await Deny(bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,quantities,actor:User(f.UnassignedEmployee)));
            var foreign=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(f.FirstEmployee)),new(Access.PermissionClaim,Access.Count),
                new(Access.PermissionClaim,Access.WarehouseRead),new(Access.WarehouseClaim,"2147483647")],"sql-test"));
            bad=Guid.NewGuid();await Deny(bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,quantities,actor:foreign));Pass("current-assignment-and-warehouse-claims-are-enforced");
            Guid fault=Guid.NewGuid();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_LotCountObservations_CountTestFault ON dbo.LotCountObservations AFTER INSERT AS THROW 53140,'SYNTHETIC count persistence fault.',1;");
            try
            {
                try{await Save(fault,p,f.DetailId,LotCountRound.First,quantities);throw new Exception("Expected synthetic SQL fault.");}
                catch(SqlException error)when(error.Number==53140){Assert(!await Has(fault));}
            }
            finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_LotCountObservations_CountTestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_LotCountObservations_CountTestFault;");}
            Pass("failure-after-command-and-observation-insert-rolls-back-both");
            Guid roundOne=Guid.NewGuid();Assert((await Save(roundOne,p,f.DetailId,LotCountRound.First,quantities)).Revision==1);p=await Preview();
            bad=Guid.NewGuid();await Reject("FIRST_INCOMPLETE",bad,()=>Save(bad,p,f.DetailId,LotCountRound.Second,quantities,actor:second));Pass("second-round-needs-first-count-of-every-cell-including-empty");
            bad=Guid.NewGuid();await Deny(bad,()=>Save(bad,p,f.DetailId,LotCountRound.First,quantities,actor:second));Pass("first-cell-cannot-be-overwritten-by-another-counter");
            Assert((await Save(Guid.NewGuid(),p,f.EmptyDetailId,LotCountRound.First,empty)).Revision==2);p=await Preview();
            // Replay must acknowledge its original revision, not the latest revision.
            replay=await Save(roundOne,p,f.DetailId,LotCountRound.First,quantities,revision:0);Assert(replay.AlreadySaved&&replay.Revision==1);
            Pass("two-first-cell-counts-and-old-revision-replay");
            bad=Guid.NewGuid();await Reject("SAME_COUNTER",bad,()=>Save(bad,p,f.DetailId,LotCountRound.Second,quantities));Pass("first-counter-cannot-perform-second-count");
            using(var gate=new SemaphoreSlim(0,2))
            {
                async Task<bool> Race(decimal a)
                {
                    await gate.WaitAsync();
                    try{await Save(Guid.NewGuid(),p,f.DetailId,LotCountRound.First,[new(f.LotA,a),new(f.LotB,10-a)]);return true;}
                    catch(LotCountValidationException error)when(error.Code=="STALE_REVISION"){return false;}
                }
                var left=Race(6);var right=Race(5);gate.Release(2);var outcomes=await Task.WhenAll(left,right);Assert(outcomes.Count(x=>x)==1);
            }
            p=await Preview();Assert(p.Revision==3);Pass("two-contexts-same-revision-have-exactly-one-winner");
            Guid secondRequest=Guid.NewGuid();Assert((await Save(secondRequest,p,f.DetailId,LotCountRound.Second,[new(f.LotA,7),new(f.LotB,3)],actor:second)).Revision==4);
            p=await Preview();bad=Guid.NewGuid();await Reject("FIRST_FROZEN",bad,()=>Save(bad,p,f.EmptyDetailId,LotCountRound.First,empty));
            bad=Guid.NewGuid();await Reject("SECOND_EXISTS",bad,()=>Save(bad,p,f.DetailId,LotCountRound.Second,quantities,actor:second));
            Pass("recount-freezes-first-round-and-cannot-be-replaced");
            Assert((await Save(Guid.NewGuid(),p,f.EmptyDetailId,LotCountRound.Second,empty,actor:second)).Revision==5);p=await Preview();
            Assert(p.FirstCounts.Count==3&&p.SecondCounts.Count==3&&p.SecondCounts.All(x=>x.EmployeeId==f.SecondEmployee&&x.FirstEmployeeId==f.FirstEmployee));
            Assert(p.SecondCounts.Single(x=>x.LotId==f.LotA).Quantity==7&&p.SecondCounts.Single(x=>x.LotId is null).Quantity==0);
            Assert(p.SecondCounts.All(x=>p.FirstCounts.Any(a=>a.StockCheckDetailId==x.StockCheckDetailId&&a.LotId==x.LotId&&a.Quantity==x.FirstQuantity&&a.RecordedAt==x.FirstRecordedAt)));
            Pass("both-rounds-and-explicit-empty-cell-audit-are-retained");
            foreach(string mutation in new[]{"UPDATE dbo.LotCountSnapshots SET SourceVersion=SourceVersion WHERE StockCheckId=@id;",
                "DELETE FROM dbo.LotCountObservations WHERE StockCheckId=@id;"})
            {
                try{await db.Database.ExecuteSqlRawAsync(mutation,new SqlParameter("@id",f.CountId));throw new Exception("Expected immutable audit rejection.");}
                catch(SqlException error)when(error.Number==52110){}
            }
            Pass("saved-snapshot-and-observations-cannot-be-mutated");
            Assert(await InvariantsAsync(db,f)==before);Pass("drafts-do-not-change-native-count-stock-postings-or-holds");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockLotBalances SET Quantity=Quantity WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId} AND LotId={f.LotA}");
            bad=Guid.NewGuid();await Reject("STALE_SOURCE",bad,()=>Save(bad,p,f.EmptyDetailId,LotCountRound.Second,empty,actor:second));
            replay=await Save(secondRequest,p,f.DetailId,LotCountRound.Second,[new(f.LotA,7),new(f.LotB,3)],actor:second,revision:3);
            Assert(replay.AlreadySaved&&replay.Revision==4);Pass("rowversion-only-drift-blocks-new-write-but-committed-replay-remains-acknowledged");
            testsPassed=true;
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
                            IF @lock<0 THROW 53141,'Cannot lock count activation guard restoration.',1;
                            IF OBJECT_ID('dbo.TR_LotCountObservations_CountTestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_LotCountObservations_CountTestFault;
                            UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode={code};
                            IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53142,'Another active test SKU exists; do not alter its state.',1;
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                                ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                            IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                                AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                                THROW 53143,'Activation guard restoration not verified.',1;
                            COMMIT;
                        END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                        """);
                    restored=true;
                }
                catch(Exception error){Console.Error.WriteLine("ACTIVATION RESTORATION NOT VERIFIED: "+error.Message);}
            }
        }
        if(!testsPassed||!restored){Console.Error.WriteLine("Suite incomplete; inspect the retained dedicated copy before any retry.");return 1;}
        Pass("owned-SKU-disabled-and-trusted-activation-CHECK-restored");
        Console.WriteLine($"LOT-COUNT-DRAFT-COMPLETE: {passed} SQL service checks. Synthetic direct fixture; no approval, posting, HTTP/UI or T07 acceptance claim.");return 0;
    }

    private static Task<string> InvariantsAsync(WarehouseDbContext db,Fixture f)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT s.LocationId,s.Quantity,s.UpdatedAt FROM dbo.Stock s WHERE s.ProductId={f.ProductId} ORDER BY s.LocationId FOR JSON PATH) AS Stock,
            (SELECT b.LocationId,b.LotId,b.Quantity FROM dbo.StockLotBalances b WHERE b.ProductId={f.ProductId} ORDER BY b.LocationId,b.LotId FOR JSON PATH) AS Lots,
            (SELECT COUNT_BIG(*) FROM dbo.StockPostings) AS PostingCount,
            (SELECT CONVERT(decimal(28,2),ISNULL(SUM(Held),0)) FROM dbo.SalesReservations) AS Held,
            (SELECT c.Status,c.EnforceRecount,c.ApprovedByEmployeeId,c.ReviewedAt FROM dbo.StockChecks c WHERE c.StockCheckId={f.CountId} FOR JSON PATH,INCLUDE_NULL_VALUES) AS NativeHead,
            (SELECT d.StockCheckDetailId,d.SystemQuantity,d.ActualQuantity,d.CountedByEmployeeId,d.CountedAt,d.SnapshotStockVersion
                FROM dbo.StockCheckDetails d WHERE d.StockCheckId={f.CountId} ORDER BY d.StockCheckDetailId FOR JSON PATH,INCLUDE_NULL_VALUES) AS NativeLines
            FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();

    internal static async Task<Fixture> SeedAsync(string connection,string code)
    {
        await using var sql=new SqlConnection(connection);await sql.OpenAsync();await using var cmd=sql.CreateCommand();cmd.CommandTimeout=90;cmd.Parameters.AddWithValue("@code",code);
        cmd.CommandText="""
            SET NOCOUNT ON;SET XACT_ABORT ON;
            IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]CountDraft[_]%'
                AND DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]CountApproval[_]%'
                AND DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]CountPosting[_]%'
                AND DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]TransferDraft[_]%'
                AND DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]TransferPosting[_]%'
                THROW 53145,'Count fixture requires a dedicated count service database.',1;
            BEGIN TRY
                BEGIN TRANSACTION;DECLARE @lock int,@w int,@area int,@shelf int,@loc int,@empty int,@e1 int,@e2 int,@e3 int,@p int,@a int,@b int,@count int,@d int,@ed int,
                    @unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),@utc datetime2=SYSUTCDATETIME();
                EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @lock<0 OR @unit IS NULL OR EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'LCD-%')
                    OR EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                    OR NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                        AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                    THROW 53144,'Fresh dedicated count fixture requirements not met.',1;
                INSERT dbo.Employees(EmployeeCode,FullName) VALUES(@code+'-1',N'SYNTHETIC first counter');SET @e1=SCOPE_IDENTITY();
                INSERT dbo.Employees(EmployeeCode,FullName) VALUES(@code+'-2',N'SYNTHETIC second counter');SET @e2=SCOPE_IDENTITY();
                INSERT dbo.Employees(EmployeeCode,FullName) VALUES(@code+'-3',N'SYNTHETIC unassigned counter');SET @e3=SCOPE_IDENTITY();
                INSERT dbo.Warehouses(WarehouseCode,WarehouseName) VALUES(@code,N'SYNTHETIC count service warehouse');SET @w=SCOPE_IDENTITY();
                INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES(@w,N'SYNTHETIC');SET @area=SCOPE_IDENTITY();
                INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES(@area,@w,@code);SET @shelf=SCOPE_IDENTITY();
                INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode) VALUES(@shelf,@w,@code+'-A');SET @loc=SCOPE_IDENTITY();
                INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode,IsQuarantine) VALUES(@shelf,@w,@code+'-Q',1);SET @empty=SCOPE_IDENTITY();
                INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES(@w,@e1),(@w,@e2);
                INSERT dbo.WarehouseOperations(WarehouseId,ReservationMode,RecountEnabled) VALUES(@w,0,1);
                INSERT dbo.WarehouseLotPolicies(WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,UpdatedBy)
                    VALUES(@w,N'SE Asia Standard Time',1,1,1,N'SYNTHETIC count test; not PO approval',@e1);
                INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES((SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@unit,@code,N'SYNTHETIC count fixture');SET @p=SCOPE_IDENTITY();
                INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired) VALUES(@p,1);
                INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
                    VALUES(NEWID(),@w,@p,1,@e1,10,0,0,0);
                INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) VALUES(@w,@loc,@p,10),(@w,@empty,@p,0);
                INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@p,N'A',DATEADD(day,365,CONVERT(date,@utc)),1);SET @a=SCOPE_IDENTITY();
                INSERT dbo.InventoryLots(ProductId,LotCode,ExpiryDate,IsVerified) VALUES(@p,N'B',DATEADD(day,366,CONVERT(date,@utc)),1);SET @b=SCOPE_IDENTITY();
                INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity) VALUES(@w,@loc,@p,@a,6),(@w,@loc,@p,@b,4);
                INSERT dbo.StockChecks(CheckCode,WarehouseId,Status,CreatedBy,EnforceRecount) VALUES(@code,@w,'COUNTING',@e1,1);SET @count=SCOPE_IDENTITY();
                INSERT dbo.StockCheckDetails(StockCheckId,ProductId,LocationId,WarehouseId,SystemQuantity,SnapshotStockVersion)
                    SELECT @count,@p,LocationId,@w,Quantity,UpdatedAt FROM dbo.Stock WHERE WarehouseId=@w AND ProductId=@p;
                SELECT @d=StockCheckDetailId FROM dbo.StockCheckDetails WHERE StockCheckId=@count AND LocationId=@loc;
                SELECT @ed=StockCheckDetailId FROM dbo.StockCheckDetails WHERE StockCheckId=@count AND LocationId=@empty;
                ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
                UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@p;
                COMMIT;SELECT @p,@count,@d,@ed,@e1,@e2,@e3,@w,@a,@b;
            END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
            """;
        await using var reader=await cmd.ExecuteReaderAsync();if(!await reader.ReadAsync())throw new Exception("Count fixture returned no identifiers.");
        return new(reader.GetInt32(0),reader.GetInt32(1),reader.GetInt32(2),reader.GetInt32(3),reader.GetInt32(4),reader.GetInt32(5),reader.GetInt32(6),reader.GetInt32(7),reader.GetInt32(8),reader.GetInt32(9));
    }
}
