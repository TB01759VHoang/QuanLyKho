using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class CountShortageWorkflowTests
{
    public static async Task<int> RunAsync()
    {
        string connection=Environment.GetEnvironmentVariable("QLK_COUNT_SHORTAGE_CONNECTION")??"";
        var settings=new SqlConnectionStringBuilder(connection);
        if(!Regex.IsMatch(settings.InitialCatalog,"^QuanLyKho_Integration_CountShortage_[A-Za-z0-9_]+$"))
            throw new InvalidOperationException("Use a fresh isolated CountShortage QA clone. No SQL sent.");
        await using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options);
        if(!await db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM sys.extended_properties WHERE class=0 AND name='QLK.CountShortageTarget'
            AND DB_NAME()={settings.InitialCatalog} AND CONVERT(nvarchar(128),value)=DB_NAME()
            """).AnyAsync())throw new InvalidOperationException("Missing CountShortage run marker. No fixture writes.");
        if(await db.CountShortageCases.AnyAsync()) throw new InvalidOperationException("Fresh test database required; do not rerun this suite on a used copy.");
        string password="CountQA-"+Guid.NewGuid().ToString("N");
        var users=await db.Users.Where(u=>new[]{"operator","manager","admin","operator-b"}.Contains(u.UserName)).ToDictionaryAsync(u=>u.UserName);
        foreach(var user in users.Values) user.PasswordHash=new PasswordHasher<WarehouseUser>().HashPassword(user,password);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlRawAsync("""
            IF NOT EXISTS(SELECT 1 FROM dbo.WarehouseOperations WHERE WarehouseId=1)
                INSERT dbo.WarehouseOperations(WarehouseId,ReservationMode,RecountEnabled) VALUES(1,0,1);
            UPDATE dbo.WarehouseOperations SET RecountEnabled=1 WHERE WarehouseId=1;
            """);
        var selected=await db.Stock.FromSqlRaw("""
            SELECT TOP (1) s.* FROM dbo.Stock s JOIN dbo.WarehouseLocations l ON l.LocationId=s.LocationId
            JOIN dbo.SalesAvailability a ON a.WarehouseId=s.WarehouseId AND a.ProductId=s.ProductId
            WHERE s.WarehouseId=1 AND l.IsActive=1 AND l.IsQuarantine=0 AND s.Quantity>=10 AND a.Held=0
            ORDER BY s.StockId
            """).AsNoTracking().SingleAsync();
        int stockId=selected.StockId,productId=selected.ProductId,locationId=selected.LocationId;
        int checks=0;
        void Check(bool success,string label)
        { if(!success) throw new Exception(label); Console.WriteLine($"PASS CS-{++checks:D2} {label}"); }
        WebApplicationFactory<Program> Factory(bool enabled=true)=>new WebApplicationFactory<Program>().WithWebHostBuilder(host=>
        {
            host.UseEnvironment("Development").UseContentRoot(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../..")))
                .UseSetting("ConnectionStrings:DefaultConnection",connection).UseSetting("CountShortages:Enabled",enabled?"true":"false");
            host.ConfigureTestServices(s=>{s.AddDataProtection().UseEphemeralDataProtectionProvider();s.AddLogging(l=>l.ClearProviders());});
        });
        using var factory=Factory();
        HttpClient Client(WebApplicationFactory<Program>? f=null)=>(f??factory).CreateClient(new(){AllowAutoRedirect=false});
        async Task<HttpClient> Login(string name,WebApplicationFactory<Program>? f=null)
        {
            var client=Client(f); string html=await client.GetStringAsync("/Account/Login");
            using var result=await client.PostAsync("/Account/Login",new FormUrlEncodedContent(new Dictionary<string,string>
                {{"UserName",name},{"Password",password},{"__RequestVerificationToken",Token(html)}}));
            if(result.StatusCode!=HttpStatusCode.Redirect) throw new Exception("Test fixture login failed for "+name);
            return client;
        }
        using var op=await Login("operator"); using var manager=await Login("manager");
        using var admin=await Login("admin"); using var wrong=await Login("operator-b");
        async Task<HttpResponseMessage> Post(HttpClient client,string path,Dictionary<string,string>? form=null)
        {
            form??=new(); form["__RequestVerificationToken"]=Token(await client.GetStringAsync("/"));
            return await client.PostAsync(path,new FormUrlEncodedContent(form));
        }
        async Task<HttpResponseMessage> ApproveCount(int id,string reason)
        {
            var fields=Inputs(await manager.GetStringAsync("/Counts/Details/"+id));
            return await Post(manager,"/Counts/Approve/"+id,new(){{"reason",reason},{"approvalVersion",fields["approvalVersion"]}});
        }
        async Task<decimal> Stock()=>await db.Stock.AsNoTracking().Where(s=>s.StockId==stockId).Select(s=>s.Quantity).SingleAsync();
        async Task<CountShortageCase> Case(int id)=>await db.CountShortageCases.AsNoTracking().SingleAsync(c=>c.CaseId==id);
        async Task<StockCheck> Count(int id)=>await db.StockChecks.AsNoTracking().SingleAsync(c=>c.StockCheckId==id);
        async Task<(int Count,int Case)> Create(HttpClient client,decimal deficit,bool enabled=true)
        {
            string html=await client.GetStringAsync("/Counts/Create?warehouseId=1");
            var inputs=Inputs(html); var stocks=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==1).ToDictionaryAsync(s=>s.StockId);
            var form=new Dictionary<string,string>{{"WarehouseId","1"},{"Snapshot",inputs["Snapshot"]},{"Code",""}};
            foreach(var input in inputs.Where(x=>Regex.IsMatch(x.Key,@"^Lines\[\d+\]\.StockId$")))
            {
                int id=int.Parse(input.Value,CultureInfo.InvariantCulture);
                form[input.Key]=input.Value;
                form[input.Key.Replace("StockId","ActualQuantity")]=(stocks[id].Quantity-(id==stockId?deficit:0)).ToString(CultureInfo.InvariantCulture);
            }
            using var response=await Post(client,"/Counts/Create",form);
            if(response.StatusCode!=HttpStatusCode.Redirect) throw new Exception("Create count: "+await response.Content.ReadAsStringAsync());
            int countId=int.Parse(response.Headers.Location!.OriginalString.Split('/').Last(),CultureInfo.InvariantCulture);
            int? caseId=await db.CountShortageCases.AsNoTracking().Where(c=>c.StockCheckId==countId).Select(c=>(int?)c.CaseId).SingleOrDefaultAsync();
            if(enabled&&caseId is null) throw new Exception("Automatic shortage case missing.");
            return(countId,caseId??0);
        }
        async Task<HttpResponseMessage> Step(HttpClient client,int id,string step,string note="Đã đối chiếu biên bản và số kiểm kê.",string? version=null)
        {
            version??=Convert.ToBase64String((await Case(id)).Version);
            return await Post(client,"/CountShortages/Transition/"+id,new(){{"version",version},{"step",step},{"note",note}});
        }
        async Task<HttpResponseMessage> Save(HttpClient client,int id,string resolution="ADJUST_STOCK",string evidence="BB-KK-QA đối chiếu trên bản sao",string intent="submit",string? version=null,string cause="LOSS")
        {
            version??=Convert.ToBase64String((await Case(id)).Version);
            return await Post(client,"/CountShortages/Save/"+id,new(){{"Version",version},{"CauseCode",cause},{"Findings","Đã kiểm lại sản phẩm, ô chứa và chứng từ gốc."},
                {"Evidence",evidence},{"ResolutionCode",resolution},{"intent",intent}});
        }
        async Task<HttpResponseMessage> Recount(HttpClient client,int countId)
        {
            var line=await db.StockCheckDetails.AsNoTracking().SingleAsync(l=>l.StockCheckId==countId&&l.ProductId==productId&&l.LocationId==locationId);
            return await Post(client,"/Counts/Recount/"+countId,new(){{"lineId",line.StockCheckDetailId.ToString()},{"quantity",line.ActualQuantity!.Value.ToString(CultureInfo.InvariantCulture)}});
        }
        async Task<HttpResponseMessage> Record(HttpClient client,int countId,bool restore)
        {
            var lines=await db.StockCheckDetails.AsNoTracking().Where(l=>l.StockCheckId==countId).OrderBy(l=>l.StockCheckDetailId).ToArrayAsync();
            var form=new Dictionary<string,string>();
            for(int i=0;i<lines.Length;i++)
            {
                form[$"lines[{i}].Id"]=lines[i].StockCheckDetailId.ToString();
                form[$"lines[{i}].ActualQuantity"]=(restore?lines[i].SystemQuantity:lines[i].ActualQuantity!.Value).ToString(CultureInfo.InvariantCulture);
            }
            return await Post(client,"/Counts/Record/"+countId,form);
        }

        decimal initial=await Stock();
        var first=await Create(op,4);
        Check((await Case(first.Case)).Status=="OPEN"&&await Stock()==initial,"auto-open-without-changing-stock");
        using(var r=await op.GetAsync("/CountShortages/Details/"+first.Case))
            Check(r.StatusCode==HttpStatusCode.OK,"case-detail-renders-with-current-evidence");
        Check(await db.Set<CountShortageScope>().AnyAsync(s=>s.StockCheckId==first.Count),"count-opted-into-database-guard");
        using(var r=await wrong.GetAsync("/CountShortages/Details/"+first.Case)) Check(r.Headers.Location?.OriginalString.Contains("Denied")==true,"foreign-warehouse-cannot-read");
        using(var r=await wrong.GetAsync("/CountShortages?warehouseId=1")) Check(r.Headers.Location?.OriginalString.Contains("Denied")==true,"foreign-warehouse-filter-rejected");
        using(var r=await op.PostAsync("/CountShortages/Transition/"+first.Case,new FormUrlEncodedContent(new Dictionary<string,string>{{"step","claim"}})))
            Check(r.StatusCode==HttpStatusCode.BadRequest,"csrf-required");
        using(var r=await ApproveCount(first.Count,"Thử bỏ qua hồ sơ"))
            Check((await Count(first.Count)).Status=="COUNTING","cannot-approve-count-before-investigation");
        bool sqlBlocked=false;
        try { await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.StockChecks SET Status='APPROVED' WHERE StockCheckId={first.Count}"); }
        catch(SqlException e) when(e.Number==52960) {sqlBlocked=true;}
        Check(sqlBlocked&&(await Count(first.Count)).Status=="COUNTING","sql-also-blocks-unapproved-case");
        string old=Convert.ToBase64String((await Case(first.Case)).Version);
        using(var r=await Step(op,first.Case,"claim")) Check((await Case(first.Case)).Status=="INVESTIGATING","claim-investigation");
        using(var r=await Step(op,first.Case,"claim",version:old)) Check((await Case(first.Case)).Status=="INVESTIGATING","stale-version-cannot-repeat-transition");
        using(var r=await Save(op,first.Case,intent:"draft")) Check(r.StatusCode==HttpStatusCode.Redirect,"save-investigation-draft");
        using(var r=await Save(op,first.Case)) Check(r.StatusCode==HttpStatusCode.OK&&(await Case(first.Case)).Status=="INVESTIGATING","required-second-count-blocks-submit");
        using(var r=await Recount(op,first.Count)) Check(r.Headers.Location?.OriginalString.Contains("Denied")==true,"same-counter-cannot-recount");
        using(var r=await Recount(admin,first.Count)) Check(r.StatusCode==HttpStatusCode.Redirect,"independent-recount");
        using(var r=await Save(op,first.Case,evidence:"")) Check(r.StatusCode==HttpStatusCode.OK&&(await Case(first.Case)).Status=="INVESTIGATING","evidence-required-before-submit");
        using(var r=await Save(op,first.Case,resolution:"COUNT_CORRECTED")) Check(r.StatusCode==HttpStatusCode.OK,"cannot-claim-corrected-while-short");
        using(var r=await Save(op,first.Case,cause:"UNPOSTED_DOCUMENT")) Check(r.StatusCode==HttpStatusCode.OK&&(await Case(first.Case)).Status=="INVESTIGATING","unposted-document-needs-source-resolution-before-adjustment");
        using(var r=await Save(op,first.Case)) Check((await Case(first.Case)).Status=="SUBMITTED","submit-complete-proposal");
        byte[] submitted=(await Case(first.Case)).Version;
        using(var r=await Record(op,first.Count,true)) Check((await Case(first.Case)).Version.SequenceEqual(submitted),"counts-frozen-after-submission");
        bool frozen=false;
        try { await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CountShortageLines SET ConfirmedQuantity=SystemQuantity WHERE CaseId={first.Case}"); }
        catch(SqlException e) when(e.Number==52963) {frozen=true;}
        Check(frozen,"database-freezes-submitted-evidence");
        using(var r=await Step(manager,first.Case,"return",note:"Cần bổ sung xác nhận người bàn giao.")) Check((await Case(first.Case)).Status=="INVESTIGATING","manager-can-return-with-reason");
        using(var r=await Save(op,first.Case)) Check((await Case(first.Case)).Status=="SUBMITTED","resubmit-after-return");
        using(var r=await Step(manager,first.Case,"approve")) Check((await Case(first.Case)).Status=="APPROVED"&&await Stock()==initial,"approval-does-not-change-stock");
        using(var r=await ApproveCount(first.Count,"Chấp thuận điều chỉnh theo hồ sơ đã duyệt"))
            Check((await Count(first.Count)).Status=="APPROVED"&&await Stock()==initial,"count-approval-creates-unposted-adjustment");
        Guid request=Guid.NewGuid();
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER dbo.QA_CountShortage_Fault ON dbo.StockAdjustments AFTER UPDATE AS
            BEGIN
                IF EXISTS(SELECT 1 FROM inserted WHERE Status='COMPLETED')
                    THROW 52979,'Injected count posting rollback test.',1;
            END
            """);
        try
        {
            using var failed=await Post(manager,"/Counts/Post/"+first.Count,new(){{"requestId",request.ToString()}});
            Check(failed.StatusCode==HttpStatusCode.InternalServerError&&(await Case(first.Case)).Status=="APPROVED"
                &&await Stock()==initial&&!await db.CountShortageEvents.AnyAsync(e=>e.CaseId==first.Case&&e.Action=="CLOSED"),
                "failed-post-rolls-back-stock-case-and-audit-together");
        }
        finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.QA_CountShortage_Fault"); }
        using(var r=await Post(manager,"/Counts/Post/"+first.Count,new(){{"requestId",request.ToString()}}))
            Check((await Case(first.Case)).Status=="CLOSED"&&(await Case(first.Case)).PostingId.HasValue&&await Stock()==initial-4,"posting-closes-case-and-adjusts-once");
        long posting=(await Case(first.Case)).PostingId!.Value;
        using(var r=await Post(manager,"/Counts/Post/"+first.Count,new(){{"requestId",request.ToString()}}))
            Check((await Case(first.Case)).PostingId==posting&&await Stock()==initial-4,"posting-retry-does-not-double-adjust");
        Check(await db.CountShortageEvents.CountAsync(e=>e.CaseId==first.Case&&e.Action=="CLOSED")==1,"one-closure-audit-event");
        bool immutable=false;
        try { await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CountShortageEvents SET Note=N'changed' WHERE CaseId={first.Case}"); }
        catch(SqlException e) when(e.Number==52964) {immutable=true;}
        Check(immutable,"audit-cannot-be-overwritten");

        var corrected=await Create(op,2);
        using(var r=await Step(op,corrected.Case,"claim")) { }
        using(var r=await Record(op,corrected.Count,true)) { }
        using(var r=await Save(op,corrected.Case,resolution:"COUNT_CORRECTED")) Check((await Case(corrected.Case)).Status=="SUBMITTED","found-stock-can-submit-corrected-count");
        using(var r=await Step(manager,corrected.Case,"approve")) { }
        decimal beforeCorrected=await Stock();
        using(var r=await ApproveCount(corrected.Count,"Đã tìm thấy hàng; số đếm đã khớp"))
            Check((await Case(corrected.Case)).Status=="CLOSED"&&(await Case(corrected.Case)).PostingId is null&&await Stock()==beforeCorrected,"corrected-count-closes-without-stock-movement");
        var record=await db.CountShortageLines.AsNoTracking().SingleAsync(l=>l.CaseId==corrected.Case&&l.StockCheckDetailId==db.StockCheckDetails.Where(d=>d.StockCheckId==corrected.Count&&d.ProductId==productId&&d.LocationId==locationId).Select(d=>d.StockCheckDetailId).Single());
        Check(record.ReportedQuantity==beforeCorrected-2&&record.ConfirmedQuantity==beforeCorrected,"original-report-and-confirmed-count-preserved");

        var own=await Create(manager,2);
        using(var r=await Step(manager,own.Case,"claim")) { }
        using(var r=await Recount(admin,own.Count)) { }
        using(var r=await Save(manager,own.Case)) { }
        using(var r=await Step(manager,own.Case,"approve")) Check((await Case(own.Case)).Status=="SUBMITTED","manager-cannot-approve-own-proposal");
        using(var r=await Step(admin,own.Case,"approve")) Check((await Case(own.Case)).Status=="SUBMITTED","recounter-cannot-approve-proposal");
        using(var r=await Step(manager,own.Case,"recall")) Check((await Case(own.Case)).Status=="INVESTIGATING","proposer-can-withdraw-before-approval");
        decimal beforeCancel=await Stock();
        using(var r=await Step(manager,own.Case,"cancel",note:"Biên bản đếm lại cần xác minh; hủy phiên để đếm lại từ đầu."))
            Check((await Case(own.Case)).Status=="CANCELLED"&&(await Count(own.Count)).Status=="CANCELLED"&&await Stock()==beforeCancel,"manager-can-cancel-incorrect-recount-without-changing-stock");

        var held=await Create(op,2);
        using(var r=await Step(op,held.Case,"claim")) { }
        using(var r=await Recount(admin,held.Count)) { }
        var order=new SalesOrder{OrderCode="CS-H-"+Guid.NewGuid().ToString("N")[..12],WarehouseId=1,CustomerId=await db.Customers.Select(c=>c.CustomerId).FirstAsync(),OrderDate=DateTime.UtcNow,Status="APPROVED"};
        db.Add(order); await db.SaveChangesAsync();
        var orderLine=new SalesOrderDetail{SalesOrderId=order.SalesOrderId,ProductId=productId,Quantity=await Stock(),UnitPrice=1};
        db.Add(orderLine); await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES({orderLine.SalesOrderDetailId},{orderLine.Quantity})");
        using(var r=await Save(op,held.Case)) Check(r.StatusCode==HttpStatusCode.OK&&(await Case(held.Case)).Status=="INVESTIGATING","held-stock-conflict-blocks-proposal");
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.SalesReservations WHERE SalesOrderDetailId={orderLine.SalesOrderDetailId}");

        var stale=await Create(op,2);
        int destination=await db.WarehouseLocations.Where(l=>l.WarehouseId==1&&l.IsActive&&!l.IsQuarantine&&l.LocationId!=locationId).Select(l=>l.LocationId).FirstAsync();
        var transfer=new StockTransfer{TransferCode="CS-T-"+Guid.NewGuid().ToString("N")[..12],FromWarehouseId=1,ToWarehouseId=1,CreatedBy=users["manager"].EmployeeId!.Value,TransferDate=DateTime.UtcNow};
        db.Add(transfer); await db.SaveChangesAsync();
        db.Add(new StockTransferDetail{TransferId=transfer.TransferId,FromWarehouseId=1,ToWarehouseId=1,ProductId=productId,FromLocationId=locationId,ToLocationId=destination,Quantity=1});
        await db.SaveChangesAsync();
        await new StockPostingService(db).PostAsync("TRANSFER",transfer.TransferId,transfer.CreatedBy,Guid.NewGuid(),default);
        using(var r=await Step(op,stale.Case,"claim")) { }
        using(var r=await Save(op,stale.Case)) Check(r.StatusCode==HttpStatusCode.OK&&(await Case(stale.Case)).Status=="INVESTIGATING","stock-change-blocks-stale-proposal");
        using(var r=await Step(manager,stale.Case,"cancel",note:"Tồn đã biến động; cần chụp lại và kiểm đếm lại."))
            Check((await Case(stale.Case)).Status=="CANCELLED"&&(await Count(stale.Count)).Status=="CANCELLED","manager-can-close-stale-case-for-new-count");
        using(var disabled=Factory(false))
        {
            using var legacy=await Login("operator",disabled);
            using var r=await legacy.GetAsync("/CountShortages"); Check(r.StatusCode==HttpStatusCode.NotFound,"disabled-feature-hides-endpoints");
            var oldCount=await Create(legacy,0,enabled:false);
            Check(!await db.Set<CountShortageScope>().AnyAsync(s=>s.StockCheckId==oldCount.Count),"disabled-feature-keeps-legacy-count-path");
        }
        Check(!await db.Stock.AnyAsync(s=>s.Quantity<0),"no-negative-stock");
        await db.Database.ExecuteSqlRawAsync("DBCC CHECKDB WITH NO_INFOMSGS");
        Console.WriteLine($"PASS COUNT-SHORTAGE COMPLETE: {checks} assertions; database {settings.InitialCatalog}");
        return 0;
    }
    private static Dictionary<string,string> Inputs(string html)
    {
        var result=new Dictionary<string,string>();
        foreach(Match tag in Regex.Matches(html,"<input\\b[^>]*>",RegexOptions.IgnoreCase))
        {
            var attrs=Regex.Matches(tag.Value,"([\\w-]+)=\"([^\"]*)\"").Cast<Match>().ToDictionary(m=>m.Groups[1].Value,m=>WebUtility.HtmlDecode(m.Groups[2].Value),StringComparer.OrdinalIgnoreCase);
            if(attrs.TryGetValue("name",out string? name)) result[name]=attrs.GetValueOrDefault("value","");
        }
        return result;
    }
    private static string Token(string html)=>Inputs(html)["__RequestVerificationToken"];
}
