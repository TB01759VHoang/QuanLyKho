using System.Net;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static partial class RoleAcceptance
{
    static int passed;
    static void Check(bool ok,string task)
    {
        if(!ok)throw new InvalidOperationException(task);
        Console.WriteLine($"PASS ROLE-{++passed:D3} {task}");
    }
    static async Task Expect<T>(Func<Task> action,string task) where T:Exception
    {
        try{await action();}
        catch(T){Check(true,task);return;}
        throw new InvalidOperationException("Expected "+typeof(T).Name+" "+task);
    }

    internal static async Task<int> RunAsync()
    {
        string connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")??"";
        bool lots=Environment.GetEnvironmentVariable("QLK_ROLES_WITH_LOTS")=="1";
        await IsolatedCopy.RequireAsync(connection,lots);
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);
        using var factory=new WebApplicationFactory<Program>().WithWebHostBuilder(host=>
        {
            host.UseEnvironment("Development").UseContentRoot(Directory.GetCurrentDirectory())
                .UseSetting("ConnectionStrings:DefaultConnection",connection).UseSetting("DepartmentRequests:Enabled","true")
                .UseSetting("CountShortages:Enabled","true").UseSetting("DemoQuickLogin:Enabled","false");
            host.ConfigureTestServices(s=>{s.AddDataProtection().UseEphemeralDataProtectionProvider();s.AddLogging(l=>l.ClearProviders());});
        });
        string password=Guid.NewGuid().ToString("N");
        var names=new[]{"admin","huyen.ketoan","linh.ketoan","operator","operator-b","manager","sales","tuan.sanxuat","mai.ketoan","trang.ketoan"};
        var principals=new Dictionary<string,ClaimsPrincipal>();
        foreach(var account in await db.Users.Where(u=>names.Contains(u.UserName)).ToArrayAsync())
        {
            account.PasswordHash=new PasswordHasher<WarehouseUser>().HashPassword(account,password);
            principals[account.UserName]=(await new AccountAccess(db).PrincipalAsync(account,default))!;
        }
        await db.SaveChangesAsync();
        async Task<HttpResponseMessage> Post(HttpClient client,string route,Dictionary<string,string> values,string html)
        {
            values["__RequestVerificationToken"]=Field(html,"__RequestVerificationToken");
            return await client.PostAsync(route,new FormUrlEncodedContent(values));
        }
        using var secondSite=factory.WithWebHostBuilder(h=>h.UseSetting("QAStation","second"));
        int loginCount=0;
        async Task<HttpClient> Login(string name)
        {
            var client=(++loginCount<=10?factory:secondSite).CreateClient(new(){AllowAutoRedirect=false});
            using var login=await Post(client,"/Account/Login",new(){{"UserName",name},{"Password",password}},await client.GetStringAsync("/Account/Login"));
            Check(login.StatusCode==HttpStatusCode.Redirect,"login-"+name);
            return client;
        }

        if(lots)
        {
            using var chief=await Login("admin");
            await db.Database.ExecuteSqlRawAsync("""
                INSERT dbo.InventoryLots(ProductId,LotCode,IsVerified,ExpiryDate) VALUES(7,'TEST-A',1,'20291231'),(7,'TEST-B',1,'20291231');
                INSERT dbo.StockLotBalances(WarehouseId,LocationId,ProductId,LotId,Quantity)
                SELECT 1,1,7,LotId,CASE WHEN LotCode='TEST-A' THEN 30 ELSE 170 END FROM dbo.InventoryLots WHERE ProductId=7;
                """);
            var recallScreen=await chief.GetStringAsync("/Inventory/Recalls");
            var trace=await Post(chief,"/Inventory/Recall",new(){{"product","SP-000007"},{"lot","TEST-A"},{"reference","Diễn tập nhà cung cấp"}},recallScreen);
            Check(trace.StatusCode==HttpStatusCode.Redirect&&WebUtility.HtmlDecode(await chief.GetStringAsync("/Inventory/Recalls")).Contains("TEST-A"),"KK05 lot recall assigned");
            await Expect<SqlException>(()=>db.Database.ExecuteSqlRawAsync("UPDATE b SET Quantity=29 FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId WHERE l.LotCode='TEST-A'"),"KK05 recalled lot frozen");
            Check(await db.Database.ExecuteSqlRawAsync("UPDATE b SET Quantity=169 FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId WHERE l.LotCode='TEST-B'")==1,"KK05 same SKU other lot unaffected");
            await db.Database.ExecuteSqlRawAsync("UPDATE b SET Quantity=170 FROM dbo.StockLotBalances b JOIN dbo.InventoryLots l ON l.LotId=b.LotId WHERE l.LotCode='TEST-B'");
            int task=await db.Database.SqlQueryRaw<int>("SELECT TaskId AS Value FROM dbo.RecallWork").SingleAsync();
            Task<HttpResponseMessage> Trace(int collected,int used)=>Post(chief,"/Inventory/Reconcile/"+task,new(){
                {"recovered",collected.ToString()},{"consumed",used.ToString()},{"evidence","Tổng hợp thu hồi"}},recallScreen);
            Check((await Trace(25,6)).StatusCode==HttpStatusCode.Conflict,"KK05 reject over-count");
            Check((await Trace(25,2)).StatusCode==HttpStatusCode.Redirect&&await db.Database.SqlQueryRaw<decimal>("SELECT Quantity-Recovered-Consumed AS Value FROM dbo.RecallWork").SingleAsync()==3,"KK05 25 plus 2 plus 3 pending");
            Check((await Trace(28,2)).StatusCode==HttpStatusCode.Redirect&&await db.Database.SqlQueryRaw<int>("SELECT RecallId AS Value FROM dbo.LotRecalls WHERE ClosedAt IS NOT NULL").AnyAsync(),"KK05 close only at balance");
            Check(!await db.Database.SqlQueryRaw<int>("SELECT ProductId AS Value FROM dbo.ProductLotSettings WHERE TrackingEnabled=1").AnyAsync(),"KK04 activation guard remains");
            Console.WriteLine($"PASS recalls {passed} checks");
            return 0;
        }
        var ct=CancellationToken.None;
        var op=principals["operator"];var mgr=principals["manager"];var employee=principals["linh.ketoan"];var head=principals["huyen.ketoan"];
        var service=new DepartmentRequestService(db);
        using var warehouse=await Login("operator");using var requester=await Login("linh.ketoan");
        string route="/DepartmentBatches?warehouseId=1";
        Check((await requester.GetAsync(route)).Headers.Location?.OriginalString.Contains("Denied")==true,"XK08 no requester balances");
        await Expect<UnauthorizedAccessException>(()=>service.ScreenAsync(op,2,"fifo",null,ct),"XK08 warehouse scope");
        string html=await warehouse.GetStringAsync(route);
        Check(html.Contains("batchRule")&&html.Contains("data-allocated"),"XK08 real preview");
        async Task<string> Version(int id)=>Convert.ToBase64String((await db.DepartmentRequests.AsNoTracking().SingleAsync(x=>x.RequestId==id)).Version);
        async Task<int> Create(int qty,bool approved=true)
        {
            var id=await service.CreateAsync(employee,new(){WarehouseId=1,Purpose="QA đợt cấp",Lines=[new(){ProductId=5,Quantity=qty}]},true,ct);
            if(approved)
            {
                await service.TransitionAsync(head,id,await Version(id),"department",null,ct);
                await service.TransitionAsync(mgr,id,await Version(id),"warehouse",null,ct);
            }
            return id;
        }
        // Only seed the isolated QA fixture. Actual issues below always use the application and SQL posting code.
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Stock SET Quantity=10 WHERE ProductId=5 AND WarehouseId=1 AND LocationId=1");
        int[] ids=[await Create(6),await Create(5),await Create(4)];
        int pending=await Create(8,false);
        decimal[] Shares(DepartmentPlan plan)=>ids.Select(id=>plan.Allocations.Single(a=>a.Line.RequestId==id).Quantity).ToArray();
        Task<BatchScreen> Preview(string p="fifo")=>service.ScreenAsync(op,1,p,null,ct);
        var preview=await Preview();
        Check(Shares(preview.Plan!).SequenceEqual([6m,4m,0m])&&preview.Plan!.Allocations.All(a=>a.Line.RequestId!=pending),"XK08 FIFO excludes unapproved");
        Check(Shares((await Preview("ratio")).Plan!).SequenceEqual([4m,3m,3m]),"XK08 ratio");
        Check(Shares((await Preview("whole")).Plan!).SequenceEqual([6m,0m,4m]),"XK08 whole");
        await service.PriorityAsync(mgr,ids[2],"Khẩn",false,ct);
        Check(Shares((await Preview("urgent")).Plan!).SequenceEqual([6m,0m,4m]),"XK08 urgent");
        await Expect<DepartmentRequestException>(()=>service.StartBatchAsync(op,1,"fifo",preview.Digest!,ct),"XK08 stale preview");
        html=await warehouse.GetStringAsync(route);
        var start=await Post(warehouse,"/DepartmentBatches/Pick",new(){{"warehouseId","1"},{"policy","fifo"},{"digest",Field(html,"digest")}},html);
        Check(start.StatusCode==HttpStatusCode.Redirect,"XK08 HTTP pick");
        var current=await Preview();
        var batch=current.Batch!.BatchId;
        Task<decimal> Balance()=>db.Database.SqlQueryRaw<decimal>("SELECT Available AS Value FROM dbo.SalesAvailability WHERE ProductId=5 AND WarehouseId=1").SingleAsync();
        Check(await Balance()==0,"XK08 holds at pick");
        await Expect<DepartmentRequestException>(()=>service.StartBatchAsync(mgr,1,"fifo",current.Batch.PlanHash,ct),"QL05 second picker");
        await Expect<UnauthorizedAccessException>(()=>service.FinishBatchAsync(mgr,1,batch,false,ct),"XK08 owner");
        await Expect<SqlException>(()=>db.Database.ExecuteSqlRawAsync("UPDATE dbo.Stock SET Quantity=9 WHERE ProductId=5 AND LocationId=1"),"XK08 bin protected");
        await service.FinishBatchAsync(op,1,batch,true,ct);
        Check(await Balance()==10,"XK08 cancel releases");
        var screen=await Preview();
        batch=await service.StartBatchAsync(op,1,"fifo",screen.Digest!,ct);
        await service.PriorityAsync(mgr,ids[2],"Kết thúc khẩn",true,ct);
        await Expect<DepartmentRequestException>(()=>service.FinishBatchAsync(op,1,batch,false,ct),"XK08 change after pick");
        await service.FinishBatchAsync(op,1,batch,true,ct);
        screen=await Preview();batch=await service.StartBatchAsync(op,1,"fifo",screen.Digest!,ct);
        async Task<int> Posts()=>await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.DepartmentIssues WHERE DepartmentRequestId IN ({ids[0]},{ids[1]},{ids[2]})").SingleAsync();
        await db.Database.ExecuteSqlRawAsync("CREATE OR ALTER TRIGGER dbo.QaStopSecond ON dbo.DepartmentIssues AFTER INSERT AS IF EXISTS(SELECT 1 FROM inserted i JOIN dbo.DepartmentRequestLines l ON l.RequestId=i.DepartmentRequestId WHERE l.ProductId=5 AND l.Quantity=5) THROW 53500,'QA fault',1;");
        try
        {
            try{await service.FinishBatchAsync(op,1,batch,false,ct);throw new Exception("Fault was not raised");}
            catch(SqlException e)when(e.Number==53500){Check(await Posts()==0&&(await Preview()).Batch?.State=="PICKING","XK08 rollback midway");}
        }
        finally{await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS dbo.QaStopSecond");}
        html=await warehouse.GetStringAsync(route);
        Check(html.Contains("name=\"counted\""),"XK08 real pick list");
        var finish=await Post(warehouse,"/DepartmentBatches/Finish",new(){{"warehouseId","1"},{"batchId",batch.ToString()},{"intent","post"},{"counted","true"}},html);
        Check(finish.StatusCode==HttpStatusCode.Redirect&&await Posts()==2,"XK08 HTTP post");
        await service.FinishBatchAsync(op,1,batch,false,ct);
        Check(await Posts()==2&&await Balance()==0,"XK08 replay safe");
        var noStock=await Preview();
        Check(noStock.Plan!.IssueCount==0,"XK08 no empty issue");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Stock SET Quantity=5 WHERE ProductId=5 AND WarehouseId=1 AND LocationId=1");
        var second=await Preview();
        Check(second.Plan!.Allocations.Single(a=>a.Line.RequestId==ids[1]).Quantity==1&&second.Plan.Allocations.Single(a=>a.Line.RequestId==ids[2]).Quantity==4,"XK08 next round");
        var next=await service.StartBatchAsync(op,1,"fifo",second.Digest!,ct);
        async Task FinishTwice()
        {
            await using var other=new WarehouseDbContext(options);
            await new DepartmentRequestService(other).FinishBatchAsync(op,1,next,false,ct);
        }
        await Task.WhenAll(FinishTwice(),FinishTwice());
        Check(await Balance()==0&&await Posts()==4,"XK08 concurrent double submission");
        using var manager=await Login("manager");
        using var admin=await Login("admin");
        string checkList=WebUtility.HtmlDecode(await manager.GetStringAsync("/Imports"));
        Check(checkList.Contains("PN-20261118-000002")&&checkList.Contains("Phân công"),"DH01 waiting receipts");
        var assign=await Post(manager,"/Imports/Assign/2",new(){{"inspector",op.FindFirst(ClaimTypes.NameIdentifier)!.Value}},checkList);
        Check(assign.StatusCode==HttpStatusCode.Redirect&&WebUtility.HtmlDecode(await warehouse.GetStringAsync("/Imports")).Contains("Người kiểm · operator"),"DH01 authorized inspector");
        var supply=WebUtility.HtmlDecode(await manager.GetStringAsync("/Supply?warehouseId=1&search=SP-000006"));
        Check(supply.Contains("PN-20261118-000002")&&supply.Contains("dự kiến mua thêm 0")&&supply.Contains("Đề nghị mua 22"),"MH01 actual available and conditional forecast");
        var planPage=WebUtility.HtmlDecode(await manager.GetStringAsync("/Purchases/Create?planWarehouse=1&planProduct=6"));
        Check(planPage.Contains("PN-20261118-000002")&&planPage.Contains("OverlapReason"),"MH01 draft warning");
        Dictionary<string,string> purchase=new(){{"Code","QA-81"},{"WarehouseId","1"},{"SupplierId","2"},{"Lines[0].ProductId","6"},{"Lines[0].Quantity","1"},{"Lines[0].UnitPrice","75000"}};
        var blocked=await Post(manager,"/Purchases/Create",purchase,planPage);
        Check(blocked.StatusCode==HttpStatusCode.OK&&WebUtility.HtmlDecode(await blocked.Content.ReadAsStringAsync()).Contains("nêu lý do"),"MH01 duplicate reason required");
        purchase["OverlapReason"]="Khách cần hàng trước thời gian kiểm";
        var po=await Post(manager,"/Purchases/Create",purchase,planPage);
        Check(po.StatusCode==HttpStatusCode.Redirect,"QT03 manager draft creation");
        string path=po.Headers.Location!.OriginalString;
        int order=int.Parse(path.Split('/').Last());
        var ownerPage=await manager.GetStringAsync(path);var approval=await admin.GetStringAsync(path);
        var version=Field(approval,"version");
        Check(!ownerPage.Contains("/Purchases/Approve/")&&version!="","QT03 no self approval control");
        await Post(manager,"/Purchases/Approve/"+order,new(){{"version",version}},ownerPage);
        Check(await db.PurchaseOrders.AsNoTracking().AnyAsync(o=>o.PurchaseOrderId==order&&o.Status=="NEW"),"QT03 server blocks self approval");
        await Post(admin,"/Purchases/Approve/"+order,new(){{"version",version}},approval);
        Check(await db.PurchaseOrders.AsNoTracking().AnyAsync(o=>o.PurchaseOrderId==order&&o.Status=="APPROVED"),"QT03 independent approval");
        var buyer=await db.Users.SingleAsync(u=>u.UserName=="thao.muahang");
        db.UserRoles.Add(new(){RoleId=(await db.Roles.SingleAsync(r=>r.RoleName=="Nhân viên mua hàng")).RoleId,UserId=buyer.UserId});
        db.WarehouseEmployees.Add(new(){WarehouseId=1,EmployeeId=buyer.EmployeeId!.Value});
        await db.SaveChangesAsync();
        var buyerClaims=(await new AccountAccess(db).PrincipalAsync(buyer,ct))!;
        Check(Access.Can(buyerClaims,Access.PurchaseWrite)&&Access.Can(buyerClaims,Access.ViewPrices)&&Access.CanAccess(buyerClaims,1)&&!Access.Can(buyerClaims,Access.ApprovePurchase)&&!Access.Can(buyerClaims,Access.PostImport),"MH02 buyer segregation");
        var first=await service.DetailsAsync(employee,ids[0],Guid.NewGuid(),ct)??throw new Exception("request missing");
        int issue=first.Issues.Single().IssueId,line=first.Lines.Single().LineId;
        await service.InvestigateAsync(employee,ids[0],issue,line,5,"Thiếu 1","report",null,ct);
        var investigation=await service.DetailsAsync(mgr,ids[0],Guid.NewGuid(),ct);
        Check(investigation!.Cases.Single().Expected==6&&investigation.Cases.Single().Actual==5&&await Balance()==0,"NV02 report short leaves stock alone");
        await Expect<DepartmentRequestException>(()=>service.AcknowledgeAsync(employee,ids[0],issue,ct),"NV02 no forced receipt");
        await Expect<UnauthorizedAccessException>(()=>service.InvestigateAsync(employee,ids[0],issue,line,null,"Tự chốt","resolve",investigation.Cases[0].CaseId,ct),"NV02 independent review");
        await service.InvestigateAsync(mgr,ids[0],issue,line,null,"Đã bàn giao nốt","resolve",investigation.Cases[0].CaseId,ct);
        await service.AcknowledgeAsync(employee,ids[0],issue,ct);
        Check(await Posts()==4&&await Balance()==0,"NV02 receipt cleared without automatic replacement");
        Check(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM dbo.DepartmentLegacyReceipts").SingleAsync()==15,"KT01 legacy isolated");
        Check(!(await warehouse.GetStringAsync("/DepartmentRequests/Details/7")).Contains("data-issue-lines"),"XK01 no stock no posting form");
        var details=await requester.GetStringAsync("/DepartmentRequests/Details/"+ids[0]);
        Check(!details.Contains("data-bin")&&!details.Contains("batchWarehouse"),"XK08 handoff hides bins");
        await service.TransitionAsync(head,pending,await Version(pending),"revision","Giảm số lượng",ct,null,"quantity",
            [new(){ProductId=5,Suggested=3,Instruction="Chỉ cần ba cuộn"}]);
        var form=(await service.EditableAsync(employee,pending,ct))!;
        Check(form.Review[0].Suggested==3&&WebUtility.HtmlDecode(await requester.GetStringAsync("/DepartmentRequests/Edit/"+pending)).Contains("Chỉ cần ba cuộn"),"TP01 NV01 targeted instructions on editor");
        form.Lines[0].Quantity=9;
        await Expect<DepartmentRequestException>(()=>service.EditAsync(employee,pending,form,true,ct),"TP05 larger quantity must be explained");
        db.ChangeTracker.Clear();
        form=(await service.EditableAsync(employee,pending,ct))!;
        form.Explanation="Hồ sơ phát sinh";form.Lines[0].Quantity=9;
        await service.EditAsync(employee,pending,form,false,ct);
        form=(await service.EditableAsync(employee,pending,ct))!;
        Check(form.Explanation=="Hồ sơ phát sinh","NV03 explanation draft saved");
        await service.EditAsync(employee,pending,form,true,ct);
        Check(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.DepartmentQueueParts WHERE RequestId={pending}").SingleAsync()==2,"XK08 increase has its own priority");
        await service.TransitionAsync(head,pending,await Version(pending),"department",null,ct);
        await service.TransitionAsync(mgr,pending,await Version(pending),"revision","Đổi kho",ct,null,"warehouse");
        form=(await service.EditableAsync(employee,pending,ct))!;form.WarehouseId=2;
        await service.EditAsync(employee,pending,form,true,ct);
        Check(await db.DepartmentRequests.AsNoTracking().AnyAsync(r=>r.RequestId==pending&&r.Status=="SUBMITTED"&&r.DepartmentApprovedByUserId==null),"QL02 TP04 warehouse change requires renewed approvals");
        var solo=(await new AccountAccess(db).PrincipalAsync(await db.Users.SingleAsync(u=>u.UserName=="bao.kythuat"),ct))!;
        var draft=await service.CreateAsync(solo,new(){WarehouseId=1,Purpose="Người duyệt thay",Lines=[new(){ProductId=5,Quantity=1}]},true,ct);
        Check(await db.DepartmentRequests.AsNoTracking().AnyAsync(r=>r.RequestId==draft&&r.Status=="DRAFT"),"TP02 no empty queue");
        var roster=await service.RosterAsync(ct);
        await service.DelegateAsync(principals["admin"],(await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==draft)).DepartmentId,
            roster.Reviewers.Single(h=>h.UserName=="huyen.ketoan").UserId,1,"Trực thay",null,ct);
        await service.TransitionAsync(solo,draft,await Version(draft),"submit",null,ct);
        await Expect<UnauthorizedAccessException>(async()=>await service.TransitionAsync(solo,draft,await Version(draft),"department",null,ct),"QT02 no self approval");
        Check(await (await service.WorkAsync(head,ct)).AnyAsync(r=>r.RequestId==draft),"TP02 deputy sees request");
        await service.TransitionAsync(head,draft,await Version(draft),"department",null,ct);
        Check(await db.DepartmentRequests.AsNoTracking().AnyAsync(r=>r.RequestId==draft&&r.Status=="DEPARTMENT_APPROVED"),"TP02 assigned alternate approval");
        using var sales=await Login("sales");
        var sale=WebUtility.HtmlDecode(await sales.GetStringAsync("/Sales/Details/1"));
        Check(sale.Contains("Chưa có cam kết 20"),"KD01 open promise");
        int postings=await db.StockPostings.CountAsync();
        // Reopen only the isolated seed delivery as a vehicle arriving at the customer.
        await db.Deliveries.Where(d=>d.DeliveryId==1).ExecuteUpdateAsync(s=>s.SetProperty(d=>d.DeliveryStatus,"SHIPPING").SetProperty(d=>d.DeliveryDate,(DateOnly?)null));
        var drop=await warehouse.GetStringAsync("/Exports/Details/1");
        var parts=new Dictionary<string,string>{{"receiver","QA"},{"reason","Chỉ nhận 7"},{"items[0].DetailId","1"},{"items[0].Accepted","20"},{"items[1].DetailId","2"},{"items[1].Accepted","7"}};
        var part=await Post(warehouse,"/Deliveries/AcceptPart/1",parts,drop);
        var remainder=await db.Deliveries.AsNoTracking().Where(d=>d.DeliveryId!=1&&d.ExportId==1).SingleAsync();
        Check(part.StatusCode==HttpStatusCode.Redirect&&remainder.DeliveryStatus=="FAILED"&&
            await db.DeliveryDetails.AsNoTracking().AnyAsync(l=>l.DeliveryId==remainder.DeliveryId&&l.Quantity==3)&&
            await db.DeliveryDetails.AsNoTracking().AnyAsync(l=>l.DeliveryId==1&&l.Quantity==7),"GH01 received seven and pending three");
        Check((await Post(warehouse,"/Deliveries/AcceptPart/1",parts,drop)).StatusCode==HttpStatusCode.Conflict,"GH01 stale receipt blocked");
        foreach(var step in new[]{"SHIPPING","FAILED","SHIPPING","DELIVERED"})
        {
            var result=await Post(warehouse,"/Deliveries/Status/"+remainder.DeliveryId,new(){{"status",step},{"reason",step=="DELIVERED"?"Ký nhận 03":"Khách vắng"}},drop);
            Check(result.StatusCode==HttpStatusCode.Redirect,"GH02 same delivery "+step);
        }
        Check(await db.StockPostings.CountAsync()==postings&&await db.DeliveryDetails.Where(l=>l.ExportDetailId==2).SumAsync(l=>l.Quantity)==10,
            "GH02 no extra stock movements");
        var successor=await db.Users.AsNoTracking().SingleAsync(u=>u.UserName=="mai.ketoan");
        var author=await db.Users.AsNoTracking().SingleAsync(u=>u.UserName=="linh.ketoan");
        var person=await db.Employees.AsNoTracking().SingleAsync(e=>e.EmployeeId==author.EmployeeId);
        var authorRole=await db.UserRoles.Where(l=>l.UserId==author.UserId).Select(l=>l.RoleId).SingleAsync();
        string accountPath="/Administration/Account/"+author.UserId;
        string page=await admin.GetStringAsync(accountPath);
        Check(page.Contains("SuccessorId")&&page.Contains(successor.UserName),"QT01 successor choices");
        Dictionary<string,string> move=new(){{"UserName",author.UserName},{"FullName",person.FullName},{"EmployeeCode",person.EmployeeCode},
            {"DepartmentId","4"},{"RoleIds",authorRole.ToString()},{"IsActive","true"},{"EmployeeIsActive","true"}};
        var deny=await Post(admin,accountPath,move,page);
        Check(deny.StatusCode==HttpStatusCode.OK&&WebUtility.HtmlDecode(await deny.Content.ReadAsStringAsync()).Contains("người cùng phòng"),"QT01 no abandoned work");
        move["SuccessorId"]=successor.UserId.ToString();
        var moved=await Post(admin,accountPath,move,page);
        Check(moved.StatusCode==HttpStatusCode.Redirect,"QT01 move user and reassign");
        db.ChangeTracker.Clear();
        var newOwner=(await new AccountAccess(db).PrincipalAsync(successor,ct))!;
        Check(await service.DetailsAsync(employee,pending,Guid.NewGuid(),ct)==null&&
            (await service.DetailsAsync(newOwner,pending,Guid.NewGuid(),ct))?.Creator=="linh.ketoan","QT01 scope and original identity");
        await service.TransitionAsync(head,pending,await Version(pending),"revision","Bổ sung mục đích",ct);
        Check(await service.EditableAsync(newOwner,pending,ct)!=null,"QT01 successor may edit returned draft");
        await Expect<UnauthorizedAccessException>(()=>service.EditableAsync(employee,pending,ct),"QT01 former owner cannot edit");
        var receipt=await db.ImportDetails.AsNoTracking().SingleAsync(l=>l.ImportId==2&&l.ProductId==6);
        var importPage=await warehouse.GetStringAsync("/Imports/Details/2");
        var splitForm=new Dictionary<string,string>{{"detailId",receipt.ImportDetailId.ToString()},{"quantity","2"},{"expected","30"}};
        var split=await Post(warehouse,"/Imports/Split/2",splitForm,importPage);
        Check(split.StatusCode==HttpStatusCode.Redirect,"NK02 split urgent portion");
        int urgent=int.Parse(split.Headers.Location!.OriginalString.Split('/').Last());
        var item=await db.ImportDetails.AsNoTracking().SingleAsync(l=>l.ImportId==urgent);
        Task<decimal> Ink()=>db.Stock.AsNoTracking().Where(s=>s.WarehouseId==1&&s.ProductId==6).SumAsync(s=>s.Quantity);
        Check(await Ink()==0&&item.Quantity==2&&await db.ImportDetails.AnyAsync(d=>d.ImportDetailId==receipt.ImportDetailId&&d.Quantity==28),"NK02 checking is not available stock");
        Check((await Post(warehouse,"/Imports/Split/2",splitForm,importPage)).StatusCode==HttpStatusCode.Conflict,"NK02 duplicate split");
        var inspection=await Post(warehouse,"/Imports/Inspect/"+urgent,new(){{"Lines[0].ImportDetailId",item.ImportDetailId.ToString()},{"Lines[0].GoodQuantity","2"},{"Lines[0].BadQuantity","0"}},importPage);
        Check(inspection.StatusCode==HttpStatusCode.Redirect&&await Ink()==0&&await db.ImportChecks.AnyAsync(c=>c.ImportId==urgent),"NK02 inspected not posted");
        var imported=await Post(manager,"/Imports/Post/"+urgent,new(){{"requestId",Guid.NewGuid().ToString()}},await manager.GetStringAsync("/Imports/Details/"+urgent));
        Check(imported.StatusCode==HttpStatusCode.Redirect&&await Ink()==2,"NK02 only posted units usable");
        string blind=WebUtility.HtmlDecode(await warehouse.GetStringAsync("/Counts/Create?warehouseId=1&blind=true"));
        Check(blind.Contains("ca này thiếu người"),"KK01 insufficient independent team");
        Check(!blind.Contains("Tồn lúc chụp")&&blind.Contains("Nhập 0"),"KK03 blind entry");
        var readings=new Dictionary<string,string>{{"WarehouseId","1"},{"Snapshot",Field(blind,"Snapshot")},{"Code",""}};
        var stocks=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==1).ToDictionaryAsync(s=>s.StockId);
        foreach(Match match in Regex.Matches(blind,@"name=""(Lines\[\d+\]\.StockId)""[^>]*value=""(\d+)"""))
        {
            var key=match.Groups[1].Value;int stockId=int.Parse(match.Groups[2].Value);
            readings[key]=stockId.ToString();
            readings[key.Replace("StockId","ActualQuantity")]=(stocks[stockId].Quantity-(stockId==7?3:0)).ToString("0");
        }
        var countResult=await Post(warehouse,"/Counts/Create",readings,blind);
        Check(countResult.StatusCode==HttpStatusCode.Redirect,"KK03 submit blind snapshot");
        int countId=int.Parse(countResult.Headers.Location!.OriginalString.Split('/').Last());
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Stock SET Quantity=Quantity-3,UpdatedAt=SYSUTCDATETIME() WHERE StockId=7");
        var changed=WebUtility.HtmlDecode(await manager.GetStringAsync("/Counts/Details/"+countId));
        Check(changed.Contains("Kho đã thay đổi từ lúc chụp"),"KK02 identify movements");
        await Post(manager,"/Counts/Approve/"+countId,new(){{"reason","Đếm lại"}},changed);
        Check(!await db.StockAdjustments.AnyAsync(a=>a.StockCheckId==countId)&&await db.StockChecks.AnyAsync(c=>c.StockCheckId==countId&&c.Status=="COUNTING"),"KK02 stale count refused");
        await db.Database.ExecuteSqlRawAsync("DELETE dbo.WarehouseEmployees WHERE EmployeeId=2 AND WarehouseId=2");
        db.ChangeTracker.Clear();
        var substitute=(await new AccountAccess(db).PrincipalAsync(await db.Users.SingleAsync(u=>u.UserId==2),ct))!;
        var needsShift=await service.CreateAsync(newOwner,new(){WarehouseId=2,Purpose="Ca đêm",Lines=[new(){ProductId=5,Quantity=1}]},true,ct);
        Check(await db.DepartmentRequests.AnyAsync(r=>r.RequestId==needsShift&&r.Status=="DRAFT"),"QL03 unavailable reviewer");
        var shift=await Post(admin,"/Administration/Shift/2",new(){{"warehouseId","2"},{"hours","8"},{"reason","Trực ca đêm"}},page);
        Check(shift.StatusCode==HttpStatusCode.Redirect,"QL03 assign shift");
        await service.TransitionAsync(newOwner,needsShift,await Version(needsShift),"submit",null,ct);
        await service.TransitionAsync(head,needsShift,await Version(needsShift),"department",null,ct);
        await service.TransitionAsync(substitute,needsShift,await Version(needsShift),"warehouse",null,ct);
        Check(!Access.CanAccess(substitute,2)&&await db.DepartmentRequests.AnyAsync(r=>r.RequestId==needsShift&&r.Status=="APPROVED"),"QL03 review only");
        int shiftId=await db.Database.SqlQueryRaw<int>("SELECT MAX(ShiftId) AS Value FROM dbo.WarehouseReviewShifts").SingleAsync();
        await Post(admin,"/Administration/Shift/2",new(){{"revoke",shiftId.ToString()}},page);
        Check(await service.DetailsAsync(substitute,needsShift,Guid.NewGuid(),ct)==null,"QL03 revocation immediate");
        var oldPosts=await db.StockPostings.CountAsync();
        await service.InvestigateAsync(mgr,1,1,0,null,"Biên bản cũ 001","verify",null,ct);
        Check(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM dbo.DepartmentLegacyReceipts WHERE CheckedAt IS NULL").SingleAsync()==14&&
            await db.StockPostings.CountAsync()==oldPosts,"KT01 evidence does not issue or sign again");
        await Expect<DepartmentRequestException>(()=>service.InvestigateAsync(mgr,1,1,0,null,"Trùng","verify",null,ct),"KT01 immutable");
        using var waiting=await Login("tuan.sanxuat");
        var inkPage=await warehouse.GetStringAsync("/DepartmentRequests/Details/7");
        Check(inkPage.Contains("data-issue-lines"),"XK01 action available again after posting");
        var eta=WarehouseTime.Local(DateTime.UtcNow.AddHours(2)).ToString("yyyy-MM-ddTHH:mm");
        var appointment=new Dictionary<string,string>{{"kind","request"},{"id","7"},{"last","0"},{"note","Mã nội bộ VT-000002 còn 2"},{"due",eta}};
        var reply=await Post(warehouse,"/Dispatch/Update",appointment,inkPage);
        string redacted=WebUtility.HtmlDecode(await waiting.GetStringAsync("/DepartmentRequests/Details/7"));
        Check(reply.StatusCode==HttpStatusCode.Redirect&&redacted.Contains("Kho hẹn phản hồi")&&!redacted.Contains("VT-000002"),"QL01 NV04 requester sees time only");
        Check((await Post(warehouse,"/Dispatch/Update",appointment,inkPage)).StatusCode==HttpStatusCode.Conflict,"QL01 conflicting update");
        var ask=await Post(sales,"/Dispatch/Update",new(){{"kind","sale"},{"id","1"},{"ask","true"},{"note","Xin lịch giấy"}},sale);
        var jobs=WebUtility.HtmlDecode(await manager.GetStringAsync("/Dispatch"));
        Check(ask.StatusCode==HttpStatusCode.Redirect&&jobs.Contains("Xin lịch giấy")&&jobs.Contains("VT-000002"),"KD01 ask supply and warehouse queue");
        Check(!WebUtility.HtmlDecode(await sales.GetStringAsync("/Dispatch")).Contains("VT-000002"),"KD01 separate queues");
        Check(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.DispatchNotes WHERE Kind='delivery' AND DocumentId={remainder.DeliveryId} AND Step='FAILED'").SingleAsync()==2&&!jobs.Contains(remainder.DeliveryCode),"GH02 two attempts closed");
        async Task<(int Id,int Line)> Send(int product,int to=2,int amount=100)
        {
            var send=await Post(admin,"/Transfers/Create",new(){{"FromWarehouseId","1"},{"ToWarehouseId",to.ToString()},
              {"Code","CK-QA-"+product},{"Lines[0].StockId",product.ToString()},{"Lines[0].ToLocationId",to==2?"4":"2"},{"Lines[0].Quantity",amount.ToString()}},page);
            Check(send.StatusCode==HttpStatusCode.Redirect,"VC01 transfer created");
            int transfer=int.Parse(send.Headers.Location!.OriginalString.Split('/').Last());
            var moveResult=await Post(admin,"/Transfers/Post/"+transfer,new(){{"requestId",Guid.NewGuid().ToString()}},page);
            Check(moveResult.StatusCode==HttpStatusCode.Redirect,"VC01 dispatch");
            var row=await db.StockTransferDetails.AsNoTracking().SingleAsync(x=>x.TransferId==transfer);
            return (transfer,row.TransferDetailId);
        }
        Task<HttpResponseMessage> Receive((int Id,int Line) dispatch,int quantity,int lost=0)=>Post(admin,"/Transfers/Receive/"+dispatch.Id,
            new(){{"Lines[0].LineId",dispatch.Line.ToString()},{"Lines[0].Quantity",quantity.ToString()},{"Lines[0].LostQuantity",lost.ToString()},
                {"RequestId",Guid.NewGuid().ToString()},{"Note","Biên bản 13"}},page);
        Task<decimal> InBin(int product,int bin)=>db.Stock.AsNoTracking().Where(s=>s.LocationId==bin&&s.ProductId==product).SumAsync(s=>s.Quantity);
        var trip=await Send(8);var before=await InBin(8,4);
        Check((await Receive(trip,92)).StatusCode==HttpStatusCode.Redirect&&await InBin(8,4)==before+92&&await InBin(8,1)==100,
            "VC01 92 arrived 8 pending");
        Check((await Receive(trip,8)).StatusCode==HttpStatusCode.Redirect&&await InBin(8,4)==before+100&&await InBin(8,1)==100,"VC01 no second withdrawal");
        var lostTrip=await Send(9);before=await InBin(9,4);
        await Receive(lostTrip,97);
        var lossNote=await Post(admin,"/Dispatch/Update",new(){{"kind","transfer"},{"id",lostTrip.Id.ToString()},{"note","Chờ đối soát ba kiện với tài xế"},{"due",eta}},page);
        Check(lossNote.StatusCode==HttpStatusCode.Redirect&&await db.StockTransfers.AnyAsync(t=>t.TransferId==lostTrip.Id&&t.Status=="IN_TRANSIT"),"VC02 unresolved loss remains in transit");
        await Receive(lostTrip,0,3);
        Check(await InBin(9,4)==before+97&&await db.StockTransfers.AnyAsync(t=>t.TransferId==lostTrip.Id&&t.Status=="COMPLETED"),"VC02 lost units not received");
        var relocation=await Send(10,1,4);
        Check(await InBin(10,1)==196&&await InBin(10,2)==4&&await db.StockTransfers.AnyAsync(t=>t.TransferId==relocation.Id&&t.Status=="COMPLETED"),"VC03 intra warehouse");
        var modePage=await admin.GetStringAsync("/Operations");
        Check(modePage.Contains("/Sales/Details/1"),"QL04 shortage linked to order");
        async Task Enable()=>await Post(admin,"/Operations/Warehouse",new(){{"warehouseId","1"},{"mode","1"}},modePage);
        Task<int> HeldRows()=>db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM dbo.SalesReservations").SingleAsync();
        await Enable();
        Check(await HeldRows()==0,"QL04 no partial activation on shortage");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Stock SET Quantity=300 WHERE StockId IN(1,2,4);UPDATE dbo.Stock SET Quantity=10 WHERE StockId=11");
        await Enable();
        int heldCount=await HeldRows();
        await Enable();
        Check(heldCount>0&&await HeldRows()==heldCount,"QL04 activation idempotent");
        async Task<int> Sell(string code)
        {
            var offer=new SalesOrder{OrderCode=code,WarehouseId=1,CustomerId=1,OrderDate=DateTime.UtcNow,CreatedByUserId=1};
            db.SalesOrders.Add(offer);await db.SaveChangesAsync();
            db.SalesOrderDetails.Add(new(){SalesOrderId=offer.SalesOrderId,ProductId=11,Quantity=8,UnitPrice=await db.Products.Where(p=>p.ProductId==11).Select(p=>p.ListPrice??0).SingleAsync()});
            await db.SaveChangesAsync();
            return offer.SalesOrderId;
        }
        int a1=await Sell("QA-KD02-A"),a2=await Sell("QA-KD02-B");
        using var otherAdmin=await Login("admin");
        string pageA=await admin.GetStringAsync("/Sales/Details/"+a1),pageB=await otherAdmin.GetStringAsync("/Sales/Details/"+a2);
        await Task.WhenAll(Post(admin,"/Sales/Approve/"+a1,new(){{"version",Field(pageA,"version")}},pageA),
            Post(otherAdmin,"/Sales/Approve/"+a2,new(){{"version",Field(pageB,"version")}},pageB));
        Check(await HeldRows()==heldCount+1&&await db.Database.SqlQueryRaw<decimal>("SELECT Available AS Value FROM dbo.SalesAvailability WHERE WarehouseId=1 AND ProductId=11").SingleAsync()==2,"KD02 one of two concurrent orders");
        var forUrgent=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Gấp",Lines=[new(){ProductId=11,Quantity=7}]},true,ct);
        await service.TransitionAsync(head,forUrgent,await Version(forUrgent),"department",null,ct);
        await service.TransitionAsync(mgr,forUrgent,await Version(forUrgent),"warehouse",null,ct);
        await service.PriorityAsync(mgr,forUrgent,"Bổ sung gấp",false,ct);
        Check((await Preview("urgent")).Plan!.Allocations.Single(x=>x.Line.RequestId==forUrgent).Quantity==2,"DH02 urgent internal respects sale commitment");
        var buy100=new PurchaseOrder{OrderCode="QA-NK01",SupplierId=2,WarehouseId=1,OrderDate=WarehouseTime.Today,Status="APPROVED"};
        db.PurchaseOrders.Add(buy100);await db.SaveChangesAsync();
        var buyLine=new PurchaseOrderDetail{PurchaseOrderId=buy100.PurchaseOrderId,ProductId=12,Quantity=100,UnitPrice=75000};
        db.PurchaseOrderDetails.Add(buyLine);await db.SaveChangesAsync();
        string incomingPath="/Imports/Create?orderId="+buy100.PurchaseOrderId;
        Task<HttpResponseMessage> Truck(int n,string code,string? reason=null)=>Post(warehouse,incomingPath,
            new(){{"Code",code},{"Waybill","NCC-XE-1"},{"SplitReason",reason??""},{"Lines[0].OrderDetailId",buyLine.OrderDetailId.ToString()},
            {"Lines[0].LocationId","1"},{"Lines[0].Quantity",n.ToString()}},importPage);
        Task<HttpResponseMessage> Follow(string step,int q,int? replace=null)=>Post(admin,"/Purchases/Follow/"+buy100.PurchaseOrderId,
            new(){{"line",buyLine.OrderDetailId.ToString()},{"step",step},{"note","Hẹn giao hoặc xử lý theo biên bản 11"},
            {"quantity",q.ToString()},{"due",WarehouseTime.Today.AddDays(2).ToString("yyyy-MM-dd")},{"replace",replace?.ToString()??""}},page);
        Check((await Truck(105,"QA-OVER")).StatusCode==HttpStatusCode.OK&&!await db.ImportReceipts.AnyAsync(i=>i.PurchaseOrderId==buy100.PurchaseOrderId),"NK03 105 on 100 rejected");
        Check((await Follow("EXCESS",5)).StatusCode==HttpStatusCode.Redirect,"NK03 report separate excess");
        var excess=await db.Database.SqlQueryRaw<int>("SELECT MAX(EntryId) AS Value FROM dbo.PurchaseFollowUps WHERE Step='EXCESS'").SingleAsync();
        Check((await Follow("SEND_BACK",5,excess)).StatusCode==HttpStatusCode.Redirect&&(await Follow("EXTRA_PO",5,excess)).StatusCode==HttpStatusCode.Conflict,"NK03 single resolution");
        var truck=await Truck(90,"QA-NK01-90");
        Check(truck.StatusCode==HttpStatusCode.Redirect,"NK01 receive only 90");
        var incoming=await db.ImportDetails.AsNoTracking().SingleAsync(d=>d.OrderDetailId==buyLine.OrderDetailId);
        Check((await Follow("CLOSE",100)).StatusCode==HttpStatusCode.Conflict,"MH05 inspection blocks early closure");
        Task<HttpResponseMessage> InspectTruck(int good,int bad)=>Post(warehouse,"/Imports/Inspect/"+incoming.ImportId,
            new(){{"Lines[0].ImportDetailId",incoming.ImportDetailId.ToString()},{"Lines[0].GoodQuantity",good.ToString()},
            {"Lines[0].BadQuantity",bad.ToString()},{"Lines[0].QuarantineLocationId","3"}},importPage);
        Task<int> CheckId()=>db.ImportChecks.Where(c=>c.ImportId==incoming.ImportId).MaxAsync(c=>c.ImportCheckId);
        Task<HttpResponseMessage> FinishTruck(int reviewed)=>Post(admin,"/Imports/Post/"+incoming.ImportId,
            new(){{"requestId",Guid.NewGuid().ToString()},{"reviewed",reviewed.ToString()}},page);
        await InspectTruck(90,0);int early=await CheckId();
        await InspectTruck(85,5);
        Check((await FinishTruck(early)).StatusCode==HttpStatusCode.Conflict&&await InBin(12,1)==200,"NK04 stale inspection refused");
        async Task<int> ChartImports()
        {
            var dashboard=await admin.GetStringAsync("/?warehouseId=1&days=30");
            var count=Regex.Match(dashboard,"data-move=\"IMPORT\"[^>]*>.*?<strong>([0-9]+)</strong>",RegexOptions.Singleline);
            return count.Success?int.Parse(count.Groups[1].Value):0;
        }
        int importsBeforeTruck=await ChartImports();
        Check((await FinishTruck(await CheckId())).StatusCode==HttpStatusCode.Redirect&&await InBin(12,1)==285&&await InBin(12,3)==5
            &&await ChartImports()==importsBeforeTruck+1,"NK01 85 usable 5 isolated, counted as one import on dashboard");
        var purchaseDetails=WebUtility.HtmlDecode(await admin.GetStringAsync("/Purchases/Details/"+buy100.PurchaseOrderId));
        Check(purchaseDetails.Contains("Chưa giao 10")&&purchaseDetails.Contains("Còn cần đạt 15"),"NK01 distinguish short delivery and short quality");
        Check((await Follow("PROMISE",10)).StatusCode==HttpStatusCode.Redirect&&(await Follow("PROMISE",6)).StatusCode==HttpStatusCode.Conflict&&
            (await Follow("PROMISE",5)).StatusCode==HttpStatusCode.Redirect,"MH03 cap scheduled quantities");
        var duplicate=await Truck(5,"QA-DUP");
        Check(duplicate.StatusCode==HttpStatusCode.OK&&WebUtility.HtmlDecode(await duplicate.Content.ReadAsStringAsync()).Contains("Đối chiếu phiếu nhập trước"),"NK06 same supplier waybill warning");
        Check((await Follow("CLOSE",15)).StatusCode==HttpStatusCode.Redirect&&(await Truck(1,"QA-LATE","Giao bổ sung")).StatusCode==HttpStatusCode.OK&&
            await db.ImportReceipts.CountAsync(i=>i.PurchaseOrderId==buy100.PurchaseOrderId)==1&&await InBin(12,1)==285,"MH05 preserve received after closure");
        var closedPurchase=WebUtility.HtmlDecode(await admin.GetStringAsync("/Purchases/Details/"+buy100.PurchaseOrderId));
        var requested=new DepartmentRequestForm{Purpose="Chuẩn bị hội trường",WarehouseId=1,WholeOnly=true,
            NeededOn=WarehouseTime.Today.AddDays(1),Impact="Phải giao cùng lúc",AllowAlternative=true,Lines=[new(){ProductId=10,Quantity=8},new(){ProductId=11,Quantity=9}]};
        int all=await service.CreateAsync(newOwner,requested,true,ct);
        Check(await service.CreateAsync(newOwner,requested,true,ct)==all,"NV05 repeat same attempt");
        requested.Purpose="Nội dung khác";
        await Expect<DepartmentRequestException>(()=>service.CreateAsync(newOwner,requested,true,ct),"NV05 changed attempt blocked");
        var another=await service.CopyAsync(newOwner,all,ct);
        Check(another!=null&&another.Lines.Count==2&&another.Attempt!=requested.Attempt&&another.NeededOn==null&&another.Version==null,"NV08 clean copy");
        Check(await service.DetailsAsync(solo,all,Guid.NewGuid(),ct)==null,"NV07 unrelated employee direct URL");
        async Task ApproveBoth(int id)
        {
            await service.TransitionAsync(head,id,await Version(id),"department",null,ct);
            await service.TransitionAsync(mgr,id,await Version(id),"warehouse",null,ct);
        }
        await ApproveBoth(all);
        var allPreview=await Preview();
        Check(allPreview.Plan!.Allocations.Where(a=>a.Line.RequestId==all).All(a=>a.Quantity==0)&&
            (await service.DetailsAsync(op,all,Guid.NewGuid(),ct))!.Preferences!.WholeOnly,"NV04 whole request excluded from partial distribution");
        int firstLine=await db.DepartmentRequestLines.Where(l=>l.RequestId==all&&l.ProductId==10).Select(l=>l.LineId).SingleAsync();
        await Expect<DepartmentRequestException>(()=>service.IssueAsync(op,all,Guid.NewGuid(),[new(){LineId=firstLine,Quantity=8,LocationId=1}],ct),"NV04 no partial manual issue");
        var trayId=await service.StartBatchAsync(op,1,"fifo",allPreview.Digest!,ct);
        var quantities=allPreview.Plan.Picks.Select(p=>p.Quantity-1).ToArray();
        await service.HandOverAsync(op,1,trayId,2,0,"Khay K2",quantities,ct);
        var receivedTray=await service.ScreenAsync(mgr,1,"fifo",trayId,ct);
        Check(receivedTray.Batch!.ActorId==2&&receivedTray.Progress!.Tray=="Khay K2"&&receivedTray.Progress.Sender=="operator","QL05 QL06 shift transfer");
        await Expect<UnauthorizedAccessException>(()=>service.FinishBatchAsync(op,1,trayId,false,ct),"QL05 former owner cannot post");
        int protectedRequest=allPreview.Plan.Picks.First().RequestId;
        if(allPreview.Plan.Picks.Any(p=>p.RequestId==forUrgent))protectedRequest=forUrgent;
        if(protectedRequest==forUrgent)await Expect<DepartmentRequestException>(async()=>await service.TransitionAsync(head,forUrgent,await Version(forUrgent),"revision","Thu hồi",ct),"TP06 cannot recall picked goods");
        var heldBeforeExpiry=await db.Database.SqlQuery<decimal>($"SELECT SUM(Quantity) AS Value FROM dbo.DepartmentPickHolds WHERE WarehouseId=1").SingleAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentBatches SET ExpiresAt=DATEADD(minute,-1,SYSUTCDATETIME()) WHERE BatchId={trayId}",ct);
        var expiredTray=await service.ScreenAsync(mgr,1,"fifo",null,ct);
        var heldAfterExpiry=await db.Database.SqlQuery<decimal>($"SELECT SUM(Quantity) AS Value FROM dbo.DepartmentPickHolds WHERE WarehouseId=1").SingleAsync(ct);
        bool rejectedUnconfirmed=false;
        try{await service.FinishBatchAsync(mgr,1,trayId,true,ct);}
        catch(DepartmentRequestException){rejectedUnconfirmed=true;}
        await service.FinishBatchAsync(mgr,1,trayId,true,ct,trayReturned:true);
        Check((await Preview()).Digest==allPreview.Digest,"QL06 cancel returns same allocation");
        await service.TransitionAsync(head,forUrgent,await Version(forUrgent),"revision","Thu hồi sau trả khay",ct);
        Check(await db.DepartmentRequests.AnyAsync(r=>r.RequestId==forUrgent&&r.Status=="DRAFT"),"TP06 recall before issue");
        int multi=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Phân ô",Lines=[new(){ProductId=10,Quantity=8}]},true,ct);
        await ApproveBoth(multi);
        int ml=await db.DepartmentRequestLines.Where(l=>l.RequestId==multi).Select(l=>l.LineId).SingleAsync();
        var keyIssue=Guid.NewGuid();
        DepartmentIssueInput[] pair=[new(){LineId=ml,LocationId=1,Quantity=5},new(){LineId=ml,LocationId=2,Quantity=5}];
        await Expect<SqlException>(()=>service.IssueAsync(op,multi,keyIssue,pair,ct),"XK03 5+5 refused");
        pair[1].Quantity=3;
        await service.IssueAsync(op,multi,keyIssue,pair,ct);
        await service.IssueAsync(op,multi,keyIssue,pair,ct);
        Check(await InBin(10,1)==191&&await InBin(10,2)==1,"XK03 XK05 5+3 and replay no double stock");
        int three=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Mười dòng",
            Lines=Enumerable.Range(1,10).Select(p=>new DepartmentLineInput{ProductId=p,Quantity=3}).ToList()},true,ct);
        var staleVersion=await Version(three);
        await service.TransitionAsync(head,three,staleVersion,"revision","Cần chỉnh ba dòng",ct,null,"quantity",
            new[]{2,5,8}.Select(p=>new ReviewInput{ProductId=p,Selected=true,Suggested=2,Instruction="Hạ xuống hai"}).ToArray());
        await Expect<DepartmentRequestException>(()=>service.TransitionAsync(head,three,staleVersion,"department",null,ct),"TP08 stale approval");
        var adjust=(await service.EditableAsync(newOwner,three,ct))!;
        adjust.Lines.Single(l=>l.ProductId==2).Quantity=2;
        await Expect<DepartmentRequestException>(()=>service.EditAsync(newOwner,three,adjust,true,ct),"TP03 two unaddressed lines blocked");
        db.ChangeTracker.Clear();
        adjust=(await service.EditableAsync(newOwner,three,ct))!;
        foreach(var l in adjust.Lines.Where(l=>l.ProductId is 2 or 5 or 8))l.Quantity=2;
        await service.EditAsync(newOwner,three,adjust,true,ct);
        Check(await db.DepartmentRequestLines.CountAsync(l=>l.RequestId==three&&l.Quantity==2)==3,"TP03 corrected three of ten");
        var returnPath="/InternalExceptions/Index/"+multi;
        using var heir=await Login("mai.ketoan");
        var issuedMulti=(await service.DetailsAsync(newOwner,multi,Guid.NewGuid(),ct))!.Issues.Single();
        await service.AcknowledgeAsync(newOwner,multi,issuedMulti.IssueId,ct);
        var returnPage=WebUtility.HtmlDecode(await heir.GetStringAsync(returnPath));
        Check(returnPage.Contains("Còn có thể hoàn 8")&&!returnPage.Contains("VT-000001"),"XK07 scoped return entry");
        Task<HttpResponseMessage> GiveBack(int n)=>Post(heir,"/InternalExceptions/Return/"+multi,
            new(){{"issue",issuedMulti.IssueId.ToString()},{"line",ml.ToString()},{"quantity",n.ToString()},{"reason","Không dùng, vỡ hai hộp"}},returnPage);
        Check((await GiveBack(2)).StatusCode==HttpStatusCode.Redirect&&(await GiveBack(7)).StatusCode==HttpStatusCode.Conflict,"XK07 cap returns");
        var returnId=await db.Database.SqlQueryRaw<int>("SELECT MAX(ReturnId) AS Value FROM dbo.DepartmentReturns").SingleAsync();
        Task<HttpResponseMessage> ReceiveBack(int bin)=>Post(warehouse,"/InternalExceptions/Inspect/"+multi,new(){{"entry",returnId.ToString()},{"bin",bin.ToString()},{"bad","true"}},importPage);
        Check((await ReceiveBack(1)).StatusCode==HttpStatusCode.BadRequest&&(await ReceiveBack(3)).StatusCode==HttpStatusCode.Redirect,"XK07 damaged quarantine only");
        Task<HttpResponseMessage> PostBack()=>Post(manager,"/InternalExceptions/Post/"+multi,new(){{"entry",returnId.ToString()}},ownerPage);
        Check((await PostBack()).StatusCode==HttpStatusCode.Redirect&&(await PostBack()).StatusCode==HttpStatusCode.Redirect&&await InBin(10,3)==2&&await InBin(10,1)==191,"XK07 single adjustment against posted issue");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Stock SET Quantity=20 WHERE StockId=8");
        int shelf=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Thiếu tại kệ",Lines=[new(){ProductId=8,Quantity=20}]},true,ct);
        await ApproveBoth(shelf);
        var mismatch=await Post(warehouse,"/InternalExceptions/Short/"+shelf,new(){{"bin","1"},{"product","8"},{"quantity","3"},{"reason","Không thấy ba trên kệ"}},importPage);
        Check(mismatch.StatusCode==HttpStatusCode.Redirect&&await InBin(8,1)==20&&
            (await Preview()).Plan!.Allocations.Single(x=>x.Line.RequestId==shelf).Quantity==17,"XK06 protect three without stock write");
        var shelfLine=await db.DepartmentRequestLines.Where(l=>l.RequestId==shelf).Select(l=>l.LineId).SingleAsync();
        await service.IssueAsync(op,shelf,Guid.NewGuid(),[new(){LineId=shelfLine,LocationId=1,Quantity=17}],ct);
        Check(await InBin(8,1)==3&&(await Preview()).Plan!.Allocations.Single(x=>x.Line.RequestId==shelf).Quantity==0,"XK06 partial issue excludes missing units");
        int heldOrder=await db.SalesOrders.Where(o=>(o.SalesOrderId==a1||o.SalesOrderId==a2)&&o.Status=="APPROVED").Select(o=>o.SalesOrderId).SingleAsync();
        int openLine=await db.SalesOrderDetails.Where(d=>d.SalesOrderId==heldOrder).Select(d=>d.SalesOrderDetailId).SingleAsync();
        Task<int> LatestDecision()=>db.Database.SqlQueryRaw<int>("SELECT MAX(DecisionId) AS Value FROM dbo.SalesDecisions").SingleAsync();
        Task<HttpResponseMessage> Decide(int id,int decision)=>Post(admin,"/Sales/Decide/"+id,new(){{"change",decision.ToString()},{"result","accept"}},page);
        var reduce=await Post(sales,"/Sales/RequestChange/"+heldOrder,new(){{"kind","REDUCE"},{"line",openLine.ToString()},{"quantity","3"},{"reason","Khách giảm ba"}},sale);
        Check(reduce.StatusCode==HttpStatusCode.Redirect&&await db.Set<SalesLineProgress>().AnyAsync(l=>l.SalesOrderDetailId==openLine&&l.Held==8),"KD03 proposal keeps commitments");
        int change=await LatestDecision();
        Check((await Decide(heldOrder,change)).StatusCode==HttpStatusCode.Redirect&&await db.Set<SalesLineProgress>().AnyAsync(l=>l.SalesOrderDetailId==openLine&&l.Cancelled==3&&l.Held==5),"KD03 only release three");
        Check((await Decide(heldOrder,change)).StatusCode==HttpStatusCode.Conflict,"KD03 no duplicate release");
        int discounted=await Sell("QA-KD05");
        await db.SalesOrderDetails.Where(l=>l.SalesOrderId==discounted).ExecuteUpdateAsync(s=>s.SetProperty(l=>l.UnitPrice,100m));
        await db.SalesOrders.Where(o=>o.SalesOrderId==discounted).ExecuteUpdateAsync(s=>s.SetProperty(o=>o.CreatedByUserId,int.Parse(principals["sales"].FindFirst(ClaimTypes.NameIdentifier)!.Value)));
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Stock SET Quantity=30 WHERE StockId=11");
        var dealPage=await sales.GetStringAsync("/Sales/Details/"+discounted);
        Check(Field(dealPage,"snapshot").Length==64,"KD05 signature for discount");
        var proposed=await Post(sales,"/Sales/RequestChange/"+discounted,new(){{"kind","PRICE"},{"reason","Chương trình khách quen"},{"snapshot",Field(dealPage,"snapshot")}},dealPage);
        var offered=await admin.GetStringAsync("/Sales/Details/"+discounted);
        Check(proposed.StatusCode==HttpStatusCode.Redirect&&WebUtility.HtmlDecode(offered).Contains("Chương trình khách quen"),"KD05 explanatory evidence");
        await db.SalesOrderDetails.Where(l=>l.SalesOrderId==discounted).ExecuteUpdateAsync(s=>s.SetProperty(l=>l.UnitPrice,99m));
        await Post(admin,"/Sales/Approve/"+discounted,new(){{"version",Field(offered,"version")}},offered);
        Check(await db.SalesOrders.AnyAsync(o=>o.SalesOrderId==discounted&&o.Status=="NEW"),"KD05 stale price refused");
        async Task<HttpResponseMessage> Damage(int tripId,int amount,string code)=>await Post(admin,"/Returns/Create?kind=customer&sourceId=1",new(){
            {"Trip",tripId.ToString()},{"Code",code},{"Reason","Vỡ khi nhận hàng"},{"Lines[0].SourceLineId","2"},{"Lines[0].LocationId","3"},
            {"Lines[0].Condition","DAMAGED"},{"Lines[0].Quantity",amount.ToString()}},page);
        Check((await Damage(1,8,"QA-DAMAGE-8")).StatusCode==HttpStatusCode.OK&&!await db.SalesReturns.AnyAsync(r=>r.Reason=="Vỡ khi nhận hàng"),"GH04 trip signed only seven");
        var damaged=await Damage(1,2,"QA-DAMAGE-2");
        Check(damaged.StatusCode==HttpStatusCode.Redirect,"GH03 trip-specific customer return");
        var credited=await db.SalesReturns.AsNoTracking().SingleAsync(r=>r.Reason=="Vỡ khi nhận hàng");
        var damageLine=await db.ReturnDetails.AsNoTracking().SingleAsync(l=>l.SalesReturnId==credited.SalesReturnId);
        var beforeDamage=await InBin(2,3);
        var postedDamage=await Post(admin,"/Returns/Post/"+credited.SalesReturnId+"?kind=customer",new(){{"requestId",Guid.NewGuid().ToString()}},page);
        Check(postedDamage.StatusCode==HttpStatusCode.Redirect&&await InBin(2,3)==beforeDamage+2,"GH03 broken only in quarantine");
        Task<HttpResponseMessage> Replace()=>Post(admin,"/Returns/Exchange/"+credited.SalesReturnId+"?kind=customer",new(){{"line",damageLine.ReturnDetailId.ToString()},{"quantity","2"},{"reason","Biên bản đổi 2"},{"bin","1"}},page);
        var replacement=await Replace();
        Check(replacement.StatusCode==HttpStatusCode.Redirect&&(await Replace()).StatusCode==HttpStatusCode.Conflict,"GH03 cap replacement");
        int newExport=int.Parse(replacement.Headers.Location!.OriginalString.Split('/').Last());
        var stockBeforeReplacement=await InBin(2,1);
        var readyExport=await admin.GetStringAsync("/Exports/Details/"+newExport);
        await Post(admin,"/Exports/Post/"+newExport,new(){{"requestId",Field(readyExport,"requestId")},{"version",Field(readyExport,"version")}},readyExport);
        Check(await InBin(2,1)==stockBeforeReplacement-2,"GH03 independent posted replacement");
        var tripCode="QA-GH-EXCHANGE";
        var exportLine=await db.ExportDetails.SingleAsync(l=>l.ExportId==newExport);
        var failed=new Delivery{ExportId=newExport,DeliveryStatus="FAILED",DeliveryAddress="A",DeliveryCode=tripCode};
        db.Deliveries.Add(failed);await db.SaveChangesAsync();
        db.DeliveryDetails.Add(new(){DeliveryId=failed.DeliveryId,ExportId=newExport,ExportDetailId=exportLine.ExportDetailId,Quantity=2});await db.SaveChangesAsync();
        var failedPath="/Deliveries/Back/"+failed.DeliveryId;
        var back=await Post(admin,failedPath,new(){{"reason","Xe đưa hàng nguyên kiện về"},{"bin","3"}},page);
        Check(back.StatusCode==HttpStatusCode.Redirect&&await InBin(2,3)==beforeDamage+4,"GH04 failed shipment to inspection");
        await Post(admin,failedPath,new(){{"reason","Nhấp lại"},{"bin","3"}},page);
        Check((await Post(admin,"/Deliveries/Status/"+failed.DeliveryId,new(){{"status","SHIPPING"}},page)).StatusCode==HttpStatusCode.Conflict&&await InBin(2,3)==beforeDamage+4,"GH04 cannot resend returned trip");
        var same=await db.Deliveries.AsNoTracking().SingleAsync(d=>d.DeliveryId==remainder.DeliveryId);
        await db.Deliveries.Where(d=>d.DeliveryId==same.DeliveryId).ExecuteUpdateAsync(s=>s.SetProperty(d=>d.DeliveryStatus,"SHIPPING").SetProperty(d=>d.DeliveryDate,(DateOnly?)null));
        var destination=await Post(sales,"/Sales/RequestChange/1",new(){{"kind","ADDRESS"},{"delivery",same.DeliveryId.ToString()},{"address","Điểm B"},{"reason","Khách xác minh qua điện thoại"}},sale);
        Check(destination.StatusCode==HttpStatusCode.Redirect&&await db.Deliveries.AnyAsync(d=>d.DeliveryId==same.DeliveryId&&d.DeliveryAddress==same.DeliveryAddress),"KD04 address waits verification");
        await Decide(1,await LatestDecision());
        Check(await db.Deliveries.AnyAsync(d=>d.DeliveryId==same.DeliveryId&&d.DeliveryAddress=="Điểm B")&&await db.Deliveries.AnyAsync(d=>d.DeliveryId==1&&d.DeliveryAddress!="Điểm B"),"KD04 single trip update");
        var supplierBalance=await InBin(1,3);
        Task<HttpResponseMessage> Promise()=>Post(admin,"/Returns/Exchange/1?kind=supplier",new(){{"line","1"},{"quantity","2"},{"due",WarehouseTime.Today.AddDays(5).ToString("yyyy-MM-dd")},{"reason","Nhà cung cấp hẹn 2"}},page);
        Check((await Promise()).StatusCode==HttpStatusCode.Redirect&&(await Promise()).StatusCode==HttpStatusCode.Conflict&&await InBin(1,3)==supplierBalance,"GH05 supplier promise capped, no stock");
        var adminPage=WebUtility.HtmlDecode(await admin.GetStringAsync("/Administration/Account/1"));
        Check(adminPage.Contains("quản trị hoạt động cuối cùng"),"QT04 last admin warning");
        Check(await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM dbo.ActivityLogs WHERE ActionName='ACCOUNT_SCOPE' AND Details LIKE '%beforeWarehouses%'").SingleAsync()>0,"QT04 audit old and new boundaries");
        int helper=int.Parse(op.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var nowVn=WarehouseTime.Local(DateTime.UtcNow);
        var assignment=await Post(admin,"/Administration/Assist/"+helper,new(){{"warehouseId","2"},{"reason","Hỗ trợ hai ngày"},
           {"starts",nowVn.AddMinutes(-1).ToString("yyyy-MM-ddTHH:mm")},{"ends",nowVn.AddDays(2).ToString("yyyy-MM-ddTHH:mm")}},page);
        Check(assignment.StatusCode==HttpStatusCode.Redirect&& !Access.CanAccess(op,2)&&
            (await service.ScreenAsync(op,2,"fifo",null,ct)).Warehouses.Length==2,"QT06 scoped assistance");
        var notGeneral=await warehouse.GetAsync("/Inventory?warehouseId=2");
        Check(notGeneral.StatusCode!=HttpStatusCode.OK,"QT06 helper has no inventory grant");
        int secondWarehouse=await service.CreateAsync(newOwner,new(){WarehouseId=2,Purpose="Trực thay",Lines=[new(){ProductId=8,Quantity=1}]},false,ct);
        await Post(admin,"/Administration/Shift/2",new(){{"warehouseId","2"},{"hours","1"},{"reason","Trực duyệt kho 2"}},page);
        await service.TransitionAsync(newOwner,secondWarehouse,await Version(secondWarehouse),"submit",null,ct);
        await service.TransitionAsync(head,secondWarehouse,await Version(secondWarehouse),"department",null,ct);
        Check((await service.ShiftWarningsAsync(substitute,ct)).Length==1,"QL03 shift ending with pending work");
        await service.TransitionAsync(substitute,secondWarehouse,await Version(secondWarehouse),"warehouse",null,ct);
        var atOtherStore=await service.ScreenAsync(op,2,"fifo",null,ct);
        var job=await service.StartBatchAsync(op,2,"fifo",atOtherStore.Digest!,ct);
        await service.FinishBatchAsync(op,2,job,false,ct);
        Check(await db.DepartmentRequests.AnyAsync(r=>r.RequestId==secondWarehouse&&r.Status=="COMPLETED"),"QT06 service and SQL permit only assigned internal issue");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.IssueAssistance SET EndsAt=DATEADD(second,-1,SYSUTCDATETIME())");
        await Expect<UnauthorizedAccessException>(()=>service.ScreenAsync(op,2,"fifo",null,ct),"QT06 access ends without relogin");
        int auditRole=await db.Roles.Where(r=>r.RoleName=="Kế toán đối soát").Select(r=>r.RoleId).SingleAsync();
        db.UserRoles.Add(new(){RoleId=auditRole,UserId=author.UserId});db.WarehouseEmployees.Add(new(){WarehouseId=1,EmployeeId=author.EmployeeId!.Value});
        await db.SaveChangesAsync();
        using var auditor=await Login(author.UserName);
        var book=WebUtility.HtmlDecode(await auditor.GetStringAsync("/Books?warehouseId=1"));
        var multiDesk=await auditor.GetStringAsync("/?warehouseId=1");
        Check(multiDesk.Contains("data-chart=\"book-volume\"")&&multiDesk.Contains("data-chart=\"request-tasks\"")&&!multiDesk.Contains("data-series=")&&
            book.Contains("Sổ đối soát")&&!book.Contains("Khóa kỳ")&&!book.Contains("Đề nghị điều chỉnh")&&
            (await auditor.GetAsync("/Books?warehouseId=2")).StatusCode!=HttpStatusCode.OK,"KT03 scoped read only");
        Check((await Post(auditor,"/Books/Apply/1",new(),book)).Headers.Location?.OriginalString.Contains("Denied")==true,"KT03 cannot post");
        var entryPage=await admin.GetStringAsync("/Books");
        var shiftForm=new Dictionary<string,string>{{"warehouseId","1"},{"code","CA-DEM-1811"},{"starts","2026-11-17T23:00"},{"ends","2026-11-18T07:00"}};
        Check((await Post(admin,"/Books/Shift",shiftForm,entryPage)).StatusCode==HttpStatusCode.Redirect,"KT02 overnight shift");
        int overnight=await db.Database.SqlQueryRaw<int>("SELECT MAX(ShiftId) AS Value FROM dbo.StockShifts").SingleAsync();
        Check((await auditor.GetStringAsync("/Books?warehouseId=1&shift="+overnight)).Contains("#1 ·"),"KT02 filter by interval");
        shiftForm["code"]="CA-TIEP";shiftForm["starts"]="2026-11-18T06:59";shiftForm["ends"]="2026-11-18T11:00";
        Check((await Post(admin,"/Books/Shift",shiftForm,entryPage)).StatusCode==HttpStatusCode.Conflict,"KT02 overlap blocked");
        shiftForm["starts"]="2026-11-18T07:00";
        Check((await Post(admin,"/Books/Shift",shiftForm,entryPage)).StatusCode==HttpStatusCode.Redirect,"KT02 exclusive end allowed");
        var closing=await Post(admin,"/Books/Close",new(){{"warehouseId","1"},{"through","2026-11-30"},{"reason","Đối soát cuối tháng"}},entryPage);
        Check(closing.StatusCode==HttpStatusCode.Redirect,"KT04 period locked");
        var correction=new Dictionary<string,string>{{"warehouseId","1"},{"source","1"},{"product","1"},{"bin","1"},{"reason","Bổ sung theo biên bản tháng trước"},{"delta","1"},{"attempt",Guid.NewGuid().ToString()}};
        Check((await Post(manager,"/Books/Propose",correction,ownerPage)).StatusCode==HttpStatusCode.Redirect&&
            (await Post(manager,"/Books/Propose",correction,ownerPage)).StatusCode==HttpStatusCode.Conflict,"KT04 linked correction idempotency");
        int correctionId=await db.Database.SqlQueryRaw<int>("SELECT MAX(CorrectionId) AS Value FROM dbo.BookCorrections").SingleAsync();
        var amountBefore=await InBin(1,1);
        Check((await Post(manager,"/Books/Apply/"+correctionId,new(),ownerPage)).StatusCode!=HttpStatusCode.OK&&await InBin(1,1)==amountBefore,"KT04 no self approval");
        await Post(admin,"/Books/Apply/"+correctionId,new(),page);
        await Post(admin,"/Books/Apply/"+correctionId,new(),page);
        Check(await InBin(1,1)==amountBefore+1&&await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM dbo.BookCorrections b JOIN dbo.StockPostings p ON p.AdjustmentId=b.DocumentId JOIN dbo.BookClosings c ON c.WarehouseId=b.WarehouseId WHERE p.PostedAt>=c.EndExclusive").SingleAsync()==1,"KT04 current period exactly once");
        var move2=await Send(7,2,10);
        var bottom=await InBin(7,4);
        Check((await Receive(move2,7)).StatusCode==HttpStatusCode.Redirect&&await InBin(7,4)==bottom+7,"VC05 first seven in original bin");
        var longDue=WarehouseTime.Local(DateTime.UtcNow.AddHours(60));
        await Post(admin,"/Dispatch/Update",new(){{"kind","transfer"},{"id",move2.Id.ToString()},{"note","Xe đường dài"},{"due",longDue.ToString("yyyy-MM-ddTHH:mm")}},page);
        Check((await admin.GetStringAsync("/Transfers")).Contains(longDue.ToString("dd/MM/yyyy HH:mm")),"VC04 route specific arrival");
        await db.Database.ExecuteSqlRawAsync("INSERT dbo.WarehouseLocations(ShelfId,WarehouseId,IsQuarantine,LocationCode,IsActive) SELECT ShelfId,WarehouseId,0,'QA-NEW-BIN',1 FROM dbo.WarehouseLocations WHERE LocationId=4");
        int newBin=await db.WarehouseLocations.Where(b=>b.LocationCode=="QA-NEW-BIN").Select(b=>b.LocationId).SingleAsync();
        var route2=await Post(admin,"/Transfers/Reroute/"+move2.Id,new(){{"line",move2.Line.ToString()},{"bin",newBin.ToString()},{"reason","Ô cũ bị hỏng"}},page);
        Check(route2.StatusCode==HttpStatusCode.Redirect,"VC05 propose another active bin");
        int routeId=await db.Database.SqlQueryRaw<int>("SELECT MAX(RouteId) AS Value FROM dbo.TransferRoutes").SingleAsync();
        await Receive(move2,3);
        Check(await InBin(7,4)==bottom+7&&await InBin(7,newBin)==0,"VC05 block receipt pending confirmation");
        await Post(admin,"/Transfers/Reroute/"+move2.Id,new(){{"line",move2.Line.ToString()},{"route",routeId.ToString()},{"decision","yes"}},page);
        await Receive(move2,3);
        Check(await InBin(7,4)==bottom+7&&await InBin(7,newBin)==3&&
            await db.StockTransferDetails.AnyAsync(d=>d.TransferDetailId==move2.Line&&d.ToLocationId==4),"VC05 receive remaining three elsewhere without rewriting source");
        Check(!(await admin.GetStringAsync("/Transfers")).Contains(longDue.ToString("dd/MM/yyyy HH:mm")),"VC04 completed route removed");
        var proposal=await Post(warehouse,"/Supply/Propose",new(){{"warehouseId","1"},{"productId","12"},{"kind","RULE"},{"minimum","300"},{"target","305"},{"safety","12"},{"maximum","400"},{"enabled","true"},{"reason","Thay đổi nhu cầu"}},importPage);
        int actionId=await db.Database.SqlQueryRaw<int>("SELECT MAX(ActionId) AS Value FROM dbo.SourcingActions").SingleAsync();
        Check(proposal.StatusCode==HttpStatusCode.Redirect&&!await db.Database.SqlQueryRaw<int>("SELECT ProductId AS Value FROM dbo.WarehouseSupplyRules WHERE WarehouseId=1 AND ProductId=12 AND Minimum=300").AnyAsync(),"QT05 proposal has no direct effect");
        var publish=await Post(admin,"/Supply/Decide/"+actionId,new(){{"decision","yes"}},page);
        Check(publish.StatusCode==HttpStatusCode.Redirect&&await db.Database.SqlQueryRaw<int>("SELECT ProductId AS Value FROM dbo.WarehouseSupplyRules WHERE WarehouseId=1 AND ProductId=12 AND Minimum=300 AND Safety=12 AND Maximum=400").AnyAsync(),"QT05 independent decision");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.ProductSuppliers SET OrderMultiple=6,MinOrderQuantity=1 WHERE ProductId=12");
        var choice=new QuanLyKho.Controllers.VendorChoice(12,1,"NCC",5000,1,6,1);
        Check(choice.Buy(13)==18&&choice.Buy(13)*choice.PurchasePrice==90000,"MH07 price rounded lot size");
        var panel=WebUtility.HtmlDecode(await manager.GetStringAsync("/Supply?warehouseId=1&search=SP-000012"));
        Check(panel.Contains("So sánh báo giá")&&panel.Contains("Đối chiếu kho khác")==Access.CanAccess(substitute,2),"MH07 prices and warehouse visibility");
        var workSource=await Post(warehouse,"/Supply/Propose",new(){{"kind","SOURCE"},{"warehouseId","1"},{"productId","13"},{"reason","Tìm nguồn thước"}},importPage);
        int sourceAction=await db.Database.SqlQueryRaw<int>("SELECT MAX(ActionId) AS Value FROM dbo.SourcingActions").SingleAsync();
        Check(workSource.StatusCode==HttpStatusCode.Redirect&&(await Post(admin,"/Supply/Decide/"+sourceAction,new(){{"decision","yes"}},page)).StatusCode==HttpStatusCode.Conflict,"MH06 no fictitious quote");
        var shared=WebUtility.HtmlDecode(await admin.GetStringAsync("/Supply?warehouseId=1&search=SP-000001"));
        Check(shared.Contains("Đối chiếu kho khác")&&!shared.Contains("DM-20261118-000001"),"DH03 DH04 separate locations and no completed demand");
        var checkPaper=await db.ImportDetails.AsNoTracking().SingleAsync(l=>l.ImportId==2&&l.ProductId==1);
        var noteForm=new Dictionary<string,string>{{"Lines[0].ImportDetailId",checkPaper.ImportDetailId.ToString()},{"Lines[0].GoodQuantity","78"},{"Lines[0].BadQuantity","2"},
            {"Lines[1].ImportDetailId",receipt.ImportDetailId.ToString()},{"Lines[1].GoodQuantity","28"},{"Lines[1].BadQuantity","0"},{"Note","Đếm chờ cách ly"}};
        await Post(warehouse,"/Imports/Inspect/2",noteForm,importPage);
        var savedDraft=WebUtility.HtmlDecode(await warehouse.GetStringAsync("/Imports/Details/2"));
        Check(savedDraft.Contains("Đã khôi phục số đếm tạm")&&savedDraft.Contains("Đếm chờ cách ly")&&
            WebUtility.HtmlDecode(await manager.GetStringAsync("/Imports")).Contains("Có hàng lỗi chờ ô cách ly"),"NK05 restore counts and notify");
        noteForm["Lines[0].QuarantineLocationId"]="3";
        await Post(warehouse,"/Imports/Inspect/2",noteForm,importPage);
        Check(await db.ImportChecks.AnyAsync(c=>c.ImportId==2)&&!await db.Database.SqlQueryRaw<int>("SELECT ImportId AS Value FROM dbo.InspectionNotes WHERE ImportId=2").AnyAsync(),"NK05 save after assigning bin");
        var draftPurchase=new Dictionary<string,string>{{"Code","QA-81-9"},{"WarehouseId","1"},{"SupplierId","2"},{"Lines[0].ProductId","9"},{"Lines[0].Quantity","10"},{"Lines[0].UnitPrice","15000"}};
        var racePurchases=await Task.WhenAll(Post(admin,"/Purchases/Create",new(draftPurchase),page),Post(manager,"/Purchases/Create",new(draftPurchase),ownerPage));
        Check(racePurchases.Count(x=>x.StatusCode==HttpStatusCode.Redirect)==1&&racePurchases.Count(x=>x.StatusCode==HttpStatusCode.OK)==1&&
            await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS Value FROM dbo.PendingBuyers WHERE ProductId=9 AND OwnerName IN ('manager','admin')").SingleAsync()==1,"MH04 same item draft race");
        draftPurchase["OverlapReason"]="Tách nơi giao";
        Check((await Post(admin,"/Purchases/Create",draftPurchase,page)).StatusCode==HttpStatusCode.Redirect,"MH04 deliberate split");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.Products SET MinStock=90 WHERE ProductId=9");
        var cross=await Post(admin,"/Transfers/Create",new(){{"FromWarehouseId","1"},{"ToWarehouseId","2"},
              {"Code","CK-QA-MIN"},{"Lines[0].StockId","9"},{"Lines[0].ToLocationId","4"},{"Lines[0].Quantity","20"}},page);
        var shortageTrip=int.Parse(cross.Headers.Location!.OriginalString.Split('/').Last());
        Task<HttpResponseMessage> ShipLimit()=>Post(admin,"/Transfers/Post/"+shortageTrip,new(){{"requestId",Guid.NewGuid().ToString()}},page);
        await ShipLimit();
        Check(await InBin(9,1)==100&&WebUtility.HtmlDecode(await admin.GetStringAsync("/Transfers/Details/"+shortageTrip)).Contains("Chấp thuận mức còn"),"DH03 below threshold blocked");
        var agreeLow=new Dictionary<string,string>{{"product","9"},{"after","80"},{"minimum","90"},{"reason","Gấp hơn tại kho 2"}};
        Check((await Post(warehouse,"/Transfers/AcceptLimit/"+shortageTrip,new(agreeLow),importPage)).Headers.Location?.OriginalString.Contains("Denied")==true,"DH03 operator cannot approve exception");
        Check((await Post(admin,"/Transfers/AcceptLimit/"+shortageTrip,agreeLow,page)).StatusCode==HttpStatusCode.Redirect&&
            (await ShipLimit()).StatusCode==HttpStatusCode.Redirect&&await InBin(9,1)==80,"DH03 source explicitly allows remaining 80");
        var mineAt2=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==secondWarehouse);
        var receiptsMine=await warehouse.GetStringAsync("/DepartmentRequests/Receipts?code="+mineAt2.RequestCode);
        Check(receiptsMine.Contains(mineAt2.RequestCode)&&!receiptsMine.Contains(mineAt2.Purpose)&&
            !(await manager.GetStringAsync("/DepartmentRequests/Receipts?code="+mineAt2.RequestCode)).Contains("<td>"+mineAt2.RequestCode+"</td>"),"QT06 scoped history after shift");
        var found=WebUtility.HtmlDecode(await warehouse.GetStringAsync("/DepartmentRequests/Details/"+multi+"?attempt="+keyIssue));
        Check(found.Contains("Đã ghi sổ #"),"XK05 recover by attempt");
        db.ChangeTracker.Clear();
        var awaiting=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Trình phòng",Lines=[new(){ProductId=9,Quantity=2}]},true,ct);
        using var chiefHead=await Login("huyen.ketoan");
        string detailsPath="/DepartmentRequests/Details/"+awaiting;
        var chiefPage=await chiefHead.GetStringAsync(detailsPath);
        var oldVersion=await Version(awaiting);
        Check((await Post(chiefHead,"/DepartmentRequests/ClaimReview/"+awaiting,new(),chiefPage)).StatusCode==HttpStatusCode.Redirect&&
            WebUtility.HtmlDecode(await chiefHead.GetStringAsync(detailsPath)).Contains("huyen.ketoan đang xem xét"),"TP08 review actor");
        await service.TransitionAsync(head,awaiting,oldVersion,"revision","Kiểm tra lại",ct);
        await Post(chiefHead,"/DepartmentRequests/Transition/"+awaiting,new(){{"version",oldVersion},{"step","reject"},{"note","Lời nhắn cần giữ"}},chiefPage);
        Check(WebUtility.HtmlDecode(await chiefHead.GetStringAsync(detailsPath)).Contains("Lời nhắn cần giữ"),"TP08 recover unsent message");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.DepartmentDelegations SET CreatedAt=DATEADD(day,-2,SYSUTCDATETIME()),ExpiresAt=DATEADD(day,-1,SYSUTCDATETIME())");
        int orphan=await service.CreateAsync(solo,new(){WarehouseId=1,Purpose="Người thay hết giờ",Lines=[new(){ProductId=9,Quantity=1}]},true,ct);
        Check(await db.DepartmentRequests.AnyAsync(r=>r.RequestId==orphan&&r.Status=="DRAFT"),"TP02 expired delegation");
        await db.Products.Where(p=>p.ProductId==10).ExecuteUpdateAsync(s=>s.SetProperty(p=>p.IsActive,false));
        var changedSource=await service.CopyAsync(newOwner,all,ct);
        Check(changedSource!.CopyWarnings.Count==1&&changedSource.Lines.All(l=>l.ProductId!=10),"NV08 deactivated product not copied");
        await db.Products.Where(p=>p.ProductId==10).ExecuteUpdateAsync(s=>s.SetProperty(p=>p.IsActive,true));
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.OperationalOptions SET MultiUnitEnabled=1 WHERE Id=1; INSERT dbo.ProductUnitConversions(ProductId,UnitId,Factor,CanPurchase,CanSell,IsActive) VALUES(2,3,20,1,0,1)");
        int box=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Một hộp",Lines=[new(){ProductId=2,Quantity=1}]},false,ct);
        Check((await service.PopulateAsync(new(),ct)).Conversions[2].Contains("20 Hộp")&&await db.DepartmentRequestLines.AnyAsync(l=>l.RequestId==box&&l.Quantity==1),"NV06 no double conversion");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.OperationalOptions SET MultiUnitEnabled=0 WHERE Id=1");
        var staff2=await db.Users.AsNoTracking().SingleAsync(u=>u.UserName=="trang.ketoan");
        var memberRole=await db.UserRoles.Where(u=>u.UserId==staff2.UserId).Select(u=>u.RoleId).SingleAsync();
        await db.UserRoles.Where(u=>u.UserId==staff2.UserId).ExecuteDeleteAsync();
        db.UserRoles.Add(new(){UserId=staff2.UserId,RoleId=authorRole});await db.SaveChangesAsync();
        var peer=(await new AccountAccess(db).PrincipalAsync(staff2,ct))!;
        Check(!await (await service.VisibleAsync(peer,ct)).AnyAsync(r=>r.RequestId==box)&&await service.DetailsAsync(peer,three,Guid.NewGuid(),ct)==null&&
            await service.DetailsAsync(head,three,Guid.NewGuid(),ct)!=null,"NV07 same department direct access");
        async Task<Dictionary<string,string>> Demote(int id,int nextRole,int? dept=null)
        {
            var user=await db.Users.AsNoTracking().SingleAsync(x=>x.UserId==id);
            var staff=await db.Employees.AsNoTracking().SingleAsync(x=>x.EmployeeId==user.EmployeeId);
            return new(){{"UserName",user.UserName},{"FullName",staff.FullName},{"EmployeeCode",staff.EmployeeCode},{"DepartmentId",(dept??staff.DepartmentId).ToString()!},
                {"RoleIds",nextRole.ToString()},{"IsActive","true"},{"EmployeeIsActive","true"}};
        }
        var onlyHead=int.Parse(head.FindFirst(ClaimTypes.NameIdentifier)!.Value);
        var headAccount="/Administration/Account/"+onlyHead;
        var headMove=await Post(admin,headAccount,await Demote(onlyHead,memberRole,4),page);
        Check(headMove.StatusCode==HttpStatusCode.OK&&WebUtility.HtmlDecode(await headMove.Content.ReadAsStringAsync()).Contains("chờ duyệt chưa có người thay"),"QT01 last reviewer cannot abandon submitted requests");
        await db.SalesOrders.Where(o=>o.SalesOrderId==2).ExecuteUpdateAsync(q=>q.SetProperty(o=>o.CreatedByUserId,5));
        var salesHome=WebUtility.HtmlDecode(await sales.GetStringAsync("/"));
        var myCode=await db.SalesOrders.Where(o=>o.SalesOrderId==2).Select(o=>o.OrderCode).SingleAsync();
        Check((await sales.GetAsync("/Exports/Pending")).StatusCode!=HttpStatusCode.OK&&
            (await warehouse.GetAsync("/Exports/Pending?warehouseId=2")).StatusCode!=HttpStatusCode.OK&&
            (await warehouse.GetAsync("/Exports/Pending?warehouseId=1")).StatusCode==HttpStatusCode.OK&&
            salesHome.Contains("data-chart=\"my-orders\"")&&salesHome.Contains("Đơn của tôi đang chờ kho")&&salesHome.Contains(myCode)&&salesHome.Contains("Xin lịch kho")&&!salesHome.Contains("Phiếu xuất chờ chốt"),"KD06 own waiting actions");
        await db.SalesOrders.Where(o=>o.SalesOrderId==1).ExecuteUpdateAsync(q=>q.SetProperty(o=>o.CreatedByUserId,5));
        var driverId=int.Parse(principals["operator-b"].FindFirst(ClaimTypes.NameIdentifier)!.Value);
        int driveRole=await db.Roles.Where(r=>r.RoleName=="Tài xế theo chuyến").Select(r=>r.RoleId).SingleAsync();
        await db.UserRoles.Where(r=>r.UserId==driverId).ExecuteDeleteAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.UserRoles(UserId,RoleId) VALUES({driverId},{driveRole})");
        using var driver=await Login("operator-b");
        Check((await driver.GetAsync("/")).Headers.Location?.OriginalString.Contains("/Drivers")==true&&
            (await driver.GetAsync("/Inventory")).StatusCode!=HttpStatusCode.OK&&
            (await driver.GetAsync("/Exports/Details/1")).StatusCode!=HttpStatusCode.OK,"GH06 driver-only account");
        var sendJob=new Dictionary<string,string>{{"driver",driverId.ToString()},{"parcels","2"},{"hours","8"}};
        string jobPath="/Drivers/Assign/"+remainder.DeliveryId;
        Check((await Post(admin,jobPath,new(sendJob),page)).StatusCode==HttpStatusCode.Redirect&&
            (await Post(admin,jobPath,new(sendJob),page)).StatusCode==HttpStatusCode.Conflict,"GH06 no double dispatch");
        var stop=WebUtility.HtmlDecode(await driver.GetStringAsync("/Drivers"));
        Check(stop.Contains("data-chart=\"driver-trips\"")&&stop.Contains("data-chart=\"driver-parcels\"")&&
            stop.Contains(remainder.DeliveryCode)&&stop.Contains("2 kiện")&&!stop.Contains("Đơn giá")&&!stop.Contains("Tồn kho")&&!stop.Contains("GH-20261118-000001")&&
            WebUtility.HtmlDecode(await admin.GetStringAsync("/Exports/Details/1")).Contains("Thu hồi chuyến"),"GH06 minimal route");
        int jobId=await db.Database.SqlQueryRaw<int>("SELECT MAX(AssignmentId) AS Value FROM dbo.DriverTrips").SingleAsync();
        Task<HttpResponseMessage> ResultFor(int id)=>Post(driver,"/Drivers/Result/"+id,new(){{"status","FAILED"},{"reason","Khách đi vắng"}},stop);
        Check((await ResultFor(jobId+1)).StatusCode==HttpStatusCode.NotFound,"GH06 unknown trip denied");
        Check((await ResultFor(jobId)).StatusCode==HttpStatusCode.Redirect&&(await ResultFor(jobId)).StatusCode==HttpStatusCode.NotFound&&
            !(await driver.GetStringAsync("/Drivers")).Contains(remainder.DeliveryCode),"GH06 close access on attempt");
        Check(WebUtility.HtmlDecode(await sales.GetStringAsync("/")).Contains("Cần liên hệ khách"),"KD06 failed trip contact first");
        db.ChangeTracker.Clear();
        int ratioRequest=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Giao đủ mười",NeededOn=WarehouseTime.Today,
           Lines=[new(){ProductId=9,Quantity=10}]},true,ct);
        await ApproveBoth(ratioRequest);
        var rqRow=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==ratioRequest);
        int ratioLine=await db.DepartmentRequestLines.Where(l=>l.RequestId==ratioRequest).Select(l=>l.LineId).SingleAsync();
        await service.IssueAsync(op,ratioRequest,Guid.NewGuid(),[new(){LineId=ratioLine,LocationId=1,Quantity=7}],ct);
        db.ChangeTracker.Clear();
        await service.TransitionAsync(head,ratioRequest,await Version(ratioRequest),"close","Không cần ba phần còn lại",ct);
        var result70=WebUtility.HtmlDecode(await manager.GetStringAsync("/DepartmentRequests/Performance?warehouseId=1"));
        Check(result70.Contains(rqRow.RequestCode)&&result70.Contains("70%")&&result70.Contains("Đóng thiếu")&&await db.Database.SqlQuery<int>($"""
            SELECT RequestId AS Value FROM dbo.RequestPerformance WHERE RequestId={ratioRequest}
              AND Filled=70 AND Status='CLOSED' AND OpenLines=1 AND PickSeconds IS NOT NULL
            """).AnyAsync(),"DH05 TP07 7 of 10 even after close");
        var markSample=await Post(admin,"/DepartmentRequests/Sample/"+ratioRequest,new(){{"reason","Dữ liệu diễn tập"}},page);
        Check(markSample.StatusCode==HttpStatusCode.Redirect&&!(await manager.GetStringAsync("/DepartmentRequests/Performance?warehouseId=1")).Contains(rqRow.RequestCode)
            &&(await manager.GetAsync("/DepartmentRequests/Performance?warehouseId=2")).StatusCode!=HttpStatusCode.OK,"DH05 exclusion and scope");
        var valuation="/Valuation?warehouseId=1";
        Check((await auditor.GetAsync(valuation)).StatusCode==HttpStatusCode.OK&&
            (await warehouse.GetAsync(valuation)).StatusCode!=HttpStatusCode.OK&&
            !WebUtility.HtmlDecode(await auditor.GetStringAsync(valuation)).Contains("Phần có giá")&&
            !WebUtility.HtmlDecode(await admin.GetStringAsync(valuation)).Contains("Phần có giá"),"KT05 accountant has price access but valuation remains locked until approved");
        Check((await Post(admin,"/Valuation/Propose",new(){{"warehouseId","1"},{"basis","Mẫu kiểm thử hai mức giá"}},page)).StatusCode==HttpStatusCode.Redirect,"KT05 price scope proposal");
        int method=await db.Database.SqlQueryRaw<int>("SELECT MAX(ReviewId) AS Value FROM dbo.CostReviews").SingleAsync();
        Task<HttpResponseMessage> SignCost(HttpClient client,string html,string sample)=>Post(client,"/Valuation/Review/"+method,
          new(){{"warehouseId","1"},{"sample",sample},{"decision","yes"},{"evidence","Mẫu A, B trên bản sao"}},html);
        Check((await SignCost(admin,page,"11500")).Headers.Location?.OriginalString.Contains("Denied")==true&&(await SignCost(auditor,book,"11000")).StatusCode==HttpStatusCode.Conflict,"KT05 reject same actor and wrong sheet");
        Check((await SignCost(auditor,book,"11500")).StatusCode==HttpStatusCode.Redirect&&(await auditor.GetAsync("/Valuation?warehouseId=2")).StatusCode!=HttpStatusCode.OK,"KT05 sign independent warehouse");
        var valPage=WebUtility.HtmlDecode(await auditor.GetStringAsync(valuation));
        var costs=await db.Database.SqlQueryRaw<QuanLyKho.Controllers.ValueItem>("SELECT ProductCode,ProductName,UnitName,Bucket,Quantity,BaseQuantity,Paid FROM dbo.ReferenceValues WHERE ProductId=12 AND WarehouseId=1").ToArrayAsync();
        Check(valPage.Contains("Phần có giá")&&valPage.Contains("Cách ly")&&valPage.Contains("Đang chuyển")&&costs.Length==2&&
            costs.All(x=>x.BaseQuantity==290&&x.Paid==200*18000+90*75000)&&costs.Sum(x=>x.Value)==10350000,"KT05 verified weighted 200 and 90 by unit");
        db.ChangeTracker.Clear();
        var newDeal=await sales.GetStringAsync("/Sales/Details/"+discounted);
        await Post(sales,"/Sales/RequestChange/"+discounted,new(){{"kind","PRICE"},{"reason","Giảm mới đã thống nhất"},{"snapshot",Field(newDeal,"snapshot")}},newDeal);
        var revisedDeal=await admin.GetStringAsync("/Sales/Details/"+discounted);
        await Post(admin,"/Sales/Approve/"+discounted,new(){{"version",Field(revisedDeal,"version")}},revisedDeal);
        Check(await db.SalesOrders.AnyAsync(o=>o.SalesOrderId==discounted&&o.Status=="APPROVED"),"KD05 approve current version with independent reviewer");
        int changeSku=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Mực máy A",Lines=[new(){ProductId=4,Quantity=1}]},true,ct);
        await service.TransitionAsync(head,changeSku,await Version(changeSku),"department",null,ct);
        await service.TransitionAsync(mgr,changeSku,await Version(changeSku),"revision","Dùng mã B",ct,4,"product");
        var correctSku=(await service.EditableAsync(newOwner,changeSku,ct))!;
        correctSku.Lines.Single().ProductId=7;
        await service.EditAsync(newOwner,changeSku,correctSku,true,ct);
        Check(await db.DepartmentRequests.AnyAsync(r=>r.RequestId==changeSku&&r.Status=="SUBMITTED"&&r.DepartmentApprovedByUserId==null)&&
           await db.DepartmentRequestLines.AnyAsync(l=>l.RequestId==changeSku&&l.ProductId==7),"QL02 changed product same ID new approval");
        int needing=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Bổ sung",Lines=[new(){ProductId=12,Quantity=600}]},true,ct);
        await ApproveBoth(needing);
        var scheduled=new PurchaseOrder{OrderCode="QA-HEN",SupplierId=2,WarehouseId=1,OrderDate=WarehouseTime.Today,Status="APPROVED"};
        db.PurchaseOrders.Add(scheduled);await db.SaveChangesAsync();
        var scheduledLine=new PurchaseOrderDetail{PurchaseOrderId=scheduled.PurchaseOrderId,ProductId=12,Quantity=100,UnitPrice=15000};
        db.PurchaseOrderDetails.Add(scheduledLine);await db.SaveChangesAsync();
        Task<HttpResponseMessage> PromiseOn(int amount,int days,int? replace=null)=>Post(admin,"/Purchases/Follow/"+scheduled.PurchaseOrderId,
            new(){{"line",scheduledLine.OrderDetailId.ToString()},{"step","PROMISE"},{"note","Hẹn giao theo đợt"},
            {"quantity",amount.ToString()},{"due",WarehouseTime.Today.AddDays(days).ToString("yyyy-MM-dd")},{"replace",replace?.ToString()??""}},page);
        await PromiseOn(10,1);await PromiseOn(20,12);
        int later=await db.Database.SqlQueryRaw<int>("SELECT MAX(EntryId) AS Value FROM dbo.PurchaseFollowUps").SingleAsync();
        Task<decimal> ScheduledIncoming()=>SupplyPlanning.Query(db,WarehouseTime.Today).Where(r=>r.WarehouseId==1&&r.ProductId==12).Select(r=>r.Incoming).SingleAsync();
        Check(await ScheduledIncoming()==10,"MH03 10 inside window 20 later");
        await PromiseOn(20,2,later);
        Check(await ScheduledIncoming()==30&&WebUtility.HtmlDecode(await manager.GetStringAsync("/Supply?warehouseId=1")).Contains("Đổi lịch giao"),"MH03 changed date affects warehouse and waiting list");
        Task<HttpResponseMessage> SameTruck(string reason="")=>Post(warehouse,"/Imports/Create?orderId="+scheduled.PurchaseOrderId,
             new(){{"Code","QA-GIAO-LAI"},{"Waybill","CT-GIAO-50"},{"SplitReason",reason},{"Lines[0].OrderDetailId",scheduledLine.OrderDetailId.ToString()},
             {"Lines[0].LocationId","1"},{"Lines[0].Quantity","50"}},importPage);
        var truck1=await SameTruck();
        var tripDup=await SameTruck();
        Check(truck1.StatusCode==HttpStatusCode.Redirect&&tripDup.StatusCode==HttpStatusCode.OK&&WebUtility.HtmlDecode(await tripDup.Content.ReadAsStringAsync()).Contains("Trùng mã hàng và số lượng"),"NK06 identical 50 same day");
        Check((await SameTruck("Có chuyến thứ hai đã đối chiếu")).StatusCode==HttpStatusCode.Redirect&&
            await db.ImportReceipts.CountAsync(r=>r.PurchaseOrderId==scheduled.PurchaseOrderId)==2,"NK06 split with proof");
        var firstUnload=int.Parse(truck1.Headers.Location!.OriginalString.Split('/').Last());
        int firstUnloadedLine=(await db.ImportDetails.AsNoTracking().SingleAsync(l=>l.ImportId==firstUnload)).ImportDetailId;
        await Post(warehouse,"/Imports/Inspect/"+firstUnload,
            new(){{"Lines[0].ImportDetailId",firstUnloadedLine.ToString()},{"Lines[0].GoodQuantity","15"},{"Lines[0].BadQuantity","35"},{"Lines[0].QuarantineLocationId","3"}},importPage);
        var revisionCheck=await db.ImportChecks.Where(c=>c.ImportId==firstUnload).MaxAsync(c=>c.ImportCheckId);
        await Post(admin,"/Imports/Post/"+firstUnload,new(){{"requestId",Guid.NewGuid().ToString()},{"reviewed",revisionCheck.ToString()}},page);
        Check(await ScheduledIncoming()==15&&await db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM dbo.PurchaseFollowUps WHERE OrderDetailId={scheduledLine.OrderDetailId} AND Quantity=20 AND SupersededBy IS NULL AND Delivered=5").AnyAsync(),"MH03 allocate received 15 to 10 plus 5");
        var inspectionVersions=WebUtility.HtmlDecode(await manager.GetStringAsync("/Imports/Details/"+incoming.ImportId));
        Check(inspectionVersions.Contains("Đạt 85")&&inspectionVersions.Contains("Đạt 90")&&inspectionVersions.Contains("Lỗi 5"),"NK04 compare earlier and final inspection");
        await db.Database.ExecuteSqlRawAsync("UPDATE dbo.WarehouseOperations SET RecountEnabled=1 WHERE WarehouseId=1");
        var freshBlind=WebUtility.HtmlDecode(await warehouse.GetStringAsync("/Counts/Create?warehouseId=1&blind=true"));
        var sheet=new Dictionary<string,string>{{"WarehouseId","1"},{"Snapshot",Field(freshBlind,"Snapshot")},{"Code",""}};
        var liveBins=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==1).ToDictionaryAsync(s=>s.StockId);
        foreach(Match match in Regex.Matches(freshBlind,@"name=""(Lines\[\d+\]\.StockId)""[^>]*value=""(\d+)"""))
        {
            var key=match.Groups[1].Value;int stockId=int.Parse(match.Groups[2].Value);
            sheet[key]=stockId.ToString();
            sheet[key.Replace("StockId","ActualQuantity")]=(liveBins[stockId].Quantity-(stockId==7?4:0)).ToString("0");
        }
        var missing=new Dictionary<string,string>(sheet);missing["Lines[0].ActualQuantity"]="";
        Check((await Post(warehouse,"/Counts/Create",missing,freshBlind)).StatusCode==HttpStatusCode.OK,"KK03 blank not zero");
        var newCheck=await Post(warehouse,"/Counts/Create",sheet,freshBlind);
        var recountPath=newCheck.Headers.Location!.OriginalString;
        var secondPass=WebUtility.HtmlDecode(await manager.GetStringAsync(recountPath));
        Check(secondPass.Contains("Nộp lần đếm thứ hai")&&!secondPass.Contains("Số đếm lần 1")&&!secondPass.Contains("Tồn lúc chụp"),"KK03 independent second count");
        await Post(manager,recountPath.Replace("/Details/","/Recount/"),new(){{"lineId",Field(secondPass,"lineId")},{"quantity",liveBins[7].Quantity.ToString("0")}},secondPass);
        Check(WebUtility.HtmlDecode(await manager.GetStringAsync(recountPath)).Contains("Số đếm lần 1"),"KK03 disclose after recount");
        int fullRole=await db.Roles.Where(r=>r.RoleName=="Admin").Select(r=>r.RoleId).SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.UserRoles(UserId,RoleId) VALUES({driverId},{fullRole})");
        using var secondChief=await Login("operator-b");
        var secondForm=await secondChief.GetStringAsync("/Administration/Account/"+driverId);
        var dropFirst=await Demote(1,auditRole);var dropSecond=await Demote(driverId,driveRole);
        var demotions=await Task.WhenAll(Post(admin,"/Administration/Account/1",dropFirst,page),
            Post(secondChief,"/Administration/Account/"+driverId,dropSecond,secondForm));
        Check(demotions.Count(r=>r.StatusCode==HttpStatusCode.Redirect)==1&&demotions.Count(r=>r.StatusCode==HttpStatusCode.OK)==1&&
            await db.UserRoles.CountAsync(r=>r.RoleId==fullRole)==1,"QT04 simultaneous last admin protection");
        var removed=demotions[0].StatusCode==HttpStatusCode.Redirect?admin:secondChief;
        var afterDemotion=await removed.GetAsync("/");
        Check(!(await afterDemotion.Content.ReadAsStringAsync()).Contains("data-chart=\"accounts\"")&&
            (await removed.GetAsync("/Administration")).StatusCode!=HttpStatusCode.OK,"QT04 old session loses permission");
        using var coworker=await Login(staff2.UserName);
        string mine="/DepartmentRequests/Details/"+ratioRequest;
        string ownerForm=await heir.GetStringAsync(mine);
        Task<HttpResponseMessage> Share(bool revoke)=>Post(heir,"/DepartmentRequests/Share/"+ratioRequest,
            new(){{"reader",staff2.UserId.ToString()},{"revoke",revoke.ToString()}},ownerForm);
        Check((await Share(false)).StatusCode==HttpStatusCode.Redirect,"NV07 share with a named colleague");
        string coPage=WebUtility.HtmlDecode(await coworker.GetStringAsync("/DepartmentRequests"));
        Check(coPage.Contains(rqRow.RequestCode)&&!coPage.Contains(rqRow.Purpose)&&(await coworker.GetAsync(mine)).StatusCode==HttpStatusCode.NotFound,
           "NV07 only shared quantities, no purpose or full access");
        Check((await Share(true)).StatusCode==HttpStatusCode.Redirect&&!(await coworker.GetStringAsync("/DepartmentRequests")).Contains(rqRow.RequestCode),"NV07 instant revocation");
        var dispatchClosed=(await service.DetailsAsync(newOwner,ratioRequest,Guid.NewGuid(),ct))!.Issues.Single();
        string reportPath="/DepartmentRequests/Investigate/"+ratioRequest;
        var proof=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+/aO8AAAAASUVORK5CYII=");
        async Task<HttpResponseMessage> Attach(byte[] image)
        {
            using var part=new MultipartFormDataContent();
            part.Add(new StringContent(Field(ownerForm,"__RequestVerificationToken")),"__RequestVerificationToken");
            part.Add(new StringContent(dispatchClosed.IssueId.ToString()),"issue");
            part.Add(new StringContent(ratioLine.ToString()),"line");
            part.Add(new StringContent("report"),"intent");part.Add(new StringContent("6"),"actual");
            part.Add(new StringContent("Thiếu một"),"reason");part.Add(new ByteArrayContent(image),"photo","qa.png");
            return await heir.PostAsync(reportPath,part);
        }
        Check((await Attach(new byte[50])).StatusCode==HttpStatusCode.BadRequest&&(await Attach(proof)).StatusCode==HttpStatusCode.Redirect,
            "NV02 attachment rejects wrong file and accepts PNG");
        int recCase=(await service.DetailsAsync(newOwner,ratioRequest,Guid.NewGuid(),ct))!.Cases.Single().CaseId;
        string imageLink="/DepartmentRequests/Photo/"+ratioRequest+"?caseId="+recCase;
        Check((await heir.GetByteArrayAsync(imageLink)).SequenceEqual(proof)&&(await coworker.GetAsync(imageLink)).StatusCode==HttpStatusCode.NotFound,
            "NV02 private evidence");
        var beforeRecovery=await InBin(9,1);
        var outcome=await Post(manager,reportPath,new(){{"issue",dispatchClosed.IssueId.ToString()},{"caseId",recCase.ToString()},
            {"reason","Đã xác minh thiếu một"},{"decision","REPLACE"},{"intent","resolve"}},ownerPage);
        Check(outcome.StatusCode==HttpStatusCode.Redirect&&WebUtility.HtmlDecode(await heir.GetStringAsync(mine)).Contains("Gửi yêu cầu cấp bù"),
            "NV02 authorized replacement only");
        Task<HttpResponseMessage> ReplaceInternal()=>Post(heir,"/DepartmentRequests/Replacement",new(){{"caseId",recCase.ToString()}},ownerForm);
        var firstClaim=await ReplaceInternal();var repeatClaim=await ReplaceInternal();
        int newRequest=int.Parse(firstClaim.Headers.Location!.OriginalString.Split('/').Last());
        Check(repeatClaim.Headers.Location==firstClaim.Headers.Location&&await db.DepartmentRequestLines.AnyAsync(l=>l.RequestId==newRequest&&l.Quantity==1)
            &&await db.DepartmentRequests.AnyAsync(r=>r.RequestId==newRequest&&r.Status=="SUBMITTED")&&await InBin(9,1)==beforeRecovery,
            "NV02 same replacement once and no automatic deduction");
        await service.TransitionAsync(head,newRequest,await Version(newRequest),"revision","Vui lòng xác minh",ct);
        var restricted=(await service.EditableAsync(newOwner,newRequest,ct))!;restricted.Lines.Single().Quantity=2;
        await Expect<DepartmentRequestException>(()=>service.EditAsync(newOwner,newRequest,restricted,true,ct),"NV02 cannot inflate a replacement");
        db.ChangeTracker.Clear();
        var catalogItem=await db.Products.AsNoTracking().SingleAsync(p=>p.ProductId==9);
        var productInput=new Dictionary<string,string>{{"Code",catalogItem.ProductCode},{"Name",catalogItem.ProductName},{"CategoryId",catalogItem.CategoryId.ToString()},
            {"UnitId",catalogItem.UnitId.ToString()},{"Description","Sửa thông tin mặt hàng"},{"MinStock","0"},{"IsActive","true"},
            {"OriginType","DOMESTIC"},{"CountryOfOrigin","Việt Nam"}};
        int storeRole=await db.UserRoles.Where(l=>l.UserId==helper).Select(l=>l.RoleId).FirstAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.RolePermissions(RoleId,PermissionId) SELECT {storeRole},p.PermissionId FROM dbo.Permissions p
            WHERE p.PermissionCode IN('CATALOG_READ','CATALOG_MANAGE')
            AND NOT EXISTS(SELECT 1 FROM dbo.RolePermissions rp WHERE rp.RoleId={storeRole} AND rp.PermissionId=p.PermissionId)
            """);
        var editorPage=await warehouse.GetStringAsync("/Products/Edit/9");
        Check((await Post(warehouse,"/Products/Edit/9",new(productInput),editorPage)).Headers.Location?.OriginalString.Contains("Denied")==true&&
            await db.Products.AnyAsync(p=>p.ProductId==9&&p.MinStock==90),"QT05 cannot bypass rules in catalog editor");
        productInput["MinStock"]="90";
        var saveDescription=await Post(warehouse,"/Products/Edit/9",productInput,editorPage);
        Check(saveDescription.StatusCode==HttpStatusCode.Redirect&&await db.Products.AnyAsync(p=>p.ProductId==9&&p.Description=="Sửa thông tin mặt hàng"&&p.MinStock==90),"QT05 independent edit of description");
        var beforeRace=await InBin(7,1);
        int clash=await service.CreateAsync(newOwner,new(){WarehouseId=1,Purpose="Đối chiếu khi thu hồi",Lines=[new(){ProductId=7,Quantity=2}]},true,ct);
        await ApproveBoth(clash);
        int clashLine=await db.DepartmentRequestLines.Where(l=>l.RequestId==clash).Select(l=>l.LineId).SingleAsync();
        var raceIssue=new Dictionary<string,string>{{"requestId",Guid.NewGuid().ToString()},{"lines[0].LineId",clashLine.ToString()},{"lines[0].LocationId","1"},{"lines[0].Quantity","2"},{"scanMode","scan"}};
        var invalidMode=await Post(warehouse,"/DepartmentRequests/Issue/"+clash,new(raceIssue),importPage);
        Check(invalidMode.StatusCode==HttpStatusCode.OK&&await InBin(7,1)==beforeRace,"XK02 explicit scanner mode needs both codes");
        raceIssue["scanMode"]="manual";
        var simultaneous=await Task.WhenAll(
            Post(chiefHead,"/DepartmentRequests/Transition/"+clash,new(){{"version",await Version(clash)},{"step","revision"},{"note","Thu hồi trước khi giao"}},chiefPage),
            Post(warehouse,"/DepartmentRequests/Issue/"+clash,raceIssue,importPage));
        var winner=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==clash);
        Check(simultaneous.All(x=>(int)x.StatusCode<500)&&
            (winner.Status=="DRAFT"&&await InBin(7,1)==beforeRace||winner.Status=="COMPLETED"&&await InBin(7,1)==beforeRace-2),
            "TP06 simultaneous recall or posting never both");
        await db.Database.ExecuteSqlRawAsync("INSERT dbo.ProductSuppliers(ProductId,SupplierId,PurchasePrice,MinOrderQuantity,OrderMultiple,LeadTimeDays,IsActive) VALUES(12,1,20000,6,6,2,1)");
        var quotesPage=WebUtility.HtmlDecode(await manager.GetStringAsync("/Supply?warehouseId=1&search=SP-000012"));
        Check(Regex.Matches(quotesPage,"Chọn nguồn").Count>=2,"MH07 compare two active suppliers");
        var chosenSource=await manager.GetStringAsync("/Purchases/Create?planWarehouse=1&planProduct=12&supplierId=1");
        Check(Field(chosenSource,"Lines[0].UnitPrice").StartsWith("20000")&&decimal.Parse(Field(chosenSource,"Lines[0].Quantity"),System.Globalization.CultureInfo.InvariantCulture)%6==0,
            "MH07 selected quote amount and lot multiple carried into draft");
        await service.AcknowledgeAsync(newOwner,ratioRequest,dispatchClosed.IssueId,ct);
        Task<HttpResponseMessage> ReturnShort(int amount)=>Post(heir,"/InternalExceptions/Return/"+ratioRequest,
            new(){{"issue",dispatchClosed.IssueId.ToString()},{"line",ratioLine.ToString()},{"quantity",amount.ToString()},{"reason","Hoàn vật tư đã nhận"}},ownerForm);
        Check(WebUtility.HtmlDecode(await heir.GetStringAsync("/InternalExceptions/Index/"+ratioRequest)).Contains("Còn có thể hoàn 6 ")
            &&(await ReturnShort(7)).StatusCode==HttpStatusCode.Conflict,"XK07 cannot return missing item after replacement");
        Check((await ReturnShort(6)).StatusCode==HttpStatusCode.Redirect&&(await ReturnShort(1)).StatusCode==HttpStatusCode.Conflict,
            "XK07 return limited to six received out of seven issued");
        Check(closedPurchase.Contains("Chưa giao 10") && closedPurchase.Contains("Còn cần đạt 0") && closedPurchase.Contains("Đã đóng 15"),
            "MH05 closed quantity appears separately from physical shortages and remaining demand");
        var older=new BatchLine(1,"YC-1","A","A","v",1,5,"Băng keo","Cuộn",6,0,1,DateTime.UnixEpoch,null,false);
        var newer=older with { RequestId=2,LineId=2,Code="YC-2",Requested=4,SentEvent=2 };
        var indivisible=DepartmentAllocator.Build(1,"ratio",[older,newer],[new(5,1,"A1",4,4)],[],[],[1,2]);
        Check(indivisible.Allocations.Single(a=>a.Line.LineId==1).Quantity==0 &&
              indivisible.Allocations.Single(a=>a.Line.LineId==2).Quantity==4,
            "XK08 ratio preserves a feasible newer whole-only request");
        Check(expiredTray.Batch?.State=="RECONCILE" && expiredTray.Progress?.Tray=="Khay K2" &&
              heldBeforeExpiry==heldAfterExpiry && rejectedUnconfirmed,
            "QL06 expired staged tray keeps the hold until confirmed physical return");
        var fullCount=new StockCheck
        {
            CheckCode=await new CodeGenerator(db).NextAsync("COUNT",ct),
            WarehouseId=1,CheckDate=WarehouseTime.Today,CreatedBy=3
        };
        db.StockChecks.Add(fullCount);
        await db.SaveChangesAsync(ct);
        var captured=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==1).ToArrayAsync(ct);
        db.StockCheckDetails.AddRange(captured.Select(s=>new StockCheckDetail
        {
            StockCheckId=fullCount.StockCheckId,ProductId=s.ProductId,LocationId=s.LocationId,WarehouseId=1,
            SystemQuantity=s.Quantity,ActualQuantity=s.Quantity,SnapshotStockVersion=s.UpdatedAt
        }));
        await db.SaveChangesAsync(ct);
        var newCell=await (from location in db.WarehouseLocations
                           from product in db.Products
                           where location.WarehouseId==1 && location.IsActive && product.IsActive
                               && !db.Stock.Any(s=>s.LocationId==location.LocationId && s.ProductId==product.ProductId)
                           orderby location.LocationId,product.ProductId
                           select new {location.LocationId,product.ProductId})
                          .FirstAsync(ct);
        // Use SQL for the fixture because Stock has triggers and EF delete uses OUTPUT.
        Task<int> AddStockCell()=>db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.Stock(WarehouseId,LocationId,ProductId,Quantity,UpdatedAt)
            VALUES(1,{newCell.LocationId},{newCell.ProductId},1,SYSUTCDATETIME())
            """,ct);
        await AddStockCell();
        var fullCountUrl="/Counts/Details/"+fullCount.StockCheckId;
        var fullCountPage=await manager.GetStringAsync(fullCountUrl);
        Check(WebUtility.HtmlDecode(fullCountPage).Contains("Kho đã thay đổi từ lúc chụp"),
            "KK02 new stock cell appears as a movement during a full count");
        var fullCountApproval=await Post(manager,"/Counts/Approve/"+fullCount.StockCheckId,new(){{"reason","Kiểm kê toàn kho"}},fullCountPage);
        Check(fullCountApproval.Headers.Location?.OriginalString==fullCountUrl,"KK02 full count returns to the review page");
        Check(await db.StockChecks.AsNoTracking().AnyAsync(c=>c.StockCheckId==fullCount.StockCheckId&&c.Status=="COUNTING"),
            "KK02 refuse approval against incomplete snapshot coverage");
        await db.Stock.Where(s=>s.WarehouseId==1&&s.LocationId==newCell.LocationId&&s.ProductId==newCell.ProductId)
            .ExecuteDeleteAsync(ct);
        var measured=await db.StockCheckDetails.OrderBy(d=>d.StockCheckDetailId).FirstAsync(d=>d.StockCheckId==fullCount.StockCheckId,ct);
        measured.ActualQuantity=measured.SystemQuantity+1;
        await db.SaveChangesAsync(ct);
        var reviewedCountPage=await manager.GetStringAsync(fullCountUrl);
        await Post(manager,"/Counts/Approve/"+fullCount.StockCheckId,
            new(){{"reason","Đã đối chiếu toàn kho"},{"approvalVersion",Field(reviewedCountPage,"approvalVersion")}},reviewedCountPage);
        int adjustmentToPost=await db.StockAdjustments.Where(a=>a.StockCheckId==fullCount.StockCheckId).Select(a=>a.AdjustmentId).SingleAsync(ct);
        await AddStockCell();
        bool postingRejected=false;
        try{await new StockPostingService(db).PostAsync("ADJUST",adjustmentToPost,2,Guid.NewGuid(),ct);}
        catch(SqlException error) when(error.Number==51117){postingRejected=true;}
        Check(postingRejected && !await db.StockPostings.AnyAsync(p=>p.AdjustmentId==adjustmentToPost),
            "KK02 SQL blocks posting when a new cell gains stock after approval");
        Console.WriteLine($"PASS roles {passed} checks");
        return 0;
    }
    static string Field(string html,string name)=>WebUtility.HtmlDecode(Regex.Match(html,"name=\""+Regex.Escape(name)+"\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
}
