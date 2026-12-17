using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record SupplierEvent(int EntryId,int OrderDetailId,string Step,string UserName,decimal Quantity,DateOnly? DueOn,string Note,int? SupersededBy,decimal Delivered);
public sealed record DockProgress(int OrderDetailId,decimal Closed,decimal Remaining,decimal Waiting,decimal Good);
public static class Dock
{
    public static Task<bool> Ready(WarehouseDbContext db,CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.PurchaseProgress') IS NOT NULL").AnyAsync(ct);
    public static IQueryable<DockProgress> Lines(WarehouseDbContext db,int id)=>db.Database.SqlQuery<DockProgress>($"""
        SELECT OrderDetailId,Closed,Remaining,Waiting,Good FROM dbo.PurchaseProgress WHERE PurchaseOrderId={id}
        """);
    public static IQueryable<SupplierEvent> History(WarehouseDbContext db,int id)=>db.Database.SqlQuery<SupplierEvent>($"""
        SELECT f.EntryId,f.OrderDetailId,f.Step,u.UserName,f.Quantity,f.DueOn,f.Note,f.SupersededBy,f.Delivered
        FROM dbo.PurchaseFollowUps f JOIN dbo.Users u ON u.UserId=f.Actor
        JOIN dbo.PurchaseOrderDetails l ON l.OrderDetailId=f.OrderDetailId WHERE l.PurchaseOrderId={id}
        """);
    public static Task Lock(WarehouseDbContext db,int id,CancellationToken ct)=>db.Database.ExecuteSqlInterpolatedAsync(
        $"SELECT PurchaseOrderId FROM dbo.PurchaseOrders WITH (UPDLOCK,HOLDLOCK) WHERE PurchaseOrderId={id}",ct);
}

public sealed partial class PurchasesController
{
    [HttpPost]
    public async Task<IActionResult> Follow(int id,int line,string step,string? note,decimal quantity,DateOnly? due,int? replace,CancellationToken ct)
    {
        if(!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var actor)||!await Dock.Ready(db,ct)||
            !(step switch{"CLOSE"=>Access.Can(User,Access.ApprovePurchase),"EXCESS"=>Access.Can(User,Access.Receive),
                "PROMISE" or "EXTRA_PO" or "SEND_BACK"=>Access.Can(User,Access.PurchaseWrite),_=>false}))return Forbid();
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(note)||note.Trim().Length>300||
           !InputNumbers.IsWhole(quantity)||quantity<1||quantity>999999999||step=="PROMISE"&&(due==null||due<WarehouseTime.Today))
            return BadRequest("Kiểm tra số lượng, ngày hẹn và biên bản.");
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        await Dock.Lock(db,id,ct);
        var order=await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(o=>o.PurchaseOrderId==id,ct);
        if(order==null||!Access.CanAccess(User,order.WarehouseId))return Forbid();
        if(order.Status is "NEW" or "CANCELLED")return Conflict();
        var p=await Dock.Lines(db,id).SingleOrDefaultAsync(l=>l.OrderDetailId==line,ct);
        if(p==null)return NotFound();
        var active=await Dock.History(db,id).Where(x=>x.OrderDetailId==line&&x.SupersededBy==null).ToListAsync(ct);
        var old=active.SingleOrDefault(x=>x.EntryId==replace);
        if(replace!=null&&old==null)return Conflict();
        if(step=="CLOSE"&&(replace!=null||quantity!=p.Remaining||p.Waiting>0))
            return Conflict("Cần xử lý các phiếu chờ kiểm và xác nhận đúng phần chưa nhận đạt.");
        if(step=="PROMISE"&&(old!=null&&old.Step!="PROMISE"||quantity+active.Where(x=>x.Step=="PROMISE"&&x.EntryId!=replace).Sum(x=>x.Quantity-x.Delivered)>p.Remaining))
            return Conflict("Lịch giao vượt phần chưa đạt. Đổi lịch cũ hoặc điều chỉnh số lượng.");
        if(step=="EXCESS"&&replace!=null||step is "SEND_BACK" or "EXTRA_PO"&&(old?.Step!="EXCESS"||quantity!=old.Quantity))return Conflict();
        var newId=await db.Database.SqlQuery<int>($"""
            INSERT dbo.PurchaseFollowUps(OrderDetailId,Actor,Step,Quantity,DueOn,Note)
            OUTPUT inserted.EntryId AS Value VALUES({line},{actor},{step},{quantity},{(step=="PROMISE"?due:null)},{note.Trim()})
            """).ToListAsync(ct);
        if(replace!=null||step=="CLOSE")
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.PurchaseFollowUps SET SupersededBy={newId.Single()}
                WHERE OrderDetailId={line} AND SupersededBy IS NULL AND
                (EntryId={replace} OR ({step}='CLOSE' AND Step='PROMISE'))
                """,ct);
        await tx.CommitAsync(ct);
        TempData["Success"]="Đã lưu tiến độ. Chỉ phiếu nhập được kiểm và chốt mới tăng tồn kho.";
        return RedirectToAction(nameof(Details),new{id});
    }
}
