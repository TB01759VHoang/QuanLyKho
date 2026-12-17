using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;
using Fixture=QuanLyKho.IntegrationTests.LotCountDraftSqlTests.Fixture;

namespace QuanLyKho.IntegrationTests;

/// <summary>Prepared native M/S posting checks on owned synthetic data. No settlement, role, HTTP/UI or T06 acceptance claim.</summary>
internal static class TransferLotPostingSqlTests
{
    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_TransferPosting_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh dedicated QuanLyKho_Integration_Lots_TransferPosting_* copy through 025. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);string code="LTP-"+Guid.NewGuid().ToString("N")[..12];
        int passed=0;bool restore=false,restored=false,complete=false;
        void Assert(bool ok){if(!ok)throw new Exception("Transfer posting SQL assertion failed.");}
        void Pass(string name)=>Console.WriteLine($"PASS LOT-TRANSFER-POST-SQL-{++passed:D2} {name}");
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.ApplyLotTransferPosting','P') IS NOT NULL
                 AND OBJECT_ID('dbo.TransferLotPostingLines','U') IS NOT NULL
                 AND OBJECT_ID('dbo.TR_TransferLotPostingLines_Complete','TR') IS NOT NULL
                 AND CHARINDEX('LOT-TRANSFER-PREPARE-025',OBJECT_DEFINITION(OBJECT_ID('dbo.PostStockDocument')))>0
                 AND CHARINDEX('LOT-TRANSFER-RECEIVE-GUARD-025',OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting')))>0
                 AND OBJECT_ID('dbo.TR_TransferLotPostingLines_TestFault','TR') IS NULL AND OBJECT_ID('dbo.TR_StockLotBalances_TransferPostingFault','TR') IS NULL
                 AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'LTP-%' OR ProductCode LIKE 'LTD-%' OR ProductCode LIKE 'LCD-%' OR ProductCode LIKE 'LCA-%' OR ProductCode LIKE 'LCP-%')
                 AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                 AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                  AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh inactive revised 025 copy required; inspect before retrying.");
            restore=true;Fixture f=await LotCountDraftSqlTests.SeedAsync(connection,code);
            int source=await db.StockCheckDetails.Where(x=>x.StockCheckDetailId==f.DetailId).Select(x=>x.LocationId).SingleAsync();
            int quarantine=await db.StockCheckDetails.Where(x=>x.StockCheckDetailId==f.EmptyDetailId).Select(x=>x.LocationId).SingleAsync();
            // Rebuild only this owned synthetic cohort, then use the real opening-verification procedure.
            // This is not evidence of real historical labels or the separate native import pipeline.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int,@unknown int,@opening uniqueidentifier=(SELECT RequestId FROM dbo.LotMigrationRuns WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId});
                EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @lock<0 THROW 53541,'Cannot lock synthetic opening reconstruction.',1;
                UPDATE dbo.ProductLotSettings SET TrackingEnabled=0 WHERE ProductId={f.ProductId};
                INSERT dbo.LotOpeningBalances(RequestId,WarehouseId,LocationId,ProductId,Quantity,StockUpdatedAt)
                 SELECT @opening,WarehouseId,LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId};
                INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified) VALUES({f.ProductId},N'__UNVERIFIED__',0);SET @unknown=SCOPE_IDENTITY();
                UPDATE dbo.StockLotBalances SET Quantity=0 WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId};
                INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity) VALUES({f.WarehouseId},{source},{f.ProductId},@unknown,10);
                COMMIT;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                """);
            foreach(var item in new[]{(f.LotA,"A",6m),(f.LotB,"B",4m)})
            {
                Guid opening=await db.Database.SqlQuery<Guid>($"SELECT RequestId AS Value FROM dbo.LotMigrationRuns WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId}").SingleAsync();
                byte[] version=await db.Database.SqlQuery<byte[]>($"SELECT b.Version AS Value FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId WHERE b.WarehouseId={f.WarehouseId} AND b.LocationId={source} AND b.ProductId={f.ProductId} AND l.IsVerified=0").SingleAsync();
                DateOnly? expiry=await db.Database.SqlQuery<DateOnly?>($"SELECT ExpiryDate AS Value FROM dbo.InventoryLots WHERE LotId={item.Item1}").SingleAsync();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    EXEC dbo.VerifyLotOpening @RequestId={Guid.NewGuid()},@MigrationRequestId={opening},@LocationId={source},@LotCode={item.Item2},
                     @ManufactureDate=NULL,@ExpiryDate={expiry},@Quantity={item.Item3},@ExpectedSourceVersion={version},@EmployeeId={f.FirstEmployee},@EvidenceNote=N'SYNTHETIC 025 opening verification; not real labels or PO approval';
                    """);
            }
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId={f.ProductId}");
            var places=(await db.Database.SqlQuery<Places>($"""
                DECLARE @shelf int=(SELECT ShelfId FROM dbo.WarehouseLocations WHERE LocationId={source}),@ordinary int,@w int,@area int,@s int,@loc int;
                INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode) VALUES(@shelf,{f.WarehouseId},{code+"-B"});SET @ordinary=SCOPE_IDENTITY();
                INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) VALUES({f.WarehouseId},@ordinary,{f.ProductId},0);
                INSERT dbo.Warehouses(WarehouseCode,WarehouseName) VALUES({code+"-D"},N'SYNTHETIC transfer destination');SET @w=SCOPE_IDENTITY();
                INSERT dbo.WarehouseAreas(WarehouseId,AreaName) VALUES(@w,N'SYNTHETIC');SET @area=SCOPE_IDENTITY();
                INSERT dbo.WarehouseShelves(AreaId,WarehouseId,ShelfCode) VALUES(@area,@w,{code+"-D"});SET @s=SCOPE_IDENTITY();
                INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,LocationCode) VALUES(@s,@w,{code+"-D"});SET @loc=SCOPE_IDENTITY();
                INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity) VALUES(@w,@loc,{f.ProductId},0);
                INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES(@w,{f.FirstEmployee}),(@w,{f.SecondEmployee});
                INSERT dbo.WarehouseOperations(WarehouseId,ReservationMode,RecountEnabled) VALUES(@w,0,1);
                INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
                 VALUES(NEWID(),@w,{f.ProductId},1,{f.FirstEmployee},0,0,0,0);
                SELECT @ordinary AS Ordinary,@w AS DestinationWarehouse,@loc AS DestinationLocation;
                """).ToArrayAsync()).Single();
            Console.WriteLine($"Synthetic transfer posting fixture {code}; ProductId={f.ProductId}; source={f.WarehouseId}; destination={places.DestinationWarehouse}. Retain the copy.");
            var user=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,Access.InvariantId(f.FirstEmployee)),new(Access.PermissionClaim,Access.WarehouseRead),
                new(Access.PermissionClaim,Access.Transfer),new(Access.WarehouseClaim,Access.InvariantId(f.WarehouseId)),new(Access.WarehouseClaim,Access.InvariantId(places.DestinationWarehouse))],"synthetic-sql"));
            int suffix=0;
            async Task<int> NewTransfer(bool ship=false,decimal quantity=.1m,int? fromLocation=null,int? toLocation=null)
            {
                int id=(await db.Database.SqlQuery<int>($"""
                    DECLARE @ids table(Id int);INSERT dbo.StockTransfers(TransferCode,FromWarehouseId,ToWarehouseId,CreatedBy,Status) OUTPUT INSERTED.TransferId INTO @ids
                     VALUES({code+"-"+(++suffix)},{f.WarehouseId},{(ship?places.DestinationWarehouse:f.WarehouseId)},{f.FirstEmployee},'APPROVED');SELECT Id AS Value FROM @ids;
                    """).ToArrayAsync()).Single();
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
                     VALUES({id},{f.WarehouseId},{(ship?places.DestinationWarehouse:f.WarehouseId)},{f.ProductId},{fromLocation??source},{toLocation??(ship?places.DestinationLocation:quarantine)},{quantity});
                    """);return id;
            }
            async Task<TransferLotDraftPreview> Draft(int id,int? lot=null)
            {
                await using var c=new WarehouseDbContext(options);var service=new TransferLotDraftService(c);var p=await service.PreviewAsync(user,id,default);
                TransferLotDraftInput[] input=p.Mode==TransferLotDraftMode.Ship?p.DispatchPlan!.Allocations.Select(x=>new TransferLotDraftInput(x.TransferDetailId,x.Lot.LotId,x.Quantity,x.BalanceVersion)).ToArray():
                    p.Lines.Select(x=>new TransferLotDraftInput(x.TransferDetailId,lot??f.LotA,x.Quantity,p.Balances.Single(b=>b.LocationId==x.FromLocationId&&b.Lot.LotId==(lot??f.LotA)).BalanceVersion)).ToArray();
                await service.SaveAsync(user,Guid.NewGuid(),p.Mode,id,p.Revision,p.SourceVersion,p.PolicyVersion,p.WarehouseDate,input,default);return p;
            }
            async Task Post(int id,Guid request,bool ship=false,int? employee=null)
            {
                await using var c=new WarehouseDbContext(options);var service=new StockPostingService(c);
                if(ship)await service.ShipTransferAsync(id,employee??f.FirstEmployee,f.WarehouseId,request,default);
                else await service.PostAsync("TRANSFER",id,employee??f.FirstEmployee,request,default);
            }
            async Task<string> State(){await using var c=new WarehouseDbContext(options);return await StateAsync(c,f,places.DestinationWarehouse);}
            async Task Reject(int expected,int id,Guid request,bool ship=false)
            {
                string before=await State();try{await Post(id,request,ship);throw new Exception("Expected SQL rejection "+expected);}
                catch(SqlException e)when(e.Number==expected){Assert(await State()==before);Assert(!await db.StockPostings.AnyAsync(x=>x.RequestId==request));}
            }
            async Task<decimal> Stock(int w)=>await db.Stock.Where(x=>x.WarehouseId==w&&x.ProductId==f.ProductId).SumAsync(x=>x.Quantity);
            int missing=await NewTransfer();await Reject(52505,missing,Guid.NewGuid());Pass("tracked-native-post-without-a-complete-current-draft-rolls-back");
            int move=await NewTransfer(quantity:.18m);await Draft(move);Guid moved=Guid.NewGuid();await Post(move,moved);
            Assert(await Stock(f.WarehouseId)==10&&await Stock(places.DestinationWarehouse)==0);
            Assert(await db.Database.SqlQuery<decimal>($"SELECT Quantity AS Value FROM dbo.StockLotBalances WHERE WarehouseId={f.WarehouseId} AND LocationId={quarantine} AND ProductId={f.ProductId} AND LotId={f.LotA}").SingleAsync()==.18m);
            Pass("native-internal-post-conserves-stock-and-stable-LotId-with-fractional-precision");
            string replay=await State();await Post(move,moved);Assert(await State()==replay);Pass("same-request-native-replay-does-not-repeat-either-stock-level-or-ledger");
            try{await Post(move,moved,employee:f.SecondEmployee);throw new Exception("Expected actor mismatch.");}catch(SqlException e)when(e.Number==51103){}
            Assert(await State()==replay);Pass("same-request-with-another-actor-is-rejected");
            await Reject(51105,move,Guid.NewGuid());Pass("fresh-request-cannot-post-a-completed-internal-move");
            foreach(bool line in new[]{false,true})
            {
                try
                {
                    if(line)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotPostingLines SET Quantity=Quantity WHERE TransferId={move}");
                    else await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotPostings SET WarehouseDate=WarehouseDate WHERE TransferId={move}");
                    throw new Exception("Expected immutable transfer audit.");
                }catch(SqlException e)when(e.Number==52515){}
            }
            Pass("posting-header-and-line-audits-are-immutable");
            int stale=await NewTransfer();await Draft(stale);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockLotBalances SET Quantity=Quantity WHERE WarehouseId={f.WarehouseId} AND LocationId={source} AND LotId={f.LotA}");
            await Reject(52510,stale,Guid.NewGuid());Pass("source-lot-rowversion-change-rejects-before-aggregate-posting");
            int native=await NewTransfer();await Draft(native);await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockTransferDetails SET Quantity=.11 WHERE TransferId={native}");
            await Reject(52506,native,Guid.NewGuid());Pass("native-edit-after-allocation-rejects-complete-frozen-context");
            int policy=await NewTransfer();await Draft(policy);await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET UpdatedAt=SYSUTCDATETIME() WHERE WarehouseId={f.WarehouseId}");
            await Reject(52507,policy,Guid.NewGuid());Pass("policy-rowversion-change-needs-a-fresh-transfer-draft");
            int heldMove=await NewTransfer();await Draft(heldMove);
            int hold=(await db.Database.SqlQuery<int>($"""
                DECLARE @customer int,@order int,@line int,@held decimal(18,2)=(SELECT SUM(EligibleQuantity) FROM dbo.LotEligibleBalances WHERE WarehouseId={f.WarehouseId} AND ProductId={f.ProductId});
                INSERT dbo.Customers(CustomerCode,CustomerName) VALUES({code+"-C"},N'SYNTHETIC transfer hold');SET @customer=SCOPE_IDENTITY();
                INSERT dbo.SalesOrders(OrderCode,CustomerId,WarehouseId,Status) VALUES({code+"-SO"},@customer,{f.WarehouseId},'APPROVED');SET @order=SCOPE_IDENTITY();
                INSERT dbo.SalesOrderDetails(SalesOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,{f.ProductId},@held,100);SET @line=SCOPE_IDENTITY();
                INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES(@line,@held);SELECT @line AS Value;
                """).ToArrayAsync()).Single();
            try{await Reject(52511,heldMove,Guid.NewGuid());}finally{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SalesReservations SET Held=0 WHERE SalesOrderDetailId={hold}");}
            Pass("new-holds-prevent-removing-eligible-units-into-quarantine");
            DateOnly? expiryA=await db.Database.SqlQuery<DateOnly?>($"SELECT ExpiryDate AS Value FROM dbo.InventoryLots WHERE LotId={f.LotA}").SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.InventoryLots SET ExpiryDate=CONVERT(date,DATEADD(day,-1,SYSUTCDATETIME())) WHERE LotId={f.LotA}");
            try
            {
                int expired=await NewTransfer(quantity:.01m);await Draft(expired);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SalesReservations SET Held=4.01 WHERE SalesOrderDetailId={hold}");
                try{await Post(expired,Guid.NewGuid());}finally{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SalesReservations SET Held=0 WHERE SalesOrderDetailId={hold}");}
                Assert(await Stock(f.WarehouseId)==10);
            }
            finally{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.InventoryLots SET ExpiryDate={expiryA} WHERE LotId={f.LotA}");}
            Pass("moving-ineligible-goods-to-quarantine-does-not-worsen-an-existing-hold-shortage");
            int ordinary=await NewTransfer(quantity:1,toLocation:places.Ordinary);await Draft(ordinary);await Post(ordinary,Guid.NewGuid());
            int counter=await NewTransfer(quantity:.07m,toLocation:places.Ordinary);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
                 VALUES({counter},{f.WarehouseId},{f.WarehouseId},{f.ProductId},{places.Ordinary},{source},.07);
                """);
            await Draft(counter);await Post(counter,Guid.NewGuid());
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.TransferLotPostingLines WHERE TransferId={counter}").SingleAsync()==2);
            Assert(await Stock(f.WarehouseId)==10);Pass("internal-counterflow-keeps-both-real-ledger-lines-despite-zero-net-stock");
            foreach(bool afterLot in new[]{false,true})
            {
                int fault=await NewTransfer();await Draft(fault);Guid retry=Guid.NewGuid();
                if(afterLot)await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_StockLotBalances_TransferPostingFault ON dbo.StockLotBalances AFTER UPDATE AS THROW 53540,'SYNTHETIC failure after transfer lot write.',1;");
                else await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_TransferLotPostingLines_TestFault ON dbo.TransferLotPostingLines AFTER INSERT AS THROW 53540,'SYNTHETIC failure after transfer audit.',1;");
                try{await Reject(53540,fault,retry);}
                finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_TransferLotPostingLines_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotPostingLines_TestFault;IF OBJECT_ID('dbo.TR_StockLotBalances_TransferPostingFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockLotBalances_TransferPostingFault;");}
                await Post(fault,retry);Assert(await Stock(f.WarehouseId)==10);
            }
            Pass("faults-after-ledger-and-lot-writes-roll-back-native-status-stock-lots-and-audit-before-same-request-retry");
            int one=await NewTransfer(),two=await NewTransfer();await Draft(one);await Draft(two);
            async Task<bool> Attempt(int id){try{await Post(id,Guid.NewGuid());return true;}catch(SqlException e)when(e.Number==52510){return false;}}
            var winners=await Task.WhenAll(Attempt(one),Attempt(two));Assert(winners.Count(x=>x)==1);Pass("concurrent-native-transfers-from-one-lot-version-have-one-winner");
            int changedFefo=await NewTransfer(ship:true);await Draft(changedFefo);
            DateOnly? expiryB=await db.Database.SqlQuery<DateOnly?>($"SELECT ExpiryDate AS Value FROM dbo.InventoryLots WHERE LotId={f.LotB}").SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.InventoryLots SET ExpiryDate=CONVERT(date,DATEADD(day,1,SYSUTCDATETIME())) WHERE LotId={f.LotB}");
            try{await Reject(52512,changedFefo,Guid.NewGuid(),true);}finally{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.InventoryLots SET ExpiryDate={expiryB} WHERE LotId={f.LotB}");}
            Pass("earlier-unselected-lot-invalidates-saved-global-FEFO-without-silent-reallocation");
            int ship=await NewTransfer(ship:true,quantity:1);await Draft(ship);Guid shipped=Guid.NewGuid();await Post(ship,shipped,true);
            Assert(await Stock(f.WarehouseId)==9&&await Stock(places.DestinationWarehouse)==0);
            Assert(await db.StockTransfers.Where(x=>x.TransferId==ship).Select(x=>x.Status).SingleAsync()=="IN_TRANSIT");
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.TransferLotPostingLines WHERE TransferId={ship} AND Mode='S' AND LotId={f.LotA}").SingleAsync()==1);
            Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.LotWarehouseAges WHERE WarehouseId={places.DestinationWarehouse} AND ProductId={f.ProductId}) THEN 1 ELSE 0 END) AS Value").SingleAsync());
            Pass("native-dispatch-debits-only-source-keeps-original-LotId-and-creates-no-destination-arrival-age");
            replay=await State();await Post(ship,shipped,true);Assert(await State()==replay);Pass("dispatch-request-replay-keeps-transit-and-destination-stock-unchanged");
            int shipLine=await db.StockTransferDetails.Where(x=>x.TransferId==ship).Select(x=>x.TransferDetailId).SingleAsync();
            foreach(bool loss in new[]{false,true})
            {
                string before=await State();Guid request=Guid.NewGuid();try
                {
                    await using var c=new WarehouseDbContext(options);
                    string json=System.Text.Json.JsonSerializer.Serialize(new[]{new{LineId=shipLine,Quantity=loss?0m:1m,LostQuantity=loss?1m:0m}});
                    await new StockPostingService(c).ReceiveTransferAsync(ship,f.FirstEmployee,places.DestinationWarehouse,request,json,"SYNTHETIC receipt guard",default);
                    throw new Exception("Expected unfinished settlement guard.");
                }catch(SqlException e)when(e.Number==51505){Assert(await State()==before);}
            }
            Pass("unfinished-tracked-settlement-is-blocked-for-both-arrival-and-loss-only-receipts");
            // BEGIN SOURCE-ADAPTER-TESTS: prepared only; never run against demo/main.
            var poster=new ClaimsPrincipal(new ClaimsIdentity(user.Claims.Append(new Claim(Access.PermissionClaim,Access.PostTransfer)),"source-adapter-sql"));
            var otherPoster=new ClaimsPrincipal(new ClaimsIdentity(poster.Claims.Where(x=>x.Type!=Access.EmployeeClaim)
                .Append(new Claim(Access.EmployeeClaim,Access.InvariantId(f.SecondEmployee))),"source-adapter-sql"));
            async Task<Guid> SourceDraft(int id)
            {
                await using var c=new WarehouseDbContext(options);var service=new TransferLotDraftService(c);
                var preview=await service.PreviewAsync(poster,id,default);Guid request=Guid.NewGuid();
                var input=preview.Mode==TransferLotDraftMode.Ship
                    ?preview.DispatchPlan!.Allocations.Select(x=>new TransferLotDraftInput(x.TransferDetailId,x.Lot.LotId,x.Quantity,x.BalanceVersion)).ToArray()
                    :preview.Lines.Select(x=>new TransferLotDraftInput(x.TransferDetailId,f.LotA,x.Quantity,
                        preview.Balances.Single(b=>b.LocationId==x.FromLocationId&&b.Lot.LotId==f.LotA).BalanceVersion)).ToArray();
                await service.SaveAsync(poster,request,preview.Mode,id,preview.Revision,preview.SourceVersion,preview.PolicyVersion,preview.WarehouseDate,input,default);
                return request;
            }
            async Task<TransferLotSourcePostingResult> SourcePost(int id,Guid request,ClaimsPrincipal? actor=null)
            {await using var c=new WarehouseDbContext(options);return await new TransferLotDraftService(c).PostAsync(actor??poster,request,id,default);}
            async Task<TransferLotSourceRequestStatus> SourceStatus(int id,Guid request,ClaimsPrincipal? actor=null)
            {await using var c=new WarehouseDbContext(options);return await new TransferLotDraftService(c).GetStatusAsync(actor??poster,request,id,default);}
            async Task SourceReject(string code,int id,Guid request,ClaimsPrincipal? actor=null)
            {
                string before=await State();try{await SourcePost(id,request,actor);throw new Exception("Expected source adapter rejection "+code);}
                catch(TransferLotValidationException error)when(error.Code==code){Assert(await State()==before);}
            }
            int adapterMove=await NewTransfer(quantity:.02m);Guid missingSource=Guid.NewGuid();string sourceBefore=await State();
            var missingSourceStatus=await SourceStatus(adapterMove,missingSource);
            Assert(missingSourceStatus.State==TransferLotSourceRequestState.Missing&&missingSourceStatus.Revision is null&&missingSourceStatus.PostingId is null&&missingSourceStatus.IntentHash is null&&await State()==sourceBefore);
            Guid adapterRequest=await SourceDraft(adapterMove);sourceBefore=await State();var savedSourceStatus=await SourceStatus(adapterMove,adapterRequest);
            string sourceIntentHash=await db.Database.SqlQuery<string>($"SELECT RequestHash AS Value FROM dbo.TransferLotDrafts WHERE RequestId={adapterRequest}").SingleAsync();
            Assert(savedSourceStatus.State==TransferLotSourceRequestState.Saved&&savedSourceStatus.Revision>0&&savedSourceStatus.PostingId is null&&savedSourceStatus.IntentHash==sourceIntentHash&&await State()==sourceBefore);
            Pass("source-adapter-missing-and-saved-status-do-not-mutate-stock-or-posting-audit");
            var adapterPosted=await SourcePost(adapterMove,adapterRequest);
            Assert(!adapterPosted.AlreadyPosted&&adapterPosted.RequestId==adapterRequest&&adapterPosted.Mode==TransferLotDraftMode.Move
                &&await db.Database.SqlQuery<Guid>($"SELECT DraftRequestId AS Value FROM dbo.TransferLotPostings WHERE PostingId={adapterPosted.PostingId}").SingleAsync()==adapterRequest);
            Pass("source-adapter-posts-internal-move-using-the-saved-guid");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET UpdatedAt=SYSUTCDATETIME() WHERE WarehouseId={f.WarehouseId}");
            sourceBefore=await State();var historicalStatus=await SourceStatus(adapterMove,adapterRequest);var historicalReplay=await SourcePost(adapterMove,adapterRequest);
            Assert(historicalStatus.State==TransferLotSourceRequestState.Posted&&historicalStatus.PostingId==adapterPosted.PostingId&&historicalStatus.IntentHash==sourceIntentHash
                &&historicalReplay.AlreadyPosted&&historicalReplay.PostingId==adapterPosted.PostingId&&await State()==sourceBefore);
            Pass("source-adapter-historical-status-and-replay-use-own-immutable-ledger-after-current-policy-change");
            int otherDocument=await NewTransfer(quantity:.01m);
            await SourceReject("REQUEST_REUSE",otherDocument,adapterRequest);await SourceReject("REQUEST_REUSE",adapterMove,adapterRequest,otherPoster);
            Pass("source-adapter-request-owned-by-other-document-or-actor-is-rejected");
            int adapterStale=await NewTransfer(quantity:.01m);Guid oldSource=await SourceDraft(adapterStale);_=await SourceDraft(adapterStale);
            await SourceReject("STALE_REVISION",adapterStale,oldSource);
            Assert(!await db.StockPostings.AnyAsync(x=>x.RequestId==oldSource));
            Pass("source-adapter-does-not-post-an-older-draft-revision");
            int adapterVersion=await NewTransfer(quantity:.01m);Guid versionRequest=await SourceDraft(adapterVersion);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockLotBalances SET Quantity=Quantity WHERE WarehouseId={f.WarehouseId} AND LocationId={source} AND LotId={f.LotA}");
            await SourceReject("STALE_SOURCE",adapterVersion,versionRequest);Assert(!await db.StockPostings.AnyAsync(x=>x.RequestId==versionRequest));
            Pass("source-adapter-current-lot-version-change-keeps-saved-intent-unposted");
            int adapterShip=await NewTransfer(ship:true,quantity:.02m);Guid dispatchRequest=await SourceDraft(adapterShip);
            decimal beforeSource=await Stock(f.WarehouseId),beforeDestination=await Stock(places.DestinationWarehouse);
            var sourceDispatch=await SourcePost(adapterShip,dispatchRequest);var dispatchStatus=await SourceStatus(adapterShip,dispatchRequest);
            Assert(!sourceDispatch.AlreadyPosted&&sourceDispatch.Mode==TransferLotDraftMode.Ship&&dispatchStatus.State==TransferLotSourceRequestState.Posted
                &&dispatchStatus.PostingId==sourceDispatch.PostingId&&await Stock(f.WarehouseId)==beforeSource-.02m&&await Stock(places.DestinationWarehouse)==beforeDestination
                &&await db.StockTransfers.Where(x=>x.TransferId==adapterShip).Select(x=>x.Status).SingleAsync()=="IN_TRANSIT");
            Pass("source-adapter-dispatch-removes-source-only-and-returns-posted-status");
            int adapterFault=await NewTransfer(quantity:.01m);Guid faultRequest=await SourceDraft(adapterFault);sourceBefore=await State();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_TransferLotPostingLines_TestFault ON dbo.TransferLotPostingLines AFTER INSERT AS THROW 53540,'SYNTHETIC source adapter outer transaction failure.',1;");
            try{try{await SourcePost(adapterFault,faultRequest);throw new Exception("Expected native source fault.");}catch(SqlException error)when(error.Number==53540)
                {Assert(await State()==sourceBefore&&!await db.StockPostings.AnyAsync(x=>x.RequestId==faultRequest));}}
            finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_TransferLotPostingLines_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotPostingLines_TestFault;");}
            var faultRetry=await SourcePost(adapterFault,faultRequest);Assert(!faultRetry.AlreadyPosted&&faultRetry.RequestId==faultRequest);
            Pass("source-adapter-sql-fault-rolls-back-outer-transaction-before-exact-request-retry");
            int adapterConcurrent=await NewTransfer(quantity:.01m);Guid concurrentRequest=await SourceDraft(adapterConcurrent);
            var concurrentSource=await Task.WhenAll(SourcePost(adapterConcurrent,concurrentRequest),SourcePost(adapterConcurrent,concurrentRequest));
            Assert(concurrentSource.Count(x=>x.AlreadyPosted)==1&&concurrentSource.Select(x=>x.PostingId).Distinct().Count()==1
                &&await db.StockPostings.CountAsync(x=>x.RequestId==concurrentRequest)==1);
            Pass("concurrent-source-adapter-same-guid-has-one-first-post-and-one-replay");
            sourceBefore=await State();try{await SourceStatus(move,moved);throw new Exception("Expected legacy native request without its own source draft to be unconfirmed.");}
            catch(TransferLotValidationException error)when(error.Code=="AUDIT"){Assert(await State()==sourceBefore);}
            Pass("source-adapter-status-missing-cannot-hide-native-post-without-own-draft");
            // END SOURCE-ADAPTER-TESTS.
            Assert(!await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.ProductId={f.ProductId} AND(s.Quantity<0
                 OR s.Quantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),b.Quantity)) FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId),0)))
                 OR EXISTS(SELECT 1 FROM dbo.StockLotBalances WHERE ProductId={f.ProductId} AND Quantity<0) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync());Pass("all-owned-cells-reconcile-and-no-native-or-lot-balance-is-negative");complete=true;
        }
        catch(Exception e){Console.Error.WriteLine(e);}
        finally
        {
            if(restore)try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int;
                    EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                    IF @lock<0 THROW 53541,'Cannot lock transfer posting restoration.',1;
                    IF OBJECT_ID('dbo.TR_TransferLotPostingLines_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotPostingLines_TestFault;
                    IF OBJECT_ID('dbo.TR_StockLotBalances_TransferPostingFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockLotBalances_TransferPostingFault;
                    UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode={code};
                    IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53542,'Another active SKU exists; leave it unchanged.',1;
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                     ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                     THROW 53543,'Trusted activation guard restoration not verified.',1;
                    COMMIT;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                    """);restored=true;
            }catch(Exception e){Console.Error.WriteLine("TRANSFER FIXTURE RESTORATION NOT VERIFIED: "+e.Message);}
        }
        if(!complete||!restored){Console.Error.WriteLine("Transfer posting suite incomplete; retain and inspect this copy before retrying.");return 1;}
        Pass("owned-SKU-disabled-and-trusted-activation-CHECK-restored");
        Console.WriteLine($"LOT-TRANSFER-POST-COMPLETE: {passed} synthetic M/S native posting checks. No settlement/role/HTTP/UI/T06 acceptance.");return 0;
    }
    private sealed record Places(int Ordinary,int DestinationWarehouse,int DestinationLocation);
    private static Task<string> StateAsync(WarehouseDbContext db,Fixture f,int destination)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT WarehouseId,LocationId,Quantity,UpdatedAt FROM dbo.Stock WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId FOR JSON PATH) AS Stock,
         (SELECT WarehouseId,LocationId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),Version),2) AS Version FROM dbo.StockLotBalances WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId,LotId FOR JSON PATH) AS Lots,
         (SELECT COUNT(*) FROM dbo.StockPostings) AS Postings,(SELECT COUNT(*) FROM dbo.TransferLotPostings) AS LotPostings,
         (SELECT COUNT(*) FROM dbo.TransferLotPostingLines) AS LotLines,(SELECT ISNULL(SUM(Held),0) FROM dbo.SalesReservations) AS Held,
         (SELECT TransferId,Status FROM dbo.StockTransfers WHERE FromWarehouseId={f.WarehouseId} ORDER BY TransferId FOR JSON PATH) AS Headers,
         (SELECT r.TransferReceiptId,r.TransferId,r.Note FROM dbo.TransferReceipts r JOIN dbo.StockTransfers t ON t.TransferId=r.TransferId WHERE t.FromWarehouseId={f.WarehouseId} ORDER BY r.TransferReceiptId FOR JSON PATH,INCLUDE_NULL_VALUES) AS Receipts,
         (SELECT d.TransferReceiptId,d.TransferDetailId,d.Quantity,d.LostQuantity FROM dbo.TransferReceiptDetails d JOIN dbo.TransferReceipts r ON r.TransferReceiptId=d.TransferReceiptId JOIN dbo.StockTransfers t ON t.TransferId=r.TransferId WHERE t.FromWarehouseId={f.WarehouseId} ORDER BY d.TransferReceiptId,d.TransferDetailId FOR JSON PATH) AS ReceiptLines,
         (SELECT WarehouseId,ProductId,LotId,ReceivedAt,HasOpeningCohort FROM dbo.LotWarehouseAges WHERE ProductId={f.ProductId} AND WarehouseId IN({f.WarehouseId},{destination}) ORDER BY WarehouseId,LotId FOR JSON PATH) AS Ages
         FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();
}
