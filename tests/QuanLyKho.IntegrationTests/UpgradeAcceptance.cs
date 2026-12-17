using System.Diagnostics;
using System.Net;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class UpgradeAcceptance
{
    internal static async Task<int> RunAsync()
    {
        string connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")??"";
        await IsolatedCopy.RequireAsync(connection);
        await using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options);
        using var factory=new WebApplicationFactory<Program>().WithWebHostBuilder(host=>
        {
            host.UseEnvironment("Development").UseContentRoot(Directory.GetCurrentDirectory())
                .UseSetting("ConnectionStrings:DefaultConnection",connection).UseSetting("DepartmentRequests:Enabled","true")
                .UseSetting("CountShortages:Enabled","true").UseSetting("DemoQuickLogin:Enabled","false");
            host.ConfigureTestServices(s=>{s.AddDataProtection().UseEphemeralDataProtectionProvider();s.AddLogging(l=>l.ClearProviders());});
        });
        int checks=0;
        void Check(bool ok,string test)
        {
            if(!ok) throw new InvalidOperationException(test);
            Console.WriteLine($"PASS UPGRADE-{++checks:D2} {test}");
        }
        var midnight=new DateTime(2026,12,12,17,0,0,DateTimeKind.Utc);
        var localDay=new DateOnly(2026,12,13);
        Check(WarehouseTime.Day(midnight.AddTicks(-1))==localDay.AddDays(-1)&&WarehouseTime.Day(midnight)==localDay
            && WarehouseTime.StartUtc(localDay)==midnight&&WarehouseTime.EndUtc(localDay)==midnight.AddDays(1),"vietnam-midnight-exclusive-end");
        string password=Guid.NewGuid().ToString("N");
        var names=new[]{"admin","huyen.ketoan","linh.ketoan","operator","operator-b"};
        foreach(var account in await db.Users.Where(u=>names.Contains(u.UserName)).ToArrayAsync())
            account.PasswordHash=new PasswordHasher<WarehouseUser>().HashPassword(account,password);
        await db.SaveChangesAsync();
        string Token(string html)=>WebUtility.HtmlDecode(Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
        async Task<HttpResponseMessage> Post(HttpClient client,string route,Dictionary<string,string> values,string html)
        {
            values["__RequestVerificationToken"]=Token(html);
            return await client.PostAsync(route,new FormUrlEncodedContent(values));
        }
        async Task<HttpClient> Login(string name)
        {
            var client=factory.CreateClient(new(){AllowAutoRedirect=false});
            using var login=await Post(client,"/Account/Login",new(){{"UserName",name},{"Password",password}},await client.GetStringAsync("/Account/Login"));
            Check(login.StatusCode==HttpStatusCode.Redirect,"login-"+name);
            return client;
        }
        using var admin=await Login(names[0]);
        using var head=await Login(names[1]);
        using var employee=await Login(names[2]);
        using var warehouse=await Login(names[3]);
        using var other=await Login(names[4]);
        string home=await admin.GetStringAsync("/");
        Check((await admin.GetStringAsync("/health/ready"))=="Healthy","schema-ready");
        Check((await admin.GetAsync("/DemoAccounts")).StatusCode==HttpStatusCode.NotFound,"demo-picker-off");
        var links=Regex.Matches(home,"href=\"(/Inventory\\?[^\"]*productId=[^\"]*)\"").Select(m=>WebUtility.HtmlDecode(m.Groups[1].Value)).ToArray();
        Check(links.Length>0&&links.All(h=>h.Contains("warehouseId=")),"stock-links-retain-warehouse");
        int withoutRow=0;
        foreach(string href in links)
        {
            string html=WebUtility.HtmlDecode(await admin.GetStringAsync(href));
            if(html.Contains("chưa có dòng tồn"))withoutRow++;
            Check(html.Contains("Đủ điều kiện xuất")&&html.Contains("Có thể cấp"),"stock-summary");
        }
        Check(withoutRow>0,"zero-balance-without-stock-row");
        Check((await other.GetAsync("/Inventory?warehouseId=1&productId=1")).Headers.Location?.OriginalString.Contains("Denied")==true,"warehouse-scope");
        Check((await employee.GetAsync("/Inventory/Balance")).Headers.Location?.OriginalString.Contains("Denied")==true,"requester-no-reconciliation");
        string poTag="UP-"+Guid.NewGuid().ToString("N")[..10];
        var customer=await db.Customers.Select(c=>c.CustomerId).FirstAsync();
        var previousDay=new SalesOrder{OrderCode=poTag+"A",CustomerId=customer,WarehouseId=1,OrderDate=midnight.AddSeconds(-1),CreatedByUserId=1};
        var nextDay=new SalesOrder{OrderCode=poTag+"B",CustomerId=customer,WarehouseId=1,OrderDate=midnight,CreatedByUserId=1};
        db.SalesOrders.AddRange(previousDay,nextDay);
        await db.SaveChangesAsync();
        string filter="/Sales?search="+poTag+"&from=2026-12-13&to=2026-12-13";
        var selected=await admin.GetStringAsync(filter);
        Check(selected.Contains(nextDay.OrderCode)&&!selected.Contains(previousDay.OrderCode),"sales-filter-local-midnight");
        Check((await admin.GetStringAsync("/Sales/Details/"+previousDay.SalesOrderId)).Contains("12/12/2026 23:59")
            &&(await admin.GetStringAsync("/Sales/Details/"+nextDay.SalesOrderId)).Contains("13/12/2026 00:00"),"sales-details-local-midnight");
        var po=new PurchaseOrder{SupplierId=await db.Suppliers.Where(s=>s.IsActive).Select(s=>s.SupplierId).FirstAsync(),WarehouseId=1,OrderDate=WarehouseTime.Today,OrderCode=poTag};
        db.PurchaseOrders.Add(po);
        await db.SaveChangesAsync();
        var line=new PurchaseOrderDetail{PurchaseOrderId=po.PurchaseOrderId,ProductId=1,Quantity=10,UnitPrice=100};
        db.PurchaseOrderDetails.Add(line);
        await db.SaveChangesAsync();
        string detail="/Purchases/Details/"+po.PurchaseOrderId;
        async Task Approve(string html)
        {
            var version=Regex.Match(html,"name=\"version\" value=\"([^\"]+)\"").Groups[1].Value;
            using var result=await Post(admin,"/Purchases/Approve/"+po.PurchaseOrderId,new(){{"version",version}},html);
            if(result.StatusCode!=HttpStatusCode.Redirect)throw new Exception("Unexpected purchase response "+result.StatusCode);
        }
        var stale=await admin.GetStringAsync(detail);
        await db.PurchaseOrderDetails.Where(l=>l.OrderDetailId==line.OrderDetailId).ExecuteUpdateAsync(set=>set.SetProperty(l=>l.Quantity,8));
        await Approve(stale);
        Check(await db.PurchaseOrders.AnyAsync(o=>o.PurchaseOrderId==po.PurchaseOrderId&&o.Status=="NEW"),"stale-approval-blocked");
        var fresh=await admin.GetStringAsync(detail);
        await Task.WhenAll(Approve(fresh),Approve(fresh));
        Check(await db.PurchaseOrders.AnyAsync(o=>o.PurchaseOrderId==po.PurchaseOrderId&&o.Status=="APPROVED")
            &&await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.ActivityLogs WHERE TableName='PurchaseOrders' AND ActionName='APPROVE' AND RecordId={po.PurchaseOrderId.ToString()} AND UserId IS NOT NULL").SingleAsync()==1,
            "two-concurrent-approvals-one-actor-record");
        Check(WebUtility.HtmlDecode(await admin.GetStringAsync(detail)).Contains("Người duyệt"),"approval-on-document");
        Check(new SupplyRow{Enabled=true,Minimum=8,Target=12,Available=7,Held=3,DepartmentDemand=2,SalesDemand=1,Incoming=1,Multiple=4}.Suggested==8,
            "pack-rounding-without-double-counting-reservations");
        Check((await employee.GetAsync("/Supply")).Headers.Location?.OriginalString.Contains("Denied")==true,"requester-no-supply");
        string plan=await admin.GetStringAsync("/Supply");
        Check(plan.Contains("data-supply="),"planning-view");
        async Task<SupplyRow> CurrentPlan()=>await SupplyPlanning.Query(db,WarehouseTime.Today).SingleAsync(s=>s.ProductId==1&&s.WarehouseId==1);
        using var rules=await Post(admin,"/Supply/Rule",new(){{"warehouseId","1"},{"productId","1"},{"minimum","100"},{"target","120"},{"enabled","true"}},plan);
        var before=await CurrentPlan();
        Check(before.Minimum==100&&before.Target==120&&before.Suggested>0,"per-warehouse-planning-rule");
        using var arrival=await Post(admin,"/Purchases/Arrival/"+po.PurchaseOrderId,new(){{"expectedOn",WarehouseTime.Today.ToString("yyyy-MM-dd")}},fresh);
        var after=await CurrentPlan();
        Check(after.Incoming-before.Incoming==8&&before.Suggested-after.Suggested==8,"confirmed-remaining-po-reduces-suggestion");
        var byWarehouse=await admin.GetStringAsync("/Supply?warehouseId=1&status=LOW");
        Check(byWarehouse.Contains(poTag)&&byWarehouse.Contains(detail),"arrival-links-to-source-order");
        int orders=await db.PurchaseOrders.CountAsync();
        using var preview=await admin.GetAsync("/Purchases/Create?planWarehouse=1&planProduct=1");
        Check(preview.IsSuccessStatusCode&&orders==await db.PurchaseOrders.CountAsync(),"planning-preview-does-not-place-order");
        const int partial=5;
        var partialRequest=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==partial);
        Check(partialRequest.Status=="PARTIALLY_ISSUED","fresh-partial-fixture");
        int postingCount=await db.StockPostings.CountAsync();
        string route="/DepartmentRequests/Details/"+partial;
        var form=new Dictionary<string,string>{{"step","close"},{"version",Convert.ToBase64String(partialRequest.Version)},{"note","Kết thúc kiểm thử"}};
        using(var denied=await Post(employee,"/DepartmentRequests/Transition/"+partial,form,await employee.GetStringAsync(route)))
            Check(denied.Headers.Location?.OriginalString.Contains("Denied")==true,"requester-cannot-close");
        using(var done=await Post(head,"/DepartmentRequests/Transition/"+partial,form,await head.GetStringAsync(route)))
            Check(await db.DepartmentRequests.AnyAsync(r=>r.RequestId==partial&&r.Status=="CLOSED")&&await db.StockPostings.CountAsync()==postingCount,"closing-remainder-does-not-move-stock");
        Check(Regex.IsMatch(await employee.GetStringAsync(route),"data-pending[^>]*>0(\\.0+)?</td>"),"closed-zero-pending");
        var operations=await admin.GetStringAsync("/Operations");
        async Task SetMode(int id)
        {
            using var save=await Post(admin,"/Operations/Warehouse",new(){{"warehouseId",id.ToString()},{"mode","1"},{"recountEnabled","true"}},operations);
            if(save.StatusCode!=HttpStatusCode.Redirect)throw new Exception("Unexpected warehouse response");
        }
        await SetMode(1);
        Check(!await db.Database.SqlQuery<int>($"SELECT WarehouseId AS Value FROM dbo.WarehouseOperations WHERE WarehouseId=1 AND ReservationMode=1").AnyAsync(),"unfunded-open-orders-block-holds");
        await SetMode(2);
        Check(await db.Database.SqlQuery<int>($"SELECT WarehouseId AS Value FROM dbo.WarehouseOperations WHERE WarehouseId=2 AND ReservationMode=1 AND RecountEnabled=1").AnyAsync(),"pilot-second-warehouse-holds-recounts");
        var delivery=new Delivery{ExportId=1,DeliveryAddress="QA giao hàng",DeliveryCode=poTag,DeliveryStatus="SHIPPING"};
        db.Deliveries.Add(delivery);
        await db.SaveChangesAsync();
        string deliveryPath="/Deliveries/Status/"+delivery.DeliveryId;
        using(var bad=await Post(admin,deliveryPath,new(){{"status","FAILED"}},home))
            Check(await db.Deliveries.AnyAsync(d=>d.DeliveryId==delivery.DeliveryId&&d.DeliveryStatus=="SHIPPING"),"failed-delivery-requires-reason");
        using(var good=await Post(admin,deliveryPath,new(){{"status","FAILED"},{"reason","Test receiver absent"}},home))
            Check(WebUtility.HtmlDecode(await admin.GetStringAsync("/Exports/Details/1")).Contains("Test receiver absent")&&await db.StockPostings.CountAsync()==postingCount,"failed-delivery-audited-no-stock-change");
        using(var retry=await Post(admin,deliveryPath,new(){{"status","SHIPPING"}},home))
            Check(await db.Deliveries.AnyAsync(d=>d.DeliveryId==delivery.DeliveryId&&d.DeliveryStatus=="SHIPPING"),"retry-delivery");
        var source=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==1&&s.ProductId>=5&&s.Quantity>=10).OrderBy(s=>s.ProductId).FirstAsync();
        var bins=await db.WarehouseLocations.Where(l=>l.WarehouseId==1&&l.IsActive&&!l.IsQuarantine)
            .OrderBy(l=>l.LocationId).ToArrayAsync();
        var second=bins.First(l=>l.LocationId!=source.LocationId);
        var first=bins.Single(l=>l.LocationId==source.LocationId);
        int actor=await db.Database.SqlQuery<int>($"SELECT EmployeeId AS Value FROM dbo.Users WHERE UserName='operator'").SingleAsync();
        var transfer=new StockTransfer{FromWarehouseId=1,ToWarehouseId=1,TransferCode=poTag,TransferDate=DateTime.UtcNow,CreatedBy=actor};
        db.StockTransfers.Add(transfer);
        db.ProductBarcodes.Add(new(){ProductId=source.ProductId,Barcode=poTag});
        await db.SaveChangesAsync();
        db.StockTransferDetails.Add(new(){TransferId=transfer.TransferId,FromWarehouseId=1,ToWarehouseId=1,ProductId=source.ProductId,
            FromLocationId=source.LocationId,ToLocationId=second.LocationId,Quantity=3});
        await db.SaveChangesAsync();
        await new StockPostingService(db).PostAsync("TRANSFER",transfer.TransferId,actor,Guid.NewGuid(),default);
        string create="/DepartmentRequests/Create";
        using var created=await Post(employee,create,new(){{"WarehouseId","1"},{"Purpose",poTag},{"intent","submit"},
            {"Lines[0].ProductId",source.ProductId.ToString()},{"Lines[0].Quantity","6"}},await employee.GetStringAsync(create));
        Check(created.StatusCode==HttpStatusCode.Redirect,"employee-submits");
        int id=await db.DepartmentRequests.Where(r=>r.Purpose==poTag).Select(r=>r.RequestId).SingleAsync();
        string document="/DepartmentRequests/Details/"+id;
        async Task Step(HttpClient user,string step)
        {
            string version=Convert.ToBase64String(await db.DepartmentRequests.Where(r=>r.RequestId==id).Select(r=>r.Version).SingleAsync());
            using var result=await Post(user,"/DepartmentRequests/Transition/"+id,new(){{"step",step},{"version",version}},await user.GetStringAsync(document));
            Check(result.Headers.Location?.OriginalString==document,"approval-"+step);
        }
        var submitted=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==id);
        Check(submitted.RequestCode.StartsWith("YCX-"+WarehouseTime.Day(submitted.CreatedAt).ToString("yyyyMMdd")+"-"),"code-matches-vietnam-day");
        using var revise=await Post(head,"/DepartmentRequests/Transition/"+id,new(){{"step","revision"},{"targetProductId",source.ProductId.ToString()},
            {"version",Convert.ToBase64String(submitted.Version)},{"note","Đối chiếu nhu cầu"}},await head.GetStringAsync(document));
        var draft=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==id);
        Check(draft.Status=="DRAFT"&&WebUtility.HtmlDecode(await employee.GetStringAsync(document)).Contains("Trưởng phòng yêu cầu điều chỉnh"),"targeted-revision");
        using var explain=await Post(employee,"/DepartmentRequests/Transition/"+id,new(){{"step","submit"},{"version",Convert.ToBase64String(draft.Version)},
            {"note","Giữ nguyên vì chia cho sáu người"}},await employee.GetStringAsync(document));
        Check(await db.DepartmentRequests.AnyAsync(r=>r.RequestId==id&&r.Status=="SUBMITTED")&&
            await db.DepartmentRequestEvents.AnyAsync(e=>e.RequestId==id&&e.Action=="EXPLAIN"),"explained-resubmission-is-audited");
        await Step(head,"department");
        await Step(admin,"warehouse");
        string issueHtml=await warehouse.GetStringAsync(document);
        string lineId=(await db.DepartmentRequestLines.SingleAsync(l=>l.RequestId==id)).LineId.ToString();
        string issueKey=Guid.NewGuid().ToString();
        Task<HttpResponseMessage> Scan(string product,string location)=>Post(warehouse,"/DepartmentRequests/Issue/"+id,new(){
            {"requestId",issueKey},
            {"lines[0].LineId",lineId},{"lines[0].Quantity","1"},{"lines[0].LocationId",first.LocationId.ToString()},
            {"lines[0].ScannedProduct",product},{"lines[0].ScannedLocation",location},
            {"lines[1].LineId",lineId},{"lines[1].Quantity","1"},{"lines[1].LocationId",second.LocationId.ToString()},
            {"lines[1].ScannedProduct",poTag},{"lines[1].ScannedLocation",second.LocationCode}
        },issueHtml);
        var initial=await db.StockPostings.CountAsync();
        using var wrongProduct=await Scan("NOT-SKU",first.LocationCode);
        using var wrongBin=await Scan(poTag,second.LocationCode);
        Check(wrongProduct.StatusCode==HttpStatusCode.OK&&wrongBin.StatusCode==HttpStatusCode.OK&&await db.StockPostings.CountAsync()==initial,"wrong-product-or-bin-no-movement");
        using var issued=await Scan(poTag,first.LocationCode);
        using var replay=await Scan(poTag,first.LocationCode);
        Check(issued.StatusCode==HttpStatusCode.Redirect&&replay.StatusCode==HttpStatusCode.Redirect&&await db.StockPostings.CountAsync()==initial+1
            &&await db.DepartmentRequests.AnyAsync(r=>r.RequestId==id&&r.Status=="PARTIALLY_ISSUED"),"barcode-split-across-two-bins-replay");
        var staffReceipt=await employee.GetStringAsync(document);
        Check(!staffReceipt.Contains(first.LocationCode)&&!staffReceipt.Contains(second.LocationCode)&&staffReceipt.Contains("/Receive/"),"handover-private-receipt");
        Console.WriteLine("SCAN DOCUMENT "+document);
        using var rejectCreated=await Post(employee,create,new(){{"WarehouseId","1"},{"Purpose",poTag+"-reject"},{"intent","submit"},
            {"Lines[0].ProductId",source.ProductId.ToString()},{"Lines[0].Quantity","50000"}},await employee.GetStringAsync(create));
        var rejected=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.Purpose==poTag+"-reject");
        string rejectedPath="/DepartmentRequests/Details/"+rejected.RequestId;
        using var reject=await Post(head,"/DepartmentRequests/Transition/"+rejected.RequestId,new(){{"step","reject"},
            {"version",Convert.ToBase64String(rejected.Version)},{"note","Vượt định mức"}},await head.GetStringAsync(rejectedPath));
        string declined=WebUtility.HtmlDecode(await employee.GetStringAsync(rejectedPath));
        Check(declined.Contains("data-request-status=\"REJECTED\"")&&Regex.IsMatch(declined,@"data-pending[^>]*>0(\.0+)?</td>")&&
            !declined.Contains("Kho chưa đủ hàng"),"rejected-no-stale-quantity-or-warning");
        var pages=new[]{"/","/Inventory/Balance?from=2026-01-01&to=2026-12-31","/Transfers","/Returns?kind=customer","/Inventory/History","/DepartmentRequests?work=true"};
        var timings=new System.Collections.Concurrent.ConcurrentBag<long>();
        await Task.WhenAll(new[]{admin,warehouse,other}.Select(async client=>{
            for(int i=0;i<4;i++)
            foreach(var page in pages)
            {
                var timer=Stopwatch.StartNew();
                using var result=await client.GetAsync(page);
                if(!result.IsSuccessStatusCode)throw new Exception(page+" "+result.StatusCode);
                timings.Add(timer.ElapsedMilliseconds);
            }
        }));
        Check(timings.Count==72,$"local-3-sessions-72-reads-p95-{timings.Order().ElementAt(68)}ms");
        Check(await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM dbo.Stock s FULL OUTER JOIN
                (SELECT WarehouseId,LocationId,ProductId,SUM(QuantityChange) Delta FROM dbo.StockHistory GROUP BY WarehouseId,LocationId,ProductId) h
                ON h.WarehouseId=s.WarehouseId AND h.LocationId=s.LocationId AND h.ProductId=s.ProductId
            WHERE ISNULL(s.Quantity,0)<>ISNULL(h.Delta,0) OR s.Quantity<0
            """).SingleAsync()==0,"ledger-reconciliation");
        Console.WriteLine($"UPGRADE COMPLETE {checks}");
        return 0;
    }
}
