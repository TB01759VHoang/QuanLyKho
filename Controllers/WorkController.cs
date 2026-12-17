using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize,ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class WorkController(WarehouseDbContext db,WorkDesk desk,DepartmentRequestService requests,
    DepartmentRequestGate gate):Controller
{
    private int Me=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private bool Can(string permission)=>Access.Can(User,permission);
    private bool Admin=>User.IsInRole(Access.Admin);
    private Task<bool> Ready(CancellationToken ct)=>WorkDesk.Ready(db,ct);
    private IQueryable<Warehouse> Stores(){
        var ids=Access.AssignedWarehouses(User);
        return db.Warehouses.Where(w=>w.IsActive&&(Admin||ids.Contains(w.WarehouseId)));
    }

    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct){
        if(!await Ready(ct))return View("Upgrade");
        ViewData["DepartmentsEnabled"]=gate.IsEnabled;
        ViewData["Stores"]=await Stores().OrderBy(w=>w.WarehouseCode).ToArrayAsync(ct);
        return View(await desk.Board(User,ct));
    }

    [HttpGet]
    public async Task<IActionResult> New(string kind,CancellationToken ct,int? warehouseId=null,int? productId=null,long? postingId=null){
        if(!Allowed(kind)||warehouseId.HasValue&&!Access.CanAccess(User,warehouseId.Value))return Forbid();
        if(!await Ready(ct))return View("Upgrade");
        ViewData["Kind"]=kind;
        ViewData["Stores"]=await Stores().OrderBy(w=>w.WarehouseCode).ToArrayAsync(ct);
        if(kind=="SUPPLY")ViewData["Options"]=await (from p in db.Products join u in db.Units on p.UnitId equals u.UnitId
            where p.IsActive orderby p.ProductName select new Microsoft.AspNetCore.Mvc.Rendering.SelectListItem(
            p.ProductCode+" · "+p.ProductName+" ("+u.UnitName+")",p.ProductId.ToString(),p.ProductId==productId)).ToListAsync(ct);
        ViewData["WarehouseId"]=warehouseId;ViewData["PostingId"]=postingId;
        return View();
    }
    private bool Allowed(string kind)=>kind switch{
        "SUPPLY"=>Can(Access.SupplySuggest)&&Can(Access.WarehouseRead),
        "VARIANCE"=>Can(Access.Audit),_=>false};
    [HttpPost]
    public async Task<IActionResult> New(string kind,int warehouseId,int? productId,int? quantity,long? postingId,string? reason,CancellationToken ct){
        if(!Allowed(kind)||!Access.CanAccess(User,warehouseId))return Forbid();
        if(!await Ready(ct))return NotFound();
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(reason)||reason.Length>400||
           !await Stores().AnyAsync(w=>w.WarehouseId==warehouseId,ct))return BadRequest("Kiểm tra kho, số lượng và lý do.");
        if(kind=="SUPPLY"){
            if(postingId!=null||quantity is null or <=0||!await db.Products.AnyAsync(p=>p.ProductId==productId&&p.IsActive,ct))
                return BadRequest("Chọn sản phẩm hoạt động và số lượng dương.");
        }else if(productId!=null||quantity!=null||postingId==null||
            !await db.StockHistory.AnyAsync(h=>h.PostingId==postingId&&h.WarehouseId==warehouseId,ct))
            return BadRequest("Mã ghi sổ không thuộc kho đã chọn.");
        try{
            int inserted=await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.WorkTickets(Kind,WarehouseId,Actor,ProductId,Quantity,PostingId,Reason)
                SELECT {kind},{warehouseId},{Me},{productId},{quantity},{postingId},{reason.Trim()}
                WHERE NOT EXISTS(SELECT 1 FROM dbo.WorkTickets WITH(UPDLOCK,HOLDLOCK)
                  WHERE Kind={kind} AND WarehouseId={warehouseId} AND AnsweredAt IS NULL
                  AND (ProductId={productId} OR PostingId={postingId}))
                """,ct);
            if(inserted==0)TempData["Error"]="Đã có yêu cầu đang chờ cho mặt hàng hoặc chứng từ này. Không tạo trùng.";
            else TempData["Success"]=kind=="SUPPLY"?"Đã gửi đề xuất cho bộ phận mua hàng.":"Đã gửi sai lệch cho quản lý kho.";
        }catch(SqlException e)when(e.Number is 2601 or 2627){
            TempData["Error"]="Đã có yêu cầu đang chờ cho mặt hàng hoặc chứng từ này. Không tạo trùng.";
        }
        return RedirectToAction(nameof(Index));
    }
    [HttpPost]
    public async Task<IActionResult> Answer(int id,string? answer,CancellationToken ct){
        if(!await Ready(ct))return NotFound();
        var ticket=await desk.Tickets(User,Me).SingleOrDefaultAsync(t=>t.TicketId==id,ct);
        if(ticket==null||!WorkDesk.CanAnswer(User,ticket.Kind)||ticket.Actor==Me)return Forbid();
        if(string.IsNullOrWhiteSpace(answer)||answer.Length>400)return BadRequest("Cần ghi kết quả xử lý.");
        int count=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.WorkTickets SET Answer={answer.Trim()},AnsweredBy={Me},AnsweredAt=SYSUTCDATETIME()
            WHERE TicketId={id} AND AnsweredAt IS NULL AND Actor<>{Me} AND WarehouseId={ticket.WarehouseId}
            """,ct);
        TempData[count==1?"Success":"Error"]=count==1?"Đã lưu phản hồi cho người gửi.":"Việc này đã được phản hồi.";
        return RedirectToAction(nameof(Index));
    }

    [HttpGet,Authorize(Policy=Access.DepartmentRead)]
    public async Task<IActionResult> Review(CancellationToken ct){
        if(!gate.IsEnabled||!await Ready(ct))return NotFound();
        return View((await desk.Board(User,ct)).Reviews);
    }
    [HttpPost,Authorize(Policy=Access.DepartmentRead)]
    public async Task<IActionResult> Approve(string[] selected,bool confirmed,CancellationToken ct){
        if(!gate.IsEnabled||!await Ready(ct))return NotFound();
        if(!ModelState.IsValid||!confirmed||selected.Length is 0 or >30)return BadRequest("Chọn 1 đến 30 phiếu và xác nhận đã xem các dòng hàng.");
        var items=new Dictionary<int,(string Version,string Action)>();
        foreach(var key in selected){
            var parts=key.Split(':');
            if(parts.Length!=3||!int.TryParse(parts[0],out var id)||id<=0||parts[1] is not ("SUBMITTED" or "DEPARTMENT_APPROVED")
                ||!items.TryAdd(id,(parts[2],parts[1]=="SUBMITTED"?"department":"warehouse")))return BadRequest();
        }
        var skipped=new List<int>();
        foreach(var (id,choice) in items.OrderBy(p=>p.Key)){
            try{
                await requests.TransitionAsync(User,id,choice.Version,choice.Action,null,ct,bulk:true);
            }catch(Exception e)when(e is DepartmentRequestException or DbUpdateConcurrencyException or UnauthorizedAccessException or SqlException{Number:1205}){
                skipped.Add(id);
            }finally{db.ChangeTracker.Clear();}
        }
        TempData["Success"]=$"Đã duyệt {items.Count-skipped.Count}/{items.Count} phiếu. Chưa ghi giảm tồn.";
        if(skipped.Count>0)TempData["Error"]="Phiếu đã đổi trạng thái, người duyệt hoặc có ngoại lệ. Kiểm tra riêng các số "+string.Join(", ",skipped);
        return RedirectToAction(nameof(Review));
    }

    [HttpGet,Authorize(Policy=Access.DepartmentApprove)]
    public async Task<IActionResult> Delegations(CancellationToken ct){
        if(!gate.IsEnabled||!await Ready(ct))return NotFound();
        int? dept=await (from u in db.Users join e in db.Employees on u.EmployeeId equals e.EmployeeId
            where u.UserId==Me select e.DepartmentId).FirstOrDefaultAsync(ct);
        if(!Admin&&dept==null)return Forbid();
        ViewData["Departments"]=await db.Departments.Where(d=>Admin||d.DepartmentId==dept).OrderBy(d=>d.DepartmentName).ToArrayAsync(ct);
        ViewData["People"]=await db.Database.SqlQuery<DeskPerson>($"""
          SELECT DISTINCT u.UserId,u.UserName,d.DepartmentId,d.DepartmentName,
          CONVERT(bit,CASE WHEN h.UserId IS NULL THEN 0 ELSE 1 END) Head
          FROM dbo.Users u JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId JOIN dbo.Departments d ON d.DepartmentId=e.DepartmentId
          JOIN dbo.UserRoles ur ON ur.UserId=u.UserId JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
          LEFT JOIN dbo.DepartmentReviewers h ON h.UserId=u.UserId
          WHERE p.PermissionCode='DEPARTMENT_REQUEST_READ' AND e.IsActive=1 AND u.IsActive=1 AND u.UserId<>{Me}
          AND ({Admin}=1 OR e.DepartmentId={dept} OR h.UserId IS NOT NULL)
          """).OrderBy(p=>p.DepartmentName).ThenBy(p=>p.UserName).ToArrayAsync(ct);
        return View(await db.Database.SqlQuery<AssignmentLog>($"""
          SELECT a.DelegationId,d.DepartmentId,d.DepartmentName,u.UserName Owner,v.UserName Receiver,a.Reason,
          ISNULL(a.StartsAt,a.CreatedAt) StartsAt,a.ExpiresAt,a.RevokedAt,z.UserName Revoker,a.AssignedBy
          FROM dbo.DepartmentDelegations a JOIN dbo.Departments d ON d.DepartmentId=a.DepartmentId
          JOIN dbo.Users u ON u.UserId=a.AssignedBy JOIN dbo.Users v ON v.UserId=a.Reviewer
          LEFT JOIN dbo.Users z ON z.UserId=a.RevokedBy WHERE ({Admin}=1 OR a.DepartmentId={dept})
          """).OrderByDescending(x=>x.DelegationId).ToArrayAsync(ct));
    }
    [HttpPost,Authorize(Policy=Access.DepartmentApprove)]
    public async Task<IActionResult> Assign(int department,int reviewer,int days,DateOnly? starts,string? reason,long? revoke,CancellationToken ct){
        if(!gate.IsEnabled||!await Ready(ct))return NotFound();
        if(!ModelState.IsValid)return BadRequest("Kiểm tra lại ngày bắt đầu và thời hạn.");
        try{await requests.DelegateAsync(User,department,reviewer,days,reason,revoke,ct,starts);
            TempData["Success"]=revoke.HasValue?"Đã thu hồi phân công.":"Đã lưu phân công có thời hạn.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Delegations));
    }

    [HttpGet,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> History(CancellationToken ct,int page=1){
        if(!await Ready(ct))return View("Upgrade");
        page=Math.Clamp(page,1,100000);
        ViewData["Page"]=page;
        return View(await db.Database.SqlQueryRaw<PermissionChange>("""
          SELECT ISNULL(u.UserName,N'Nâng cấp 056') Actor,r.RoleName,r.Previous,r.CurrentCodes,r.ChangedAt
          FROM dbo.RoleChanges r LEFT JOIN dbo.Users u ON u.UserId=r.Actor
          UNION ALL SELECT u.UserName,CONCAT(N'Tài khoản ',l.RecordId),N'Phân công tài khoản',l.Details,l.CreatedAt
          FROM dbo.ActivityLogs l JOIN dbo.Users u ON u.UserId=l.UserId WHERE l.ActionName='ACCOUNT_SCOPE'
          """).OrderByDescending(c=>c.ChangedAt).ThenBy(c=>c.RoleName).Skip((page-1)*40).Take(41).ToArrayAsync(ct));
    }

    [HttpGet,Authorize(Policy=Access.WarehouseRead)]
    public async Task<IActionResult> Finance(CancellationToken ct,bool excel=false,int? warehouseId=null,string state="PENDING"){
        if(!Can(Access.RefundCreate)&&!Can(Access.RefundConfirm))return Forbid();
        if(warehouseId.HasValue&&!Access.CanAccess(User,warehouseId.Value))return Forbid();
        if(!await Ready(ct))return View("Upgrade");
        if(state is not ("PENDING" or "PAID" or "CANCELLED" or "ALL"))return BadRequest();
        var q=desk.Cash(User);
        if(warehouseId.HasValue)q=q.Where(x=>x.WarehouseId==warehouseId);
        if(state!="ALL")q=q.Where(x=>x.State==state);
        var result=await q.OrderByDescending(x=>x.RefundId).ToArrayAsync(ct);
        if(excel){
            var rows=new List<string[]>{new[]{"Phiếu","Mã hoàn","Kho","Chiều","Số tiền VND","Trạng thái","Ngày lập (VN)","Ngày xử lý (VN)","Chứng từ hoặc lý do"}};
            rows.AddRange(result.Select(x=>new[]{x.Code,x.RefundId.ToString(),x.WarehouseId.ToString(),x.Kind=="customer"?"Chi":"Thu",
                x.Amount.ToString(),x.State,WarehouseTime.Format(x.CreatedAt),x.ClosedAt.HasValue?WarehouseTime.Format(x.ClosedAt.Value):"",x.Evidence??""}));
            return File(SupplierWorkbook.Write(rows),"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","Doi-soat-hoan-tien.xlsx");
        }
        ViewData["Stores"]=await Stores().OrderBy(w=>w.WarehouseCode).ToArrayAsync(ct);
        ViewData["State"]=state;ViewData["WarehouseId"]=warehouseId;
        return View(result);
    }
}
