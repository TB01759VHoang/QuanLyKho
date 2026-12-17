using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

/// <summary>Prepared storage checks on a new 026 restore of a completed 025 synthetic suite. No receive posting/role/HTTP/UI/T06 acceptance.</summary>
internal static class TransferLotReceiveDraftSqlTests
{
    private sealed record Fixture(int TransferId,long ShipmentPostingId,int ProductId,int FromWarehouseId,int ToWarehouseId,int EmployeeId,int LotId,int ToLocationId);
    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection)||!new SqlConnectionStringBuilder(connection).InitialCatalog.StartsWith("QuanLyKho_Integration_Lots_ReceiveDraft_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Requires a new QuanLyKho_Integration_Lots_ReceiveDraft_* restore of completed 025 synthetic checks plus inactive 026. No SQL sent.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);string code="LRD-"+Guid.NewGuid().ToString("N")[..12];
        int passed=0;bool restore=false,restored=false,complete=false;Fixture? owned=null;
        void Assert(bool ok){if(!ok)throw new Exception("Receipt draft SQL assertion failed.");}
        void Pass(string name)=>Console.WriteLine($"PASS LOT-RECEIVE-DRAFT-SQL-{++passed:D2} {name}");
        try
        {
            bool ready=await db.Database.SqlQuery<bool>($"""
                SELECT CONVERT(bit,CASE WHEN OBJECT_ID('dbo.TransferLotReceiveDraftOrigins','U') IS NOT NULL
                 AND OBJECT_ID('dbo.TR_TransferLotReceiveDraftOrigins_Complete','TR') IS NOT NULL
                 AND OBJECT_ID('dbo.TR_TransferLotReceiveDraftOrigins_TestFault','TR') IS NULL
                 AND CHARINDEX('LOT-TRANSFER-RECEIVE-GUARD-025',OBJECT_DEFINITION(OBJECT_ID('dbo.ApplyLotStockPosting')))>0
                 AND NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDrafts) AND NOT EXISTS(SELECT 1 FROM dbo.TransferLotReceivePostings)
                 AND NOT EXISTS(SELECT 1 FROM dbo.Employees WHERE EmployeeCode LIKE 'LRD-%')
                 AND NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0)
                 AND EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings')
                  AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0) THEN 1 ELSE 0 END) AS Value
                """).SingleAsync();
            if(!ready)throw new Exception("Fresh inactive 026 restore with intact 025 receipt guard required. Inspect before retrying.");
            var candidates=await db.Database.SqlQuery<Fixture>($"""
                SELECT t.TransferId,s.PostingId AS ShipmentPostingId,l.ProductId,t.FromWarehouseId,t.ToWarehouseId,p.PostedBy AS EmployeeId,l.LotId,l.ToLocationId
                FROM dbo.StockTransfers t JOIN dbo.TransferLotPostings s ON s.TransferId=t.TransferId AND s.Mode='S'
                 JOIN dbo.StockPostings p ON p.PostingId=s.PostingId AND p.IsTransferDispatch=1
                 JOIN dbo.TransferLotPostingLines l ON l.PostingId=s.PostingId JOIN dbo.Products product ON product.ProductId=l.ProductId
                WHERE t.Status='IN_TRANSIT' AND product.ProductCode LIKE 'LTP-%' AND l.Quantity=1
                 AND(SELECT COUNT(*) FROM dbo.StockTransferDetails n WHERE n.TransferId=t.TransferId)=1
                 AND(SELECT COUNT(*) FROM dbo.TransferLotPostingLines a WHERE a.PostingId=s.PostingId)=1
                 AND NOT EXISTS(SELECT 1 FROM dbo.TransferReceipts r WHERE r.TransferId=t.TransferId)
                 AND NOT EXISTS(SELECT 1 FROM dbo.WarehouseLotPolicies policy WHERE policy.WarehouseId=t.ToWarehouseId)
                """).ToArrayAsync();
            if(candidates.Length!=1)throw new Exception("Exactly one intact synthetic LTP dispatch of one unit with no receipt/destination policy is required; do not substitute real data.");
            var f=candidates.Single();owned=f;restore=true;
            int receiver=(await db.Database.SqlQuery<int>($"""
                SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int,@employee int;
                IF DB_NAME() NOT LIKE 'QuanLyKho[_]Integration[_]Lots[_]ReceiveDraft[_]%' THROW 53641,'Dedicated receipt storage database required.',1;
                EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @lock<0 THROW 53641,'Cannot lock synthetic receipt preparation.',1;
                INSERT dbo.Employees(EmployeeCode,FullName) VALUES({code},N'SYNTHETIC destination-only receiver');SET @employee=SCOPE_IDENTITY();
                INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({f.ToWarehouseId},@employee);
                INSERT dbo.WarehouseLotPolicies(WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,UpdatedBy)
                 VALUES({f.ToWarehouseId},N'SE Asia Standard Time',1,1,1,N'SYNTHETIC 026 destination policy; not PO approval',@employee);
                ALTER TABLE dbo.ProductLotSettings DROP CONSTRAINT CK_ProductLotSettings_ActivationPending;
                UPDATE dbo.ProductLotSettings SET TrackingEnabled=1 WHERE ProductId={f.ProductId};
                COMMIT;SELECT @employee AS Value;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                """).ToArrayAsync()).Single();
            ClaimsPrincipal User(int employee,bool manager=false)=>new(new ClaimsIdentity(new[]{new Claim(Access.EmployeeClaim,Access.InvariantId(employee)),new(Access.PermissionClaim,Access.WarehouseRead),
                new(Access.PermissionClaim,manager?Access.PostTransfer:Access.Receive),new(Access.WarehouseClaim,Access.InvariantId(f.ToWarehouseId))}
                .Concat(manager?new[]{new Claim(Access.WarehouseClaim,Access.InvariantId(f.FromWarehouseId))}:Array.Empty<Claim>()),"synthetic-sql"));
            var clerk=User(receiver);var manager=User(f.EmployeeId,true);
            async Task<string> Physical(){await using var c=new WarehouseDbContext(options);return await PhysicalAsync(c,f);}
            async Task<TransferLotReceiveDraftPreview> Preview(ClaimsPrincipal? actor=null)
            {await using var c=new WarehouseDbContext(options);return await new TransferLotReceiveDraftService(c).PreviewAsync(actor??clerk,f.TransferId,default);}
            async Task<TransferLotReceiveDraftResult> Save(TransferLotReceiveDraftPreview p,Guid request,ClaimsPrincipal? actor=null,decimal received=.9m,decimal lost=0,int? revision=null,DateOnly? day=null)
            {
                string before=await Physical();try
                {
                    await using var c=new WarehouseDbContext(options);return await new TransferLotReceiveDraftService(c).SaveAsync(actor??clerk,request,f.TransferId,revision??p.Revision,p.SourceVersion,p.PolicyVersion,day??p.WarehouseDate,
                        [new(p.Lines.Single().TransferDetailId,received,lost)],[new(p.Origins.Single().ShipmentItemId,received,lost)],"SYNTHETIC partial/loss storage only",default);
                }finally{Assert(await Physical()==before);}
            }
            async Task Reject(string error,TransferLotReceiveDraftPreview p,Guid request,int? revision=null,DateOnly? day=null)
            {try{await Save(p,request,revision:revision,day:day);throw new Exception("Expected receipt draft rejection "+error);}catch(TransferLotValidationException e)when(e.Code==error){}}
            var first=await Preview();Assert(!first.Authority.HasSourceWarehouse&&first.Authority.CanReceive&&first.Origins.Single().Quantity==1&&first.Settlements.Count==0);
            Pass("destination-only-receiver-loads-immutable-source-without-source-warehouse-permission");
            Guid original=Guid.NewGuid();Assert((await Save(first,original)).Revision==1);
            Assert(await db.Database.SqlQuery<decimal>($"SELECT Quantity AS Value FROM dbo.TransferLotReceiveDraftOrigins WHERE RequestId={original}").SingleAsync()==.9m);
            Pass("partial-nine-tenths-intent-freezes-full-pending-without-writing-stock-or-transit");
            Assert((await Save(first,original)).AlreadySaved);Pass("same-request-returns-original-revision-without-reading-a-new-native-intent");
            try{await Save(first,original,received:.8m);throw new Exception("Expected request reuse.");}catch(TransferLotValidationException e)when(e.Code=="REQUEST_REUSE"){}
            Pass("same-request-cannot-change-received-or-lost-payload");
            try{await Save(first,original,actor:manager);throw new Exception("Expected actor reuse.");}catch(TransferLotValidationException e)when(e.Code=="REQUEST_REUSE"){}
            Pass("same-request-cannot-be-reused-by-another-current-actor");
            var stale=await Preview();await Reject("STALE_REVISION",stale,Guid.NewGuid(),revision:stale.Revision-1);Pass("stale-revision-cannot-add-a-receipt-draft");
            stale=await Preview();await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.Stock SET UpdatedAt=DATEADD(millisecond,1,UpdatedAt) WHERE WarehouseId={f.ToWarehouseId} AND ProductId={f.ProductId} AND LocationId={f.ToLocationId}");
            await Reject("STALE_SOURCE",stale,Guid.NewGuid());Pass("unchanged-destination-quantity-with-new-stock-stamp-invalidates-intent");
            stale=await Preview();await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity) VALUES({f.ToWarehouseId},{f.ToLocationId},{f.ProductId},{f.LotId},0)");
            await Reject("STALE_SOURCE",stale,Guid.NewGuid());Pass("new-zero-lot-row-invalidates-full-destination-scope");
            var version=await Preview();Guid versionRequest=Guid.NewGuid();await Save(version,versionRequest);
            Assert(await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN DestinationBalanceVersion IS NOT NULL THEN 1 ELSE 0 END) AS Value FROM dbo.TransferLotReceiveDraftOrigins WHERE RequestId={versionRequest}").SingleAsync());
            Pass("existing-zero-destination-lot-version-is-frozen-for-future-atomic-revalidation");
            stale=await Preview();await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.WarehouseLotPolicies SET UpdatedAt=SYSUTCDATETIME() WHERE WarehouseId={f.ToWarehouseId}");
            await Reject("STALE_POLICY",stale,Guid.NewGuid());Pass("destination-policy-rowversion-change-needs-a-fresh-proposal");
            stale=await Preview();await Reject("STALE_DAY",stale,Guid.NewGuid(),day:stale.WarehouseDate.AddDays(-1));Pass("wrong-destination-local-day-cannot-be-saved");
            stale=await Preview();try{await Save(stale,Guid.NewGuid(),received:0,lost:.1m);throw new Exception("Expected loss permission denial.");}catch(UnauthorizedAccessException){}
            Pass("loss-needs-manager-authority-and-current-both-warehouse-scopes");
            var loss=await Preview(manager);Guid lossRequest=Guid.NewGuid();await Save(loss,lossRequest,actor:manager,received:0,lost:.1m);
            Assert(await db.Database.SqlQuery<int>($"SELECT LossAuthorizedByEmployeeId AS Value FROM dbo.TransferLotReceiveDrafts WHERE RequestId={lossRequest}").SingleAsync()==f.EmployeeId);
            Assert(await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN DestinationBalanceVersion IS NULL THEN 1 ELSE 0 END) AS Value FROM dbo.TransferLotReceiveDraftOrigins WHERE RequestId={lossRequest}").SingleAsync());
            Pass("loss-only-draft-freezes-manager-attestation-without-incoming-stock-version");
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.WarehouseEmployees WHERE EmployeeId={receiver} AND WarehouseId={f.ToWarehouseId}");
            try{try{await Save(first,original);throw new Exception("Expected revoked assignment rejection.");}catch(UnauthorizedAccessException){}}
            finally{await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.WarehouseEmployees(WarehouseId,EmployeeId) VALUES({f.ToWarehouseId},{receiver})");}
            Pass("replay-rechecks-current-destination-assignment-instead-of-stale-claims");
            string oldCode=await db.Database.SqlQuery<string>($"SELECT LotCode AS Value FROM dbo.InventoryLots WHERE LotId={f.LotId}").SingleAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.InventoryLots SET LotCode={oldCode+"-REVIEW"} WHERE LotId={f.LotId}");
            try
            {
                Assert((await Save(first,original)).AlreadySaved);
                try{await Preview();throw new Exception("Expected live source metadata rejection.");}catch(TransferLotValidationException e)when(e.Code=="LOT_METADATA"){}
            }finally{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.InventoryLots SET LotCode={oldCode} WHERE LotId={f.LotId}");}
            Pass("historical-stored-receipt-replays-but-new-intent-rejects-changed-shipment-metadata");
            foreach(int table in Enumerable.Range(0,4))
            {
                try
                {
                    if(table==0)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotReceiveDrafts SET NativeCount=NativeCount WHERE RequestId={original}");
                    if(table==1)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotReceiveDraftNativeLines SET Quantity=Quantity WHERE RequestId={original}");
                    if(table==2)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotReceiveDraftProducts SET ExpiryRequired=ExpiryRequired WHERE RequestId={original}");
                    if(table==3)await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.TransferLotReceiveDraftOrigins SET Quantity=Quantity WHERE RequestId={original}");
                    throw new Exception("Expected immutable receipt draft audit.");
                }catch(SqlException e)when(e.Number==52607){}
            }
            Pass("all-four-receipt-draft-audit-tables-are-immutable");
            var fault=await Preview();Guid retry=Guid.NewGuid();long headers=await db.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS Value FROM dbo.TransferLotReceiveDrafts").SingleAsync();
            await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER dbo.TR_TransferLotReceiveDraftOrigins_TestFault ON dbo.TransferLotReceiveDraftOrigins AFTER INSERT AS THROW 53640,'SYNTHETIC failure after receipt draft origins.',1;");
            try
            {
                try{await Save(fault,retry);throw new Exception("Expected draft fault.");}catch(SqlException e)when(e.Number==53640)
                {Assert(await db.Database.SqlQuery<long>($"SELECT COUNT_BIG(*) AS Value FROM dbo.TransferLotReceiveDrafts").SingleAsync()==headers);Assert(!await db.Database.SqlQuery<bool>($"SELECT CONVERT(bit,CASE WHEN EXISTS(SELECT 1 FROM dbo.TransferLotReceiveDrafts WHERE RequestId={retry}) THEN 1 ELSE 0 END) AS Value").SingleAsync());}
            }finally{await db.Database.ExecuteSqlRawAsync("IF OBJECT_ID('dbo.TR_TransferLotReceiveDraftOrigins_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotReceiveDraftOrigins_TestFault;");}
            Pass("fault-after-origins-rolls-back-the-complete-request-before-any-retry");
            Assert(!(await Save(fault,retry)).AlreadySaved);Pass("same-request-can-save-after-rollback-has-been-verified");
            var concurrent=await Preview();async Task<bool> Attempt(){try{await Save(concurrent,Guid.NewGuid());return true;}catch(TransferLotValidationException e)when(e.Code=="STALE_REVISION"){return false;}}
            var winners=await Task.WhenAll(Attempt(),Attempt());Assert(winners.Count(x=>x)==1);Pass("two-contexts-with-one-expected-revision-have-one-storage-winner");
            // Leave a deliberately invalid owned native receipt for forensic readback; it is not a successful physical receipt.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int,@receipt int;
                EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                IF @lock<0 THROW 53641,'Cannot lock legacy-audit injection.',1;
                INSERT dbo.TransferReceipts(TransferId,Note) VALUES({f.TransferId},N'SYNTHETIC missing lot audit, not an operational receipt');SET @receipt=SCOPE_IDENTITY();
                INSERT dbo.TransferReceiptDetails(TransferReceiptId,TransferId,TransferDetailId,Quantity,LostQuantity)
                 SELECT @receipt,TransferId,TransferDetailId,.01,0 FROM dbo.StockTransferDetails WHERE TransferId={f.TransferId};
                INSERT dbo.StockPostings(RequestId,PostedBy,TransferReceiptId) VALUES(NEWID(),{f.EmployeeId},@receipt);
                COMMIT;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                """);
            try{await Preview();throw new Exception("Expected missing audit rejection.");}catch(TransferLotValidationException e)when(e.Code=="LEGACY_PROVENANCE"){}
            Pass("native-receipt-without-lot-audit-is-a-legacy-blocker-not-inferred-from-current-stock");complete=true;
        }
        catch(Exception e){Console.Error.WriteLine(e);}
        finally
        {
            if(restore&&owned is Fixture f)try
            {
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    SET XACT_ABORT ON;BEGIN TRY BEGIN TRANSACTION;DECLARE @lock int;
                    EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
                    IF @lock<0 THROW 53641,'Cannot lock receipt draft restoration.',1;
                    IF OBJECT_ID('dbo.TR_TransferLotReceiveDraftOrigins_TestFault','TR') IS NOT NULL DROP TRIGGER dbo.TR_TransferLotReceiveDraftOrigins_TestFault;
                    UPDATE dbo.ProductLotSettings SET TrackingEnabled=0 WHERE ProductId={f.ProductId};
                    IF EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE TrackingEnabled<>0) THROW 53642,'Another active SKU exists; leave it unchanged.',1;
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending')
                     ALTER TABLE dbo.ProductLotSettings WITH CHECK ADD CONSTRAINT CK_ProductLotSettings_ActivationPending CHECK(TrackingEnabled=0);
                    IF NOT EXISTS(SELECT 1 FROM sys.check_constraints WHERE parent_object_id=OBJECT_ID('dbo.ProductLotSettings') AND name='CK_ProductLotSettings_ActivationPending' AND is_disabled=0 AND is_not_trusted=0)
                     THROW 53643,'Trusted activation guard restoration not verified.',1;
                    COMMIT;END TRY BEGIN CATCH IF XACT_STATE()<>0 ROLLBACK;THROW;END CATCH;
                    """);restored=true;
            }catch(Exception e){Console.Error.WriteLine("RECEIPT DRAFT RESTORATION NOT VERIFIED: "+e.Message);}
        }
        if(!complete||!restored){Console.Error.WriteLine("Receipt draft suite incomplete; retain and inspect this copy before retrying.");return 1;}
        Pass("owned-SKU-disabled-and-trusted-activation-CHECK-restored");
        Console.WriteLine($"LOT-RECEIVE-DRAFT-COMPLETE: {passed} storage checks; synthetic inherited source and intentional legacy fault retained. No receipt posting/role/HTTP/UI/T06 acceptance.");return 0;
    }
    private static Task<string> PhysicalAsync(WarehouseDbContext db,Fixture f)=>db.Database.SqlQuery<string>($"""
        SELECT (SELECT (SELECT WarehouseId,LocationId,Quantity,UpdatedAt FROM dbo.Stock WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId FOR JSON PATH) AS Stock,
         (SELECT WarehouseId,LocationId,LotId,Quantity,CONVERT(varchar(16),CONVERT(binary(8),Version),2) AS Version FROM dbo.StockLotBalances WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LocationId,LotId FOR JSON PATH) AS Lots,
         (SELECT COUNT(*) FROM dbo.StockPostings) AS Postings,(SELECT COUNT(*) FROM dbo.TransferLotPostings) AS Shipments,(SELECT COUNT(*) FROM dbo.TransferLotPostingLines) AS ShipmentItems,
         (SELECT COUNT(*) FROM dbo.TransferLotReceivePostings) AS Settlements,(SELECT COUNT(*) FROM dbo.TransferLotReceivePostingLines) AS SettlementItems,
         (SELECT ISNULL(SUM(Held),0) FROM dbo.SalesReservations) AS Held,
         (SELECT TransferId,Status,FromWarehouseId,ToWarehouseId FROM dbo.StockTransfers WHERE TransferId={f.TransferId} FOR JSON PATH) AS NativeHeader,
         (SELECT TransferDetailId,ProductId,FromWarehouseId,ToWarehouseId,FromLocationId,ToLocationId,Quantity FROM dbo.StockTransferDetails WHERE TransferId={f.TransferId} ORDER BY TransferDetailId FOR JSON PATH) AS NativeLines,
         (SELECT LotId,LotCode,ManufactureDate,ExpiryDate,IsVerified FROM dbo.InventoryLots WHERE ProductId={f.ProductId} ORDER BY LotId FOR JSON PATH,INCLUDE_NULL_VALUES) AS LotIdentity,
         (SELECT TransferDetailId,Received,Lost,Pending FROM dbo.TransferLineProgress WHERE TransferId={f.TransferId} ORDER BY TransferDetailId FOR JSON PATH) AS Transit,
         (SELECT r.TransferReceiptId,r.Note,rd.TransferDetailId,rd.Quantity,rd.LostQuantity FROM dbo.TransferReceipts r JOIN dbo.TransferReceiptDetails rd ON rd.TransferReceiptId=r.TransferReceiptId WHERE r.TransferId={f.TransferId} ORDER BY r.TransferReceiptId,rd.TransferDetailId FOR JSON PATH,INCLUDE_NULL_VALUES) AS NativeReceipts,
         (SELECT WarehouseId,ProductId,LotId,ReceivedAt,HasOpeningCohort FROM dbo.LotWarehouseAges WHERE ProductId={f.ProductId} ORDER BY WarehouseId,LotId FOR JSON PATH)
          AS Ages FOR JSON PATH,WITHOUT_ARRAY_WRAPPER) AS Value
        """).SingleAsync();
}
