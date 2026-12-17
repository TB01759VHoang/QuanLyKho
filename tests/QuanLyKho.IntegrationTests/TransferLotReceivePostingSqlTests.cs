using System.Security.Claims;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

/// <summary>Prepared native import/ship/receive checks on synthetic owned data. No HTTP/UI/role/real-world acceptance.</summary>
internal static class TransferLotReceivePostingSqlTests
{
    private sealed record Root(int FromWarehouseId,int ToWarehouseId,int FromLocationId,int ToLocationId,int Manager,int UntrackedProductId);
    private sealed record Owned(int ProductId,int ImportId,int Receiver);
    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_ReceivePosting_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a fresh QuanLyKho_Integration_Lots_ReceivePosting_* restore of completed 025 source plus inactive 026/027, never the faulted 026 suite copy. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;await using var db=new WarehouseDbContext(options);
        string code="RSP-"+Guid.NewGuid().ToString("N")[..12];int passed=0;bool restore=false,restored=false,complete=false;Owned? owned=null;Root? root=null;
        void Assert(bool ok){if(!ok)throw new Exception("Receipt native posting SQL assertion failed.");}
        void Pass(string name)=>Console.WriteLine($"PASS LOT-RECEIVE-POST-SQL-{++passed:D2} {name}");
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.ApplyLotTransferReceivePosting','P') IS NOT NULL AND OBJECT_ID('dbo.LotTransferTransit','V') IS NOT NULL
                 AND CHARINDEX('LOT-TRANSFER-RECEIVE-027',OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting')))>0
                 AND CHARINDEX('LOT-TRANSFER-ARRIVAL-AGE-027',OBJECT_DEFINITION(OBJECT_ID('dbo.LotWarehouseAges')))>0
                 AND NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDrafts) AND NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostings)
                 AND OBJECT_ID('dbo.TR_TransferLotReceivePostingLines_TestFault','TR') IS NULL AND OBJECT_ID('dbo.TR_StockLotBalances_ReceivePostingFault','TR') IS NULL
                 AND NOT EXISTS(SELECT 1 FROM dbo.Products WHERE ProductCode LIKE 'RSP-%')
                 AND NOT EXISTS(SELECT 1 FROM dbo.Employees WHERE EmployeeCode LIKE 'RSP-%' OR EmployeeCode LIKE 'LRD-%')
                 AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                 AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                 THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh inactive 027 source restore, intact guards and no earlier receipt fixture required; inspect before retrying.");
            var roots=await db.Database.SqlQuery<Root>($"""
                SELECT s.FromWarehouseId,s.ToWarehouseId,l.FromLocationId,l.ToLocationId,p.PostedBy AS Manager,l.ProductId AS UntrackedProductId
                FROM dbo.TransferLotPostings s JOIN dbo.StockPostings p ON p.PostingId=s.PostingId AND p.IsTransferDispatch=1
                 JOIN dbo.TransferLotPostingLines l ON l.PostingId=s.PostingId JOIN dbo.Products product ON product.ProductId=l.ProductId
                 JOIN dbo.Warehouses src ON src.WarehouseId=s.FromWarehouseId AND src.IsActive=1 JOIN dbo.Warehouses dst ON dst.WarehouseId=s.ToWarehouseId AND dst.IsActive=1
                 JOIN dbo.WarehouseLocations sl ON sl.LocationId=l.FromLocationId AND sl.IsActive=1 AND sl.IsQuarantine=0
                 JOIN dbo.WarehouseLocations dl ON dl.LocationId=l.ToLocationId AND dl.IsActive=1 AND dl.IsQuarantine=0
                 JOIN dbo.Employees actor ON actor.EmployeeId=p.PostedBy AND actor.IsActive=1
                 JOIN dbo.Stock balance ON balance.WarehouseId=s.FromWarehouseId AND balance.LocationId=l.FromLocationId AND balance.ProductId=l.ProductId AND balance.Quantity>=1
                WHERE s.Mode='S' AND product.ProductCode LIKE 'LTP-%' AND product.IsActive=1 AND l.Quantity=1
                 AND EXISTS(SELECT 1 FROM dbo.WarehouseEmployees assignment WHERE assignment.EmployeeId=p.PostedBy AND assignment.WarehouseId=s.FromWarehouseId)
                 AND EXISTS(SELECT 1 FROM dbo.WarehouseEmployees assignment WHERE assignment.EmployeeId=p.PostedBy AND assignment.WarehouseId=s.ToWarehouseId)
                 AND(SELECT COUNT(*) FROM dbo.TransferLotPostingLines source WHERE source.PostingId=s.PostingId)=1
                 AND NOT EXISTS(SELECT 1 FROM dbo.WarehouseLotPolicies policy WHERE policy.WarehouseId=s.ToWarehouseId)
                """).ToArrayAsync();
            if(roots.Length!=1)throw new Exception("One completed-025 synthetic source/destination scope with available untracked product is required; do not substitute live warehouses.");
            var f=roots.Single();root=f;restore=true;
            var setup=(await db.Database.SqlQuery<Owned>($"""
                SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int,@product int,@receiver int,@order int,@line int,@import int,@detail int,@check int,
                 @supplier int=(SELECT TOP(1) SupplierId FROM dbo.Suppliers ORDER BY SupplierId),@unit int=(SELECT TOP(1) UnitId FROM dbo.Units ORDER BY UnitId),@draft uniqueidentifier=NEWID(),
                 @day date=CONVERT(date,SYSUTCDATETIME() AT TIME ZONE 'UTC' AT TIME ZONE 'SE Asia Standard Time');
                IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]ReceivePosting[_]%' OR @supplier IS NULL OR @unit IS NULL THROW 53841,'Dedicated receipt posting fixture requirements missing.',1;
                EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @lock<0 THROW 53841,'Cannot lock owned native import fixture.',1;
                INSERT dbo.Products(CategoryId,UnitId,ProductCode,ProductName) VALUES((SELECT CategoryId FROM dbo.Products WHERE ProductCode='QA-PROD'),@unit,{code},N'SYNTHETIC 027 native import/ship/receive');SET @product=SCOPE_IDENTITY();
                INSERT dbo.ProductLotSettings(ProductId,ExpiryRequired) VALUES(@product,1);
                INSERT dbo.LotMigrationRuns(RequestId,WarehouseId,ProductId,ExpiryRequired,PreparedBy,PhysicalQuantity,HeldQuantity,OutboundTransit,InboundTransit)
                 VALUES(NEWID(),{f.FromWarehouseId},@product,1,{f.Manager},0,0,0,0),(NEWID(),{f.ToWarehouseId},@product,1,{f.Manager},0,0,0,0);
                INSERT dbo.Employees(EmployeeCode,FullName) VALUES({code},N'SYNTHETIC destination-only receiver');SET @receiver=SCOPE_IDENTITY();
                INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({f.ToWarehouseId},@receiver);
                INSERT dbo.WarehouseLotPolicies(WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,UpdatedBy)
                 VALUES({f.ToWarehouseId},N'SE Asia Standard Time',1,1,1,N'SYNTHETIC receipt posting policy; not PO approval',@receiver);
                INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES({code+"-PO"},@supplier,{f.FromWarehouseId},'APPROVED');SET @order=SCOPE_IDENTITY();
                INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) VALUES(@order,@product,10,100);SET @line=SCOPE_IDENTITY();
                INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status) VALUES({code+"-I"},@order,{f.FromWarehouseId},@supplier,{f.Manager},'CHECKING');SET @import=SCOPE_IDENTITY();
                INSERT dbo.ImportDetails(ImportId,PurchaseOrderId,OrderDetailId,ProductId,WarehouseId,LocationId,Quantity,UnitCost) VALUES(@import,@order,@line,@product,{f.FromWarehouseId},{f.FromLocationId},10,100);SET @detail=SCOPE_IDENTITY();
                INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES(@import,{f.Manager},'PASS');SET @check=SCOPE_IDENTITY();
                INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity) VALUES(@check,@import,@detail,10,0);
                INSERT dbo.LotReceiptDrafts(RequestId,ImportId,WarehouseId,ImportCheckId,Revision,ExpectedRevision,EmployeeId,RequestHash,LineCount)
                 VALUES(@draft,@import,{f.FromWarehouseId},@check,1,0,{f.Manager},REPLICATE('A',64),2);
                INSERT dbo.LotReceiptDraftLines(RequestId,ImportId,WarehouseId,ImportDetailId,ProductId,LotCode,ExpiryDate,GoodLocationId,GoodQuantity,BadQuantity,UnitFactor,ApprovedUnitPrice)
                 VALUES(@draft,@import,{f.FromWarehouseId},@detail,@product,{code+"-A"},DATEADD(day,30,@day),{f.FromLocationId},6,0,1,100),
                       (@draft,@import,{f.FromWarehouseId},@detail,@product,{code+"-B"},DATEADD(day,60,@day),{f.FromLocationId},4,0,1,100);
                ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId=@product;
                COMMIT;SELECT @product AS ProductId,@import AS ImportId,@receiver AS Receiver;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                """).ToArrayAsync()).Single();owned=setup;
            await using(var c=new WarehouseDbContext(options))await new StockPostingService(c).PostAsync("IMPORT",setup.ImportId,f.Manager,Guid.NewGuid(),default);
            int transfer=(await db.Database.SqlQuery<int>($"""
                DECLARE @ids table(Id int);INSERT dbo.StockTransfers(TransferCode,FromWarehouseId,ToWarehouseId,CreatedBy,Status) OUTPUT INSERTED.TransferId INTO @ids
                 VALUES({code+"-S"},{f.FromWarehouseId},{f.ToWarehouseId},{f.Manager},'APPROVED');SELECT Id AS Value FROM @ids;
                """).ToArrayAsync()).Single();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.StockTransferDetails(TransferId,FromWarehouseId,ToWarehouseId,ProductId,FromLocationId,ToLocationId,Quantity)
                 VALUES({transfer},{f.FromWarehouseId},{f.ToWarehouseId},{setup.ProductId},{f.FromLocationId},{f.ToLocationId},10),
                       ({transfer},{f.FromWarehouseId},{f.ToWarehouseId},{f.UntrackedProductId},{f.FromLocationId},{f.ToLocationId},1);
                """);
            ClaimsPrincipal User(bool manager=false)=>new(new ClaimsIdentity(new[]{new Claim(Access.EmployeeClaim,Access.InvariantId(manager?f.Manager:setup.Receiver)),new(Access.PermissionClaim,Access.WarehouseRead),
                new(Access.PermissionClaim,manager?Access.PostTransfer:Access.Receive),new(Access.WarehouseClaim,Access.InvariantId(f.ToWarehouseId))}
                .Concat(manager?new[]{new Claim(Access.WarehouseClaim,Access.InvariantId(f.FromWarehouseId))}:Array.Empty<Claim>()),"synthetic-sql"));
            var manager=User(true);var clerk=User();
            await using(var c=new WarehouseDbContext(options))
            {
                var service=new TransferLotDraftService(c);var p=await service.PreviewAsync(manager,transfer,default);
                await service.SaveAsync(manager,Guid.NewGuid(),TransferLotDraftMode.Ship,transfer,p.Revision,p.SourceVersion,p.PolicyVersion,p.WarehouseDate,
                    p.DispatchPlan!.Allocations.Select(x=>new TransferLotDraftInput(x.TransferDetailId,x.Lot.LotId,x.Quantity,x.BalanceVersion)).ToArray(),default);
            }
            await using(var c=new WarehouseDbContext(options))await new StockPostingService(c).ShipTransferAsync(transfer,f.Manager,f.FromWarehouseId,Guid.NewGuid(),default);
            async Task<decimal> Stock(int warehouse,int? product=null)=>await db.Stock.Where(x=>x.WarehouseId==warehouse&&x.ProductId==(product??setup.ProductId)).Select(x=>x.Quantity).SumAsync();
            Assert(await Stock(f.FromWarehouseId)==0&&await Stock(f.ToWarehouseId)==0);
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.LotWarehouseAges WHERE WarehouseId={f.FromWarehouseId} AND ProductId={setup.ProductId} AND HasOpeningCohort=0").SingleAsync()==2);
            Pass("owned-native-import-ten-and-mixed-native-ship-ten-establish-real-import-provenance");
            async Task<string> State(){await using var c=new WarehouseDbContext(options);return await StateAsync(c,setup.ProductId,transfer);}
            async Task<TransferLotReceiveDraftPreview> Preview(bool asManager=false)
            {await using var c=new WarehouseDbContext(options);return await new TransferLotReceiveDraftService(c).PreviewAsync(asManager?manager:clerk,transfer,default);}
            const string note="SYNTHETIC 027 controlled receipt";
            async Task<Guid> Save(decimal quantity,decimal lost=0,bool includeUntracked=false,bool asManager=false)
            {
                string before=await State();var p=await Preview(asManager);var native=new List<TransferLotNativeReceiveInput>();var lots=new List<TransferLotReceiveInput>();
                if(quantity+lost>0)native.Add(new(p.Lines.Single(x=>x.IsTracked).TransferDetailId,quantity,lost));
                if(includeUntracked){var n=p.Lines.Single(x=>!x.IsTracked);native.Add(new(n.TransferDetailId,p.NativeProgress.Single(x=>x.TransferDetailId==n.TransferDetailId).Pending,0));}
                decimal q=quantity,l=lost;
                foreach(var o in p.Origins.OrderBy(x=>x.Lot.ExpiryDate).ThenBy(x=>x.ShipmentItemId))
                {
                    decimal available=o.Quantity-p.Settlements.Where(x=>x.ShipmentItemId==o.ShipmentItemId).Sum(x=>x.Quantity+x.LostQuantity),received=Math.Min(q,available);
                    q-=received;available-=received;decimal missing=Math.Min(l,available);l-=missing;if(received+missing>0)lots.Add(new(o.ShipmentItemId,received,missing));
                }
                Assert(q==0&&l==0);Guid request=Guid.NewGuid();await using var c=new WarehouseDbContext(options);
                await new TransferLotReceiveDraftService(c).SaveAsync(asManager?manager:clerk,request,transfer,p.Revision,p.SourceVersion,p.PolicyVersion,p.WarehouseDate,native,lots,note,default);
                Assert(await State()==before);return request;
            }
            async Task<TransferLotReceivePostingResult> Post(Guid request,bool asManager=false)
            {await using var c=new WarehouseDbContext(options);return await new TransferLotReceiveDraftService(c).PostAsync(asManager?manager:clerk,request,transfer,default);}
            async Task Reject(string error,Guid request)
            {string before=await State();try{await Post(request);throw new Exception("Expected posting validation "+error);}catch(TransferLotValidationException e)when(e.Code==error){Assert(await State()==before);}}
            async Task<TransferLotReceiveRequestStatus> ReadStatus(Guid request,bool asManager=false)
            {await using var c=new WarehouseDbContext(options);return await new TransferLotReceiveDraftService(c).GetStatusAsync(asManager?manager:clerk,request,transfer,default);}
            int trackedLine=await db.StockTransferDetails.Where(x=>x.TransferId==transfer&&x.ProductId==setup.ProductId).Select(x=>x.TransferDetailId).SingleAsync();
            async Task DirectReject(int error,Guid request,decimal quantity)
            {
                string before=await State();try
                {
                    await using var c=new WarehouseDbContext(options);await new StockPostingService(c).ReceiveTransferAsync(transfer,setup.Receiver,f.ToWarehouseId,request,
                        JsonSerializer.Serialize(new[]{new{LineId=trackedLine,Quantity=quantity,LostQuantity=0m}}),note,default);throw new Exception("Expected SQL rejection "+error);
                }catch(SqlException e)when(e.Number==error){Assert(await State()==before);Assert(!await db.StockPostings.AnyAsync(x=>x.RequestId==request));}
            }
            string beforeStatus=await State();var missing=await ReadStatus(Guid.NewGuid());
            Assert(missing.State==TransferLotReceiveRequestState.Missing&&missing.Revision is null&&missing.PostingId is null&&missing.TransferReceiptId is null&&await State()==beforeStatus);
            Pass("missing-request-status-is-verified-under-current-destination-authority-without-mutation");
            Guid first=await Save(9);beforeStatus=await State();var savedStatus=await ReadStatus(first);
            Assert(savedStatus.RequestId==first&&savedStatus.TransferId==transfer&&savedStatus.State==TransferLotReceiveRequestState.Saved&&savedStatus.Revision>0&&savedStatus.PostingId is null&&await State()==beforeStatus);
            Pass("saved-request-status-verifies-sealed-payload-without-native-receipt-or-stock-change");
            var result=await Post(first);Assert(!result.AlreadyPosted&&await Stock(f.ToWarehouseId)==9&&await Stock(f.FromWarehouseId)==0);
            Assert(await db.Database.SqlQuery<decimal>($"SELECT SUM(Pending) AS Value FROM dbo.LotTransferTransit WHERE TransferId={transfer}").SingleAsync()==1);
            Pass("T06-native-receive-nine-of-ten-adds-nine-only-at-destination-and-leaves-one-of-original-lots");
            string stable=await State();Assert((await Post(first)).AlreadyPosted&&await State()==stable);Pass("same-request-replay-leaves-stock-transit-age-native-and-lot-audit-unchanged");
            try{await ReadStatus(first,true);throw new Exception("Expected status request owner conflict.");}catch(TransferLotValidationException e)when(e.Code=="REQUEST_REUSE"){}
            Assert(await State()==stable);Pass("another-actor-cannot-use-status-to-read-or-adopt-a-receipt-request");
            try{await Post(first,true);throw new Exception("Expected actor reuse.");}catch(TransferLotValidationException e)when(e.Code=="REQUEST_REUSE"){}
            Assert(await State()==stable);Pass("another-actor-cannot-reuse-an-already-posted-receipt-request");
            var p9=await Preview();try
            {
                await using var c=new WarehouseDbContext(options);await new TransferLotReceiveDraftService(c).SaveAsync(clerk,Guid.NewGuid(),transfer,p9.Revision,p9.SourceVersion,p9.PolicyVersion,p9.WarehouseDate,
                    [new(trackedLine,9,0)],[new(p9.Origins.First().ShipmentItemId,9,0)],note,default);throw new Exception("Expected native over-receipt.");
            }catch(TransferLotValidationException e)when(e.Code=="NATIVE_INPUT"){}
            Assert(await State()==stable);Pass("fresh-intent-cannot-receive-the-same-nine-units-again");
            var emptyOrigin=p9.Origins.Single(x=>x.Quantity==6);try
            {
                await using var c=new WarehouseDbContext(options);await new TransferLotReceiveDraftService(c).SaveAsync(clerk,Guid.NewGuid(),transfer,p9.Revision,p9.SourceVersion,p9.PolicyVersion,p9.WarehouseDate,
                    [new(trackedLine,.01m,0)],[new(emptyOrigin.ShipmentItemId,.01m,0)],note,default);throw new Exception("Expected item pending rejection.");
            }catch(TransferLotValidationException e)when(e.Code=="OVER_PENDING"){}
            Assert(await State()==stable);Pass("empty-original-lot-cannot-borrow-another-lot-pending");
            await DirectReject(52705,Guid.NewGuid(),.01m);Pass("direct-native-receipt-without-immutable-intent-rolls-back-both-levels-and-receipt");
            Guid altered=await Save(.01m);await DirectReject(52709,altered,.02m);Pass("native-json-cannot-change-the-quantity-frozen-under-the-same-request");
            var duplicate=await Task.WhenAll(Post(altered),Post(altered));Assert(duplicate.Count(x=>x.AlreadyPosted)==1&&await Stock(f.ToWarehouseId)==9.01m);
            Pass("two-contexts-posting-one-request-produce-one-physical-receipt-and-one-replay");
            foreach(bool afterLot in new[]{false,true})
            {
                Guid fault=await Save(.1m);string before=await State();
                if(afterLot)await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_StockLotBalances_ReceivePostingFault ON dbo.StockLotBalances AFTER UPDATE AS THROW 53840,'SYNTHETIC fault after receive lot write.',1;");
                else await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_TransferLotReceivePostingLines_TestFault ON dbo.TransferLotReceivePostingLines AFTER INSERT AS THROW 53840,'SYNTHETIC fault after settlement audit.',1;");
                try
                {
                    try{await Post(fault);throw new Exception("Expected native transaction fault.");}catch(SqlException e)when(e.Number==53840)
                    {Assert(await State()==before);Assert(!await db.StockPostings.AnyAsync(x=>x.RequestId==fault));}
                }finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_TransferLotReceivePostingLines_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotReceivePostingLines_TestFault;IF OBJECT_ID('dbo.TR_StockLotBalances_ReceivePostingFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockLotBalances_ReceivePostingFault;");}
                Assert(!(await Post(fault)).AlreadyPosted);
            }
            Pass("faults-after-audit-and-lot-writes-roll-back-native-aggregate-lot-status-age-and-allow-retry-only-after-verification");
            Guid stale=await Save(.01m);await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockLotBalances SET Quantity=Quantity WHERE WarehouseId={f.ToWarehouseId} AND ProductId={setup.ProductId}");
            await Reject("STALE_SOURCE",stale);Pass("destination-lot-version-change-after-save-cannot-be-posted");
            stale=await Save(.01m);await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET UpdatedAt=SYSUTCDATETIME() WHERE WarehouseId={f.ToWarehouseId}");
            await Reject("STALE_POLICY",stale);Pass("changed-destination-policy-needs-a-new-saved-receipt");
            try{await Save(0,.5m);throw new Exception("Expected loss permission denial.");}catch(UnauthorizedAccessException){}
            Pass("ordinary-destination-receiver-cannot-confirm-loss");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.Warehouses SET IsActive=0 WHERE WarehouseId IN({f.FromWarehouseId},{f.ToWarehouseId});
                UPDATE dbo.Products SET IsActive=0 WHERE ProductId={setup.ProductId};UPDATE dbo.WarehouseLocations SET IsActive=0 WHERE LocationId={f.ToLocationId};
                """);
            Guid loss=await Save(0,.5m,asManager:true);
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.WarehouseEmployees WHERE EmployeeId={f.Manager} AND WarehouseId={f.FromWarehouseId}");
            try
            {
                string beforeRevokedStatus=await State();try{await ReadStatus(loss,true);throw new Exception("Expected status revoked source scope.");}catch(UnauthorizedAccessException){}
                Assert(await State()==beforeRevokedStatus);
                try{await Post(loss,true);throw new Exception("Expected revoked source scope.");}catch(UnauthorizedAccessException){}
            }
            finally{await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({f.FromWarehouseId},{f.Manager})");}
            Pass("post-rechecks-current-manager-source-assignment-after-draft-was-saved");
            decimal beforeLoss=await Stock(f.ToWarehouseId);var lost=await Post(loss,true);Assert(await Stock(f.ToWarehouseId)==beforeLoss);
            Assert(await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN Quantity=0 AND LostQuantity=.5 AND ArrivalAtUtc IS NULL AND LossConfirmedByEmployeeId={f.Manager} THEN 1 ELSE 0 END) AS Value FROM dbo.TransferLotReceivePostingLines WHERE PostingId={lost.PostingId}").SingleAsync());
            Pass("loss-only-with-empty-native-delta-can-settle-inactive-scope-without-stock-or-arrival-age");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.Warehouses SET IsActive=1 WHERE WarehouseId IN({f.FromWarehouseId},{f.ToWarehouseId});
                UPDATE dbo.Products SET IsActive=1 WHERE ProductId={setup.ProductId};UPDATE dbo.WarehouseLocations SET IsActive=1 WHERE LocationId={f.ToLocationId};
                """);
            var last=await Preview();decimal remaining=last.Origins.Sum(x=>x.Quantity)-last.Settlements.Sum(x=>x.Quantity+x.LostQuantity);
            Guid final=await Save(remaining,includeUntracked:true);await Post(final);
            Assert(await Stock(f.ToWarehouseId)==9.5m&&await Stock(f.FromWarehouseId)==0);
            Assert(await db.StockTransfers.Where(x=>x.TransferId==transfer).Select(x=>x.Status).SingleAsync()=="COMPLETED");
            Assert(await db.Database.SqlQuery<decimal>($"SELECT SUM(Pending) AS Value FROM dbo.LotTransferTransit WHERE TransferId={transfer}").SingleAsync()==0);
            Pass("final-mixed-receipt-completes-only-after-tracked-and-untracked-native-pending-are-zero");
            Assert(await Stock(f.ToWarehouseId,f.UntrackedProductId)==1&&!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostingLines WHERE TransferId={transfer} AND ProductId={f.UntrackedProductId}) THEN 1 ELSE 0 END) AS Value").SingleAsync());
            Pass("untracked-native-inflow-is-retained-without-fabricating-lot-settlement-lines");
            DateTime firstAt=await db.Database.SqlQuery<DateTime>($"SELECT PostedAt AS Value FROM dbo.StockPostings WHERE PostingId={result.PostingId}").SingleAsync();
            Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.LotWarehouseAges WHERE WarehouseId={f.ToWarehouseId} AND ProductId={setup.ProductId} AND ReceivedAt={firstAt} AND HasOpeningCohort=0").SingleAsync()==2);
            Pass("later-receipts-and-loss-preserve-earliest-real-destination-arrival-for-each-original-lot");
            stable=await State();Assert((await Post(first)).AlreadyPosted&&await State()==stable);Pass("old-receipt-replay-after-completion-verifies-own-audit-without-new-native-intent");
            var postedStatus=await ReadStatus(first);
            Assert(postedStatus.RequestId==first&&postedStatus.State==TransferLotReceiveRequestState.Posted&&postedStatus.PostingId==result.PostingId&&postedStatus.TransferReceiptId==result.TransferReceiptId&&await State()==stable);
            Pass("posted-status-after-completion-verifies-own-audit-and-original-identifiers-without-reposting");
            foreach(bool lines in new[]{false,true})try
            {
                if(lines)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotReceivePostingLines SET Quantity=Quantity WHERE PostingId={result.PostingId}");
                else await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotReceivePostings SET WarehouseDate=WarehouseDate WHERE PostingId={result.PostingId}");
                throw new Exception("Expected immutable settlement audit.");
            }catch(SqlException e)when(e.Number==52607){}
            Pass("committed-settlement-header-and-items-cannot-be-edited-or-deleted");
            Assert(!await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.Stock s WHERE s.ProductId={setup.ProductId} AND(s.Quantity<0 OR s.Quantity<>ISNULL((SELECT SUM(CONVERT(decimal(28,2),b.Quantity)) FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId),0)))
                 OR EXISTS(SELECT 1 FROM dbo.LotTransferTransit WHERE TransferId={transfer} AND(Pending<0 OR Shipped<>Received+Lost+Pending)) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync());Pass("owned-stock-and-lot-transit-reconcile-without-negative-balances-or-double-source-debit");complete=true;
        }
        catch(Exception e){Console.Error.WriteLine(e);}
        finally
        {
            if(restore)try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int;
                    EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                    IF @lock<0 THROW 53841,'Cannot lock receipt posting restoration.',1;
                    IF OBJECT_ID('dbo.TR_TransferLotReceivePostingLines_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotReceivePostingLines_TestFault;
                    IF OBJECT_ID('dbo.TR_StockLotBalances_ReceivePostingFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_StockLotBalances_ReceivePostingFault;
                    UPDATE cfg SET TrackingEnabled=0 FROM dbo.ProductLotSettings cfg JOIN dbo.Products p ON p.ProductId=cfg.ProductId WHERE p.ProductCode={code};
                    IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53842,'Another active SKU exists; leave it unchanged.',1;
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                     ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                     THROW 53843,'Trusted activation guard restoration not verified.',1;
                    COMMIT;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                    """);
                if(root is Root r)
                {
                    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Warehouses SET IsActive=1 WHERE WarehouseId IN({r.FromWarehouseId},{r.ToWarehouseId});UPDATE dbo.WarehouseLocations SET IsActive=1 WHERE LocationId={r.ToLocationId};");
                    if(!await db.WarehouseEmployees.AnyAsync(x=>x.EmployeeId==r.Manager&&x.WarehouseId==r.FromWarehouseId))await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({r.FromWarehouseId},{r.Manager})");
                }
                if(owned is Owned o)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Products SET IsActive=1 WHERE ProductId={o.ProductId}");restored=true;
            }catch(Exception e){Console.Error.WriteLine("RECEIPT POSTING RESTORATION NOT VERIFIED: "+e.Message);}
        }
        if(!complete||!restored){Console.Error.WriteLine("Receipt posting suite incomplete; retain and inspect this copy before retrying.");return 1;}
        Pass("owned-SKU-disabled-synthetic-scope-restored-and-trusted-activation-CHECK-verified");
        Console.WriteLine($"LOT-RECEIVE-POST-COMPLETE: {passed} synthetic native import/ship/receive checks. No HTTP/UI/database-role or real T06/LO14 acceptance.");return 0;
    }
    private static Task<string> StateAsync(WarehouseDbContext db,int product,int transfer)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT WarehouseId,LocationId,Quantity,UpdatedAt FROM dbo.Stock WHERE ProductId={product} ORDER BY WarehouseId,LocationId FOR JSON PATH) AS Stock,
         (SELECT WarehouseId,LocationId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),Version),2) AS Version FROM dbo.StockLotBalances WHERE ProductId={product} ORDER BY WarehouseId,LocationId,LotId FOR JSON PATH) AS Lots,
         (SELECT COUNT(*) FROM dbo.StockPostings) AS Postings,(SELECT COUNT(*) FROM dbo.TransferLotReceivePostings) AS Headers,(SELECT COUNT(*) FROM dbo.TransferLotReceivePostingLines) AS Items,
         (SELECT TransferId,Status FROM dbo.StockTransfers WHERE TransferId={transfer} FOR JSON PATH) AS NativeStatus,
         (SELECT TransferReceiptId,Note FROM dbo.TransferReceipts WHERE TransferId={transfer} ORDER BY TransferReceiptId FOR JSON PATH,INCLUDE_NULL_VALUES) AS NativeReceipts,
         (SELECT d.TransferReceiptId,d.TransferDetailId,d.Quantity,d.LostQuantity FROM dbo.TransferReceiptDetails d WHERE d.TransferId={transfer} ORDER BY d.TransferReceiptId,d.TransferDetailId FOR JSON PATH) AS NativeLines,
         (SELECT ShipmentItemId,Shipped,Received,Lost,Pending FROM dbo.LotTransferTransit WHERE TransferId={transfer} ORDER BY ShipmentItemId FOR JSON PATH) AS Transit,
         (SELECT WarehouseId,LotId,ReceivedAt,HasOpeningCohort FROM dbo.LotWarehouseAges WHERE ProductId={product} ORDER BY WarehouseId,LotId FOR JSON PATH) AS Ages,
         (SELECT ISNULL(SUM(Held),0) FROM dbo.SalesReservations) AS Held FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();
}
