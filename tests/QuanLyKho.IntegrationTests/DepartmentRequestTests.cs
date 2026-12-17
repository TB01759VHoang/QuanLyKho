using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class DepartmentRequestTests
{
 public static async Task<int> RunAsync()
 {
  string connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection")??"";
  await IsolatedCopy.RequireAsync(connection);
  string originalPassword=Environment.GetEnvironmentVariable("QLK_TEST_PASSWORD")??throw new Exception("Provide copied QA password.");
  string password="DeptQA-"+Guid.NewGuid().ToString("N");string tag=DateTime.UtcNow.ToString("HHmmssfff");
  await using var db=new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options);
  var department=new Department{DepartmentName="QA bộ phận "+tag};var otherDepartment=new Department{DepartmentName="QA bộ phận khác "+tag};
  db.Departments.AddRange(department,otherDepartment);await db.SaveChangesAsync();
  async Task<WarehouseUser> User(string prefix,int dept,string role)
  {
   var employee=new Employee{EmployeeCode=prefix+tag,FullName=prefix+" kiểm thử",DepartmentId=dept,IsActive=true};db.Employees.Add(employee);await db.SaveChangesAsync();
   var user=new WarehouseUser{UserName=prefix+tag,EmployeeId=employee.EmployeeId,IsActive=true};user.PasswordHash=new PasswordHasher<WarehouseUser>().HashPassword(user,password);
   db.Users.Add(user);await db.SaveChangesAsync();db.UserRoles.Add(new(){UserId=user.UserId,RoleId=await db.Roles.Where(r=>r.RoleName==role).Select(r=>r.RoleId).SingleAsync()});await db.SaveChangesAsync();return user;
  }
  var requester=await User("req",department.DepartmentId,"Nhân viên phòng ban");var head=await User("head",department.DepartmentId,"Trưởng phòng");
  var foreign=await User("other",otherDepartment.DepartmentId,"Trưởng phòng");
  // A user with both create and approval rights still cannot approve their own request.
  db.UserRoles.Add(new(){UserId=requester.UserId,RoleId=await db.Roles.Where(r=>r.RoleName=="Trưởng phòng").Select(r=>r.RoleId).SingleAsync()});await db.SaveChangesAsync();
  using var factory=new WebApplicationFactory<Program>().WithWebHostBuilder(host=>
  {
   string root=Directory.GetCurrentDirectory();
   if(!File.Exists(Path.Combine(root,"QuanLyKho.csproj")))root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../.."));
   host.UseEnvironment("Development").UseContentRoot(root)
    .UseSetting("ConnectionStrings:DefaultConnection",connection).UseSetting("DepartmentRequests:Enabled","true");
   host.ConfigureTestServices(s=>{s.AddDataProtection().UseEphemeralDataProtectionProvider();s.AddLogging(l=>l.ClearProviders());});
  });
  int checks=0;void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine($"PASS DEPT-{++checks:D2} {name}");}
  HttpClient Client()=>factory.CreateClient(new(){AllowAutoRedirect=false});
  async Task Login(HttpClient client,string user,string pass)
  {
   string html=await client.GetStringAsync("/Account/Login");
   using var response=await client.PostAsync("/Account/Login",new FormUrlEncodedContent(new Dictionary<string,string>{{"UserName",user},{"Password",pass},{"__RequestVerificationToken",Token(html)}}));
   Check(response.StatusCode==HttpStatusCode.Redirect,"real-login");
  }
  using var employeeClient=Client();using var headClient=Client();using var managerClient=Client();using var storeClient=Client();using var wrongClient=Client();using var foreignClient=Client();
  await Login(employeeClient,requester.UserName,password);await Login(headClient,head.UserName,password);await Login(foreignClient,foreign.UserName,password);
  await Login(managerClient,"manager",originalPassword);await Login(storeClient,"operator",originalPassword);await Login(wrongClient,"operator-b",originalPassword);
  var stock=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==1&&s.Quantity>4).OrderBy(s=>s.Quantity).FirstAsync();
  decimal original=stock.Quantity,requested=original+5;
  string create=await employeeClient.GetStringAsync("/DepartmentRequests/Create");
  Check(WebUtility.HtmlDecode(create).Contains("Đơn vị tính")&&create.Contains("data-unit="),"create-has-product-unit-column");
  using(var denied=await employeeClient.GetAsync("/Inventory"))Check(denied.Headers.Location?.OriginalString.Contains("Denied")==true,"requester-cannot-read-stock-quantities");
  var shortageData=new Dictionary<string,string>{{"__RequestVerificationToken",Token(create)},{"warehouseId","1"},{"lines[0].ProductId",stock.ProductId.ToString()},{"lines[0].Quantity",InputNumbers.Maximum.ToString()}};
  using(var warning=await employeeClient.PostAsync("/DepartmentRequests/CheckShortages",new FormUrlEncodedContent(shortageData)))
  {
   using var json=JsonDocument.Parse(await warning.Content.ReadAsStringAsync());
   Check(warning.StatusCode==HttpStatusCode.OK&&json.RootElement.EnumerateObject().Select(p=>p.Name).SequenceEqual(new[]{"shortageProductIds"})
    &&json.RootElement.GetProperty("shortageProductIds").EnumerateArray().Any(p=>p.GetInt32()==stock.ProductId),"shortage-api-warns-without-disclosing-any-balance");
  }
  shortageData["__RequestVerificationToken"]="invalid";
  using(var bad=await employeeClient.PostAsync("/DepartmentRequests/CheckShortages",new FormUrlEncodedContent(shortageData)))Check(bad.StatusCode==HttpStatusCode.BadRequest,"csrf-required-for-availability-check");
  shortageData["__RequestVerificationToken"]=Token(await storeClient.GetStringAsync("/"));
  using(var denied=await storeClient.PostAsync("/DepartmentRequests/CheckShortages",new FormUrlEncodedContent(shortageData)))Check(denied.Headers.Location?.OriginalString.Contains("Denied")==true,"availability-check-requires-request-create-permission");
  var createData=new Dictionary<string,string>{{"__RequestVerificationToken",Token(create)},{"WarehouseId","1"},{"Purpose","Cấp vật tư QA "+tag},{"intent","submit"},
   {"Lines[0].ProductId",stock.ProductId.ToString()},{"Lines[0].Quantity",(requested+1).ToString(System.Globalization.CultureInfo.InvariantCulture)}};
  using var created=await employeeClient.PostAsync("/DepartmentRequests/Create",new FormUrlEncodedContent(createData));
  Check(created.StatusCode==HttpStatusCode.Redirect,"submit-department-request");string path=created.Headers.Location!.OriginalString;
  int id=int.Parse(path.Split('/').Last());
  async Task<DepartmentRequest> Reload()=>await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==id);
  async Task<HttpResponseMessage> Step(HttpClient client,string step,string? forcedVersion=null,string? note=null)
  {
   string html=await client.GetStringAsync(path);var r=await Reload();
   return await client.PostAsync("/DepartmentRequests/Transition/"+id,new FormUrlEncodedContent(new Dictionary<string,string>
   {{"__RequestVerificationToken",Token(html)},{"version",forcedVersion??Convert.ToBase64String(r.Version)},{"step",step},{"note",note??""}}));
  }
  Check((await Reload()).Status=="SUBMITTED","request-waits-for-department-head");
  using(var bad=await Step(employeeClient,"department"))Check(bad.StatusCode==HttpStatusCode.Redirect&&bad.Headers.Location!.OriginalString.Contains("Denied"),"self-approval-blocked");
  using(var bad=await Step(managerClient,"warehouse"))Check(bad.Headers.Location?.OriginalString.Contains("Denied")==true,"warehouse-cannot-skip-first-approval");
  using(var unseen=await foreignClient.GetAsync(path))Check(unseen.StatusCode==HttpStatusCode.NotFound,"foreign-department-cannot-read-request");
  string reviewVersion=Convert.ToBase64String((await Reload()).Version);
  using(var bad=await Step(employeeClient,"revision",note:"Tự trả về"))Check(bad.Headers.Location?.OriginalString.Contains("Denied")==true,"requester-cannot-return-own-submission-for-review");
  using(var empty=await Step(headClient,"revision"))Check((await Reload()).Status=="SUBMITTED","revision-requires-a-reason");
  using(var revision=await Step(headClient,"revision",note:"Giảm số lượng về nhu cầu thực tế"))Check(revision.StatusCode==HttpStatusCode.Redirect&&(await Reload()).Status=="DRAFT","head-returns-request-to-draft-with-reason");
  Check(WebUtility.HtmlDecode(await employeeClient.GetStringAsync(path)).Contains("Giảm số lượng về nhu cầu thực tế"),"requester-sees-revision-instructions");
  using(var denied=await headClient.GetAsync("/DepartmentRequests/Edit/"+id))Check(denied.Headers.Location?.OriginalString.Contains("Denied")==true,"head-cannot-edit-another-employees-lines");
  using(var unchanged=await Step(employeeClient,"submit"))Check((await Reload()).Status=="DRAFT","unchanged-revision-needs-explanation");
  Check((await employeeClient.GetStringAsync("/")).Contains((await Reload()).RequestCode),"dashboard-shows-revision-for-author");
  Check((await employeeClient.GetStringAsync("/DepartmentRequests?work=true")).Contains((await Reload()).RequestCode),"work-filter-includes-revision");
  string edit=await employeeClient.GetStringAsync("/DepartmentRequests/Edit/"+id);
  var editData=new Dictionary<string,string>(createData){{"Version",reviewVersion}};
  editData["__RequestVerificationToken"]=Token(edit);editData["Lines[0].Quantity"]=requested.ToString(System.Globalization.CultureInfo.InvariantCulture);
  using(var stale=await employeeClient.PostAsync("/DepartmentRequests/Edit/"+id,new FormUrlEncodedContent(editData)))
   Check(stale.StatusCode==HttpStatusCode.OK&&(await Reload()).Status=="DRAFT"&&await db.DepartmentRequestLines.Where(l=>l.RequestId==id).Select(l=>l.Quantity).SingleAsync()==requested+1,"stale-edit-cannot-overwrite-returned-request");
  editData["Version"]=Convert.ToBase64String((await Reload()).Version);editData["Lines[0].Quantity"]="1.5";
  using(var invalid=await employeeClient.PostAsync("/DepartmentRequests/Edit/"+id,new FormUrlEncodedContent(editData)))Check(invalid.StatusCode==HttpStatusCode.OK&&(await Reload()).Status=="DRAFT","fractional-revision-rejected");
  editData["Lines[0].Quantity"]=requested.ToString(System.Globalization.CultureInfo.InvariantCulture);
  using(var revised=await employeeClient.PostAsync("/DepartmentRequests/Edit/"+id,new FormUrlEncodedContent(editData)))
   Check(revised.StatusCode==HttpStatusCode.Redirect&&(await Reload()).Status=="SUBMITTED"&&await db.DepartmentRequestLines.Where(l=>l.RequestId==id).Select(l=>l.Quantity).SingleAsync()==requested,"requester-edits-quantity-and-resubmits");
  Check(await db.DepartmentRequestEvents.AnyAsync(e=>e.RequestId==id&&e.Action=="EDITED"),"quantity-revision-preserves-immutable-audit");
  using(var denied=await employeeClient.GetAsync("/DepartmentRequests/Edit/"+id))Check(denied.Headers.Location?.OriginalString.Contains("Denied")==true,"submitted-request-cannot-be-edited");
  string oldVersion=Convert.ToBase64String((await Reload()).Version);
  using(var approved=await Step(headClient,"department"))Check(approved.StatusCode==HttpStatusCode.Redirect&&(await Reload()).Status=="DEPARTMENT_APPROVED","head-approves-own-department");
  using(var stale=await Step(headClient,"department",oldVersion))Check((await Reload()).Status=="DEPARTMENT_APPROVED","stale-review-does-not-change-request");
  using(var approved=await Step(managerClient,"warehouse"))Check(approved.StatusCode==HttpStatusCode.Redirect&&(await Reload()).Status=="APPROVED","warehouse-manager-second-approval");
  Check(await db.Stock.Where(s=>s.StockId==stock.StockId).Select(s=>s.Quantity).SingleAsync()==original,"approvals-do-not-change-physical-stock");
  int line=await db.DepartmentRequestLines.Where(l=>l.RequestId==id).Select(l=>l.LineId).SingleAsync();
  async Task<HttpResponseMessage> Issue(HttpClient client,Guid guid,decimal quantity,string? token=null,int? lineId=null)
  {
   string html=await client.GetStringAsync("/");
   return await client.PostAsync("/DepartmentRequests/Issue/"+id,new FormUrlEncodedContent(new Dictionary<string,string>
   {{"__RequestVerificationToken",token??Token(html)},{"requestId",guid.ToString()},{"lines[0].LineId",(lineId??line).ToString()},
    {"lines[0].LocationId",stock.LocationId.ToString()},{"lines[0].Quantity",quantity.ToString(System.Globalization.CultureInfo.InvariantCulture)}}));
  }
  async Task<int> Posts()=>await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.DepartmentIssues WHERE DepartmentRequestId={id}").SingleAsync();
  using(var bad=await Issue(storeClient,Guid.NewGuid(),1,"invalid"))Check(bad.StatusCode==HttpStatusCode.BadRequest&&await Posts()==0,"csrf-blocks-issue");
  using(var bad=await Issue(wrongClient,Guid.NewGuid(),1))Check(bad.Headers.Location?.OriginalString.Contains("Denied")==true&&await Posts()==0,"wrong-warehouse-cannot-issue");
  using(var bad=await Issue(storeClient,Guid.NewGuid(),1,lineId:int.MaxValue))Check(bad.StatusCode==HttpStatusCode.OK&&await Posts()==0,"foreign-request-line-rejected");
  var heldOrder=new SalesOrder{OrderCode="QA-DR-H-"+tag,WarehouseId=1,CustomerId=await db.Customers.Select(c=>c.CustomerId).FirstAsync(),OrderDate=DateTime.UtcNow,Status="APPROVED"};
  db.SalesOrders.Add(heldOrder);await db.SaveChangesAsync();
  var heldLine=new SalesOrderDetail{SalesOrderId=heldOrder.SalesOrderId,ProductId=stock.ProductId,Quantity=original,UnitPrice=1};db.SalesOrderDetails.Add(heldLine);await db.SaveChangesAsync();
  await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.SalesReservations(SalesOrderDetailId,Held) VALUES({heldLine.SalesOrderDetailId},{original})");
  try{using var held=await Issue(storeClient,Guid.NewGuid(),1);Check(held.StatusCode==HttpStatusCode.OK&&await Posts()==0,"internal-issue-cannot-consume-sales-holds");}
  finally{await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.SalesReservations WHERE SalesOrderDetailId={heldLine.SalesOrderDetailId}");}
  var firstGuid=Guid.NewGuid();
  using(var issued=await Issue(storeClient,firstGuid,4))Check(issued.StatusCode==HttpStatusCode.Redirect,"first-partial-issue-through-http-sql");
  Check((await Reload()).Status=="PARTIALLY_ISSUED"&&await Posts()==1,"remainder-remains-open");
  using(var denied=await Step(headClient,"cancel",note:"Không được hủy sau khi cấp"))Check(denied.Headers.Location?.OriginalString.Contains("Denied")==true&&(await Reload()).Status=="PARTIALLY_ISSUED","head-cannot-cancel-after-issue-started");
  using(var replay=await Issue(storeClient,firstGuid,4))Check(replay.StatusCode==HttpStatusCode.Redirect&&await Posts()==1,"same-guid-replay-is-idempotent");
  using(var changed=await Issue(storeClient,firstGuid,3))Check(changed.StatusCode==HttpStatusCode.OK&&await Posts()==1,"same-guid-different-intent-rejected");
  using(var shortage=await Issue(storeClient,Guid.NewGuid(),original))Check(shortage.StatusCode==HttpStatusCode.OK&&await Posts()==1,"insufficient-stock-rolls-back");
  using(var issued=await Issue(storeClient,Guid.NewGuid(),original-4))Check(issued.StatusCode==HttpStatusCode.Redirect&&await Posts()==2,"second-partial-issue");
  Check((await Reload()).Status=="PARTIALLY_ISSUED"&&await db.Stock.Where(s=>s.StockId==stock.StockId).Select(s=>s.Quantity).SingleAsync()==0,"outstanding-five-waits-for-new-receipt");
  // Replenish through the existing native import path, not a direct Stock update.
  int supplier=await db.Suppliers.Where(s=>s.IsActive).Select(s=>s.SupplierId).FirstAsync();
  var po=new PurchaseOrder{OrderCode="QA-DR-"+tag,WarehouseId=1,SupplierId=supplier,OrderDate=DateOnly.FromDateTime(DateTime.UtcNow),Status="APPROVED"};db.PurchaseOrders.Add(po);await db.SaveChangesAsync();
  var poLine=new PurchaseOrderDetail{PurchaseOrderId=po.PurchaseOrderId,ProductId=stock.ProductId,Quantity=5,UnitPrice=1};db.PurchaseOrderDetails.Add(poLine);await db.SaveChangesAsync();
  var receipt=new ImportReceipt{ImportCode="QA-DR-IN-"+tag,PurchaseOrderId=po.PurchaseOrderId,WarehouseId=1,SupplierId=supplier,CreatedBy=1,ImportDate=DateTime.UtcNow};db.ImportReceipts.Add(receipt);await db.SaveChangesAsync();
  var importLine=new ImportDetail{ImportId=receipt.ImportId,PurchaseOrderId=po.PurchaseOrderId,OrderDetailId=poLine.OrderDetailId,ProductId=stock.ProductId,WarehouseId=1,LocationId=stock.LocationId,Quantity=5,UnitCost=1};db.ImportDetails.Add(importLine);await db.SaveChangesAsync();
  var inspect=new ImportCheck{ImportId=receipt.ImportId,CheckedBy=1,CheckDate=DateTime.UtcNow,Result="PASS"};db.ImportChecks.Add(inspect);await db.SaveChangesAsync();
  db.ImportCheckDetails.Add(new(){ImportCheckId=inspect.ImportCheckId,ImportId=receipt.ImportId,ImportDetailId=importLine.ImportDetailId,GoodQuantity=5,BadQuantity=0});await db.SaveChangesAsync();
  await new StockPostingService(db).PostAsync("IMPORT",receipt.ImportId,1,Guid.NewGuid(),default);
  Check(await db.Stock.Where(s=>s.StockId==stock.StockId).Select(s=>s.Quantity).SingleAsync()==5,"native-import-replenishes-missing-five");
  using(var issued=await Issue(storeClient,Guid.NewGuid(),5))Check(issued.StatusCode==HttpStatusCode.Redirect&&(await Reload()).Status=="COMPLETED","same-request-completes-after-replenishment");
  using(var replay=await Issue(storeClient,firstGuid,4))Check(replay.StatusCode==HttpStatusCode.Redirect&&await Posts()==3,"historical-replay-after-completion");
  Check(await db.Stock.Where(s=>s.StockId==stock.StockId).Select(s=>s.Quantity).SingleAsync()==0,"exact-physical-conservation-after-all-issues");
  decimal ledger=await db.Database.SqlQuery<decimal>($"""
   SELECT COALESCE(SUM(h.QuantityChange),0) AS Value FROM dbo.StockHistory h JOIN dbo.StockPostings p ON p.PostingId=h.PostingId
   JOIN dbo.DepartmentIssues d ON d.IssueId=p.DepartmentIssueId WHERE d.DepartmentRequestId={id}
   """).SingleAsync();
  Check(ledger==-requested,"unified-ledger-matches-actual-issued-quantity");
  Check(await db.DepartmentRequestEvents.CountAsync(e=>e.RequestId==id)==10,"immutable-workflow-audit-has-no-replay-duplicates");
  bool frozen=false;
  try{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentRequestLines SET Quantity=Quantity+1 WHERE LineId={line}");}catch(SqlException e)when(e.Number==52814){frozen=true;}
  Check(frozen,"submitted-request-quantity-is-frozen-in-sql");
  bool immutable=false;
  try{await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentRequestEvents SET Note=N'changed' WHERE RequestId={id}");}catch(SqlException e)when(e.Number==52813){immutable=true;}
  Check(immutable,"approval-audit-cannot-be-rewritten");
  int alternative=await db.WarehouseLocations.Where(l=>l.WarehouseId==1&&l.LocationId!=stock.LocationId).Select(l=>l.LocationId).FirstAsync();
  bool appendBlocked=false;
  try{await db.Database.ExecuteSqlInterpolatedAsync($"""
   INSERT dbo.DepartmentIssueLines(IssueId,DepartmentRequestId,RequestLineId,WarehouseId,LocationId,ProductId,Quantity)
   SELECT TOP(1) IssueId,{id},{line},1,{alternative},{stock.ProductId},1 FROM dbo.DepartmentIssues WHERE DepartmentRequestId={id}
   """);}catch(SqlException e)when(e.Number==52813){appendBlocked=true;}
  Check(appendBlocked,"cannot-append-lines-after-issue-posting");
  foreach(string stage in new[]{"SUBMITTED","DEPARTMENT_APPROVED","APPROVED"})
  {
   createData["__RequestVerificationToken"]=Token(await employeeClient.GetStringAsync("/DepartmentRequests/Create"));
   using var cancelCreated=await employeeClient.PostAsync("/DepartmentRequests/Create",new FormUrlEncodedContent(createData));
   int cancelId=int.Parse(cancelCreated.Headers.Location!.OriginalString.Split('/').Last());
   async Task<HttpResponseMessage> CancelStep(HttpClient client,string step,string? note=null,string? version=null)
   {
    var current=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==cancelId);
    return await client.PostAsync("/DepartmentRequests/Transition/"+cancelId,new FormUrlEncodedContent(new Dictionary<string,string>
    {{"__RequestVerificationToken",Token(await client.GetStringAsync("/"))},{"version",version??Convert.ToBase64String(current.Version)},{"step",step},{"note",note??""}}));
   }
   if(stage!="SUBMITTED"){using var first=await CancelStep(headClient,"department");}
   if(stage=="APPROVED"){using var second=await CancelStep(managerClient,"warehouse");}
   using(var foreignCancel=await CancelStep(foreignClient,"cancel","Sai phòng"))Check(foreignCancel.Headers.Location?.OriginalString.Contains("Denied")==true,"foreign-head-cannot-cancel-"+stage);
   using(var foreignRevision=await CancelStep(foreignClient,"revision","Sai phòng"))Check(foreignRevision.Headers.Location?.OriginalString.Contains("Denied")==true,"foreign-head-cannot-revise-"+stage);
   using(var empty=await CancelStep(headClient,"cancel"))Check(await db.DepartmentRequests.AsNoTracking().Where(r=>r.RequestId==cancelId).Select(r=>r.Status).SingleAsync()==stage,"head-cancel-needs-reason-"+stage);
   using(var cancel=await CancelStep(headClient,"cancel","Không còn nhu cầu"))Check(cancel.StatusCode==HttpStatusCode.Redirect&&await db.DepartmentRequests.AsNoTracking().Where(r=>r.RequestId==cancelId).Select(r=>r.Status).SingleAsync()=="CANCELLED","head-cancels-before-any-issue-"+stage);
   Check(Regex.IsMatch(await employeeClient.GetStringAsync("/DepartmentRequests/Details/"+cancelId),@"data-pending[^>]*>0(\.0+)?</td>"),"cancelled-has-no-outstanding-"+stage);
   Check(await db.DepartmentRequestEvents.AnyAsync(e=>e.RequestId==cancelId&&e.Action=="CANCEL"&&e.Note.Contains("Không còn nhu cầu")),"cancel-reason-is-audited-"+stage);
  }
  int handoff=await db.Database.SqlQuery<int>($"SELECT MIN(IssueId) AS Value FROM dbo.DepartmentIssues WHERE DepartmentRequestId={id}").SingleAsync();
  async Task<HttpResponseMessage> Receive(HttpClient c)=>await c.PostAsync("/DepartmentRequests/Receive/"+id,new FormUrlEncodedContent(new Dictionary<string,string>
      {{"__RequestVerificationToken",Token(await c.GetStringAsync(path))},{"issueId",handoff.ToString()}}));
  using(var denied=await Receive(headClient))Check(denied.Headers.Location?.OriginalString.Contains("Denied")==true,"only-requester-may-acknowledge");
  using(var ok=await Receive(employeeClient))Check(ok.StatusCode==HttpStatusCode.Redirect,"requester-acknowledges-posted-issue");
  using(var again=await Receive(employeeClient))Check(await db.DepartmentRequestEvents.CountAsync(e=>e.RequestId==id&&e.Action=="RECEIVED")==1,"handoff-retry-does-not-duplicate");
  using(var off=factory.WithWebHostBuilder(h=>h.UseSetting("DepartmentRequests:Enabled","false")))
  using(var offClient=off.CreateClient(new(){AllowAutoRedirect=false}))
  {await Login(offClient,"admin",originalPassword);using var disabled=await offClient.GetAsync("/DepartmentRequests");Check(disabled.StatusCode==HttpStatusCode.NotFound,"feature-off-preserves-old-environment");}
  string details=WebUtility.HtmlDecode(await employeeClient.GetStringAsync(path));Check(details.Contains("Đã cấp đủ")&&details.Contains("Lịch sử xử lý"),"requester-sees-completed-request-and-audit");
  Console.WriteLine($"DEPARTMENT-REQUESTS-COMPLETE checks={checks} request={id}; isolated QA writes, real cookies/CSRF/controllers/SQL/native import and internal issue posting.");
  return 0;
 }
 private static string Token(string html)=>WebUtility.HtmlDecode(Regex.Match(html,"name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value);
}
