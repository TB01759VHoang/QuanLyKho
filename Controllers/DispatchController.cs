using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using System.Security.Claims;

namespace QuanLyKho.Controllers;

public sealed record DispatchRow(int NoteId,string Kind,int DocumentId,int WarehouseId,string Step,string Note,DateTime? DueAt,int Attempts,
    DateTime WrittenAt,string UserName,string Code,int LinkId);
public sealed record DispatchHistory(int NoteId,string UserName,string Step,string Note,DateTime? DueAt,DateTime WrittenAt);
public sealed record DispatchPanel(string Kind,int Id,int Warehouse,bool CanWrite,bool CanAsk,DispatchHistory[] Log);
public static class DispatchLog
{
    public static bool Stock(ClaimsPrincipal u)=>Access.Can(u,Access.DepartmentIssue)||Access.Can(u,Access.DepartmentWarehouseApprove);
    public static bool View(ClaimsPrincipal u,string kind)=>kind switch{
        "sale"=>Access.Can(u,Access.SalesRead),
        "delivery"=>Access.Can(u,Access.Deliver)&&Access.Can(u,Access.SalesRead),
        "transfer"=>Access.Can(u,Access.WarehouseRead)&&(Access.Can(u,Access.PostTransfer)||Access.Can(u,Access.Receive)||Access.Can(u,Access.Transfer)),
        "request"=>Stock(u)&&Access.Can(u,Access.DepartmentRead),_=>false};
    public static bool Manage(ClaimsPrincipal u,string kind)=>View(u,kind)&&kind switch{
        "sale"=>Access.Can(u,Access.ApproveSales)||Access.Can(u,Access.Export),
        "delivery"=>false,_=>true};
    public static string Controller(string kind)=>kind switch{"sale"=>"Sales","transfer"=>"Transfers","delivery"=>"Exports",_=>"DepartmentRequests"};
    public static string[] Kinds(ClaimsPrincipal user,bool internalEnabled)=>
        new[]{"sale","delivery","request","transfer"}.Where(k=>View(user,k)&&(k!="request"||internalEnabled)).ToArray();
    public static IQueryable<DispatchRow> Queue(WarehouseDbContext db,ClaimsPrincipal user,string[] kinds)
    {
        var warehouses=Access.AssignedWarehouses(user);
        bool admin=user.IsInRole(Access.Admin);
        return db.Database.SqlQueryRaw<DispatchRow>("SELECT * FROM dbo.DispatchQueue")
            .Where(j=>j.Step!="BACK"&&kinds.Contains(j.Kind)&&(admin||warehouses.Contains(j.WarehouseId)));
    }
    public static Task<bool> Ready(WarehouseDbContext db,CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.DispatchQueue') IS NOT NULL").AnyAsync(ct);
    public static async Task Delivery(WarehouseDbContext db,int id,int warehouse,int actor,string step,string note,DateOnly? retry,CancellationToken ct)
    {
        if(!await Ready(db,ct))return;
        DateTime? due=retry is DateOnly day?WarehouseTime.StartUtc(day):null;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DispatchNotes(Kind,DocumentId,WarehouseId,ActorId,Step,Note,DueAt)
            VALUES('delivery',{id},{warehouse},{actor},{step},{(note.Length>400?note[..400]:note)},{due})
            """,ct);
    }
}

public sealed class DispatchViewComponent(WarehouseDbContext db):ViewComponent
{
    // Only included on an already authorized document. Never render internal notes to a requester.
    public async Task<IViewComponentResult> InvokeAsync(string kind,int id,int warehouse)
    {
        var ct=HttpContext.RequestAborted;
        if(!await DispatchLog.Ready(db,ct))return Content("");
        bool full=DispatchLog.View(UserClaimsPrincipal,kind)&&Access.CanAccess(UserClaimsPrincipal,warehouse);
        if(!full&&kind!="request")return Content("");
        var log=await db.Database.SqlQuery<DispatchHistory>($"""
            SELECT TOP (12) n.NoteId,u.UserName,n.Step,n.Note,n.DueAt,n.WrittenAt
            FROM dbo.DispatchNotes n JOIN dbo.Users u ON u.UserId=n.ActorId
            WHERE n.Kind={kind} AND n.DocumentId={id} ORDER BY n.NoteId DESC
            """).ToArrayAsync(ct);
        if(!full)return Content(log.FirstOrDefault()?.DueAt is DateTime next?
            $"Kho hẹn phản hồi trước {WarehouseTime.Format(next)} (giờ Việt Nam).":"");
        return View(new DispatchPanel(kind,id,warehouse,DispatchLog.Manage(UserClaimsPrincipal,kind),
            kind=="sale"&&Access.Can(UserClaimsPrincipal,Access.SalesWrite),log));
    }
}

[Authorize]
public sealed class DispatchController(WarehouseDbContext db,DepartmentRequestGate gate):Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var kinds=DispatchLog.Kinds(User,gate.IsEnabled);
        if(kinds.Length==0)return Forbid();
        if(!await DispatchLog.Ready(db,ct))return NotFound();
        return View(await DispatchLog.Queue(db,User,kinds)
            .OrderBy(j=>j.DueAt).ThenBy(j=>j.WrittenAt).ToArrayAsync(ct));
    }

    [HttpPost,Authorize(Policy=Access.SalesRead),Authorize(Policy=Access.SalesWrite)]
    public async Task<IActionResult> Retry(int id,int last,DateOnly? retryOn,string? note,CancellationToken ct)
    {
        if(!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var actor))return Forbid();
        if(!ModelState.IsValid||!retryOn.HasValue||retryOn.Value<WarehouseTime.Today||
           string.IsNullOrWhiteSpace(note)||note.Trim().Length>400)
            return BadRequest("Cần ngày giao lại từ hôm nay và nội dung đã thống nhất với khách.");
        if(!await DeliveryRecovery.Ready(db,ct)||!await DispatchLog.Ready(db,ct))return NotFound();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var trip=await db.Deliveries.FromSqlInterpolated($"SELECT * FROM dbo.Deliveries WITH(UPDLOCK,HOLDLOCK) WHERE DeliveryId={id}")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if(trip==null)return NotFound();
        var sale=await (from e in db.ExportReceipts join s in db.SalesOrders on e.SalesOrderId equals s.SalesOrderId
            where e.ExportId==trip.ExportId&&e.Status=="COMPLETED"&&e.WarehouseId==s.WarehouseId
            select new {s.SalesOrderId,s.WarehouseId,s.CreatedByUserId}).SingleOrDefaultAsync(ct);
        if(sale==null||!Access.CanAccess(User,sale.WarehouseId)||
           (sale.CreatedByUserId!=actor&&!Access.Can(User,Access.Deliver)))return Forbid();
        if(trip.DeliveryStatus!="FAILED"||await DeliveryRecovery.Returns(db,trip.ExportId).AnyAsync(r=>r.DeliveryId==id,ct))
            return Conflict("Chuyến đã thay đổi hoặc đang nhận lại hàng. Hãy mở lại đơn bán.");
        int current=await db.Database.SqlQuery<int>($"""
            SELECT ISNULL(MAX(NoteId),0) AS Value FROM dbo.DispatchNotes WITH(UPDLOCK,HOLDLOCK)
            WHERE Kind='delivery' AND DocumentId={id}
            """).SingleAsync(ct);
        if(current!=last)return Conflict("Chuyến đã có lịch mới. Hãy mở lại đơn bán.");
        await db.Deliveries.Where(d=>d.DeliveryId==id)
            .ExecuteUpdateAsync(s=>s.SetProperty(d=>d.PlannedUtc,WarehouseTime.StartUtc(retryOn!.Value)),ct);
        await DispatchLog.Delivery(db,id,sale.WarehouseId,actor,"RETRY",note.Trim(),retryOn,ct);
        await tx.CommitAsync(ct);
        TempData["Success"]="Đã cập nhật lịch cho kho. Chuyến vẫn chờ kho gửi giao lại.";
        return RedirectToAction("Details","Sales",new{id=sale.SalesOrderId});
    }

    [HttpPost]
    public async Task<IActionResult> Update(string kind,int id,int last,string? note,DateTime? due,bool ask,CancellationToken ct)
    {
        if(!DispatchLog.View(User,kind)||!(ask?kind=="sale"&&Access.Can(User,Access.SalesWrite):DispatchLog.Manage(User,kind))||
           !int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var actor)||!await DispatchLog.Ready(db,ct))return Forbid();
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(note)||note.Trim().Length>400||
            !ask&&(!due.HasValue||due<=WarehouseTime.Local(DateTime.UtcNow)))return BadRequest("Nhập nội dung và chọn giờ sắp tới tại Việt Nam.");
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        int wh=kind switch{
            "request" when gate.IsEnabled=>await db.DepartmentRequests.Where(r=>r.RequestId==id&&(r.Status=="APPROVED"||r.Status=="PARTIALLY_ISSUED")).Select(r=>r.WarehouseId).SingleOrDefaultAsync(ct),
            "sale"=>await db.SalesOrders.Where(s=>s.SalesOrderId==id&&(s.Status=="NEW"||s.Status=="APPROVED"||s.Status=="PREPARING")).Select(s=>s.WarehouseId).SingleOrDefaultAsync(ct),
            "transfer"=>await db.StockTransfers.Where(t=>t.TransferId==id&&t.Status=="IN_TRANSIT").Select(t=>t.ToWarehouseId).SingleOrDefaultAsync(ct),
            _=>0};
        if(wh==0||!Access.CanAccess(User,wh))return Forbid();
        int current=await db.Database.SqlQuery<int>($"""
            SELECT ISNULL(MAX(NoteId),0) AS Value FROM dbo.DispatchNotes WITH(UPDLOCK,HOLDLOCK) WHERE Kind={kind} AND DocumentId={id}
            """).SingleAsync(ct);
        if(last!=current)return Conflict("Đã có lịch mới. Mở lại phiếu trước khi cập nhật.");
        var step=ask?"ASK":"REPLY";
        DateTime? utc=ask?null:due!.Value.AddHours(-7);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DispatchNotes(Kind,DocumentId,WarehouseId,ActorId,Step,Note,DueAt)
            VALUES({kind},{id},{wh},{actor},{step},{note.Trim()},{utc})
            """,ct);
        await tx.CommitAsync(ct);
        return RedirectToAction("Details",DispatchLog.Controller(kind),new{id});
    }
}
