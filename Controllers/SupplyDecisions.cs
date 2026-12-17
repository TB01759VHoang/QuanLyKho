using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record SourcingAction(int ActionId,int WarehouseId,int ProductId,string Kind,int Actor,string UserName,string Reason,
    decimal Minimum,decimal Target,bool Enabled,decimal PreviousMinimum,decimal PreviousTarget,bool PreviousEnabled,bool? Accepted,decimal Safety,decimal? Maximum,decimal PreviousSafety,decimal? PreviousMaximum);
public sealed record VendorChoice(int ProductId,int SupplierId,string SupplierName,decimal PurchasePrice,decimal Minimum,decimal Multiple,int? Days)
{
    public decimal Buy(decimal need)=>decimal.Ceiling(Math.Max(need,Minimum)/Math.Max(1,Multiple))*Math.Max(1,Multiple);
}
public sealed record PurchaseTask(int PurchaseOrderId,string OrderCode,int WarehouseId,string ProductCode,decimal Remaining,decimal Bad,decimal Waiting);
public sealed record SupplyComparisons(SourcingAction[] Tasks,VendorChoice[] Vendors,SupplyRow[] Locations,PurchaseTask[] Open);

public sealed partial class SupplyController
{
    private int Actor=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static bool Approver(ClaimsPrincipal user)=>Access.Can(user,Access.ManageCatalog)&&Access.Can(user,Access.ApprovePurchase);
    private static IQueryable<SourcingAction> Actions(WarehouseDbContext db)=>db.Database.SqlQueryRaw<SourcingAction>("""
        SELECT a.ActionId,a.WarehouseId,a.ProductId,a.Kind,a.Actor,u.UserName,a.Reason,a.Minimum,a.Target,a.Enabled,
           a.PreviousMinimum,a.PreviousTarget,a.PreviousEnabled,a.Accepted,a.Safety,a.Maximum,a.PreviousSafety,a.PreviousMaximum
        FROM dbo.SourcingActions a JOIN dbo.Users u ON u.UserId=a.Actor
        """);
    private async Task Compare(IReadOnlyList<SupplyRow> items,CancellationToken ct)
    {
        if(!await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.SourcingActions') IS NOT NULL").AnyAsync(ct))return;
        var wh=items.Select(x=>x.WarehouseId).Distinct().ToArray();
        var ids=items.Select(x=>x.ProductId).Distinct().ToArray();
        var tasks=await Actions(db).Where(x=>wh.Contains(x.WarehouseId)&&ids.Contains(x.ProductId)).OrderByDescending(x=>x.ActionId).ToArrayAsync(ct);
        var day=WarehouseTime.Today;
        var quotes=Access.Can(User,Access.ViewPrices)?await db.Database.SqlQuery<VendorChoice>($"""
            SELECT v.ProductId,s.SupplierId,s.SupplierName,v.PurchasePrice,ISNULL(v.MinOrderQuantity,0) Minimum,ISNULL(v.OrderMultiple,1) Multiple,
            ISNULL(v.LeadTimeDays,s.DefaultLeadTimeDays) Days
            FROM dbo.ProductSuppliers v JOIN dbo.Suppliers s ON s.SupplierId=v.SupplierId
            WHERE v.PurchasePrice>0 AND s.IsActive=1 AND v.IsActive=1
                AND (v.ValidFrom IS NULL OR v.ValidFrom<={day}) AND (v.ValidTo IS NULL OR v.ValidTo>={day})
            """).Where(q=>ids.Contains(q.ProductId)).OrderBy(q=>q.Days??int.MaxValue).ThenBy(q=>q.PurchasePrice).ToArrayAsync(ct):[];
        int[] allowed=Access.AssignedWarehouses(User);
        bool admin=User.IsInRole(Access.Admin);
        var locations=await SupplyPlanning.Query(db,day).Where(l=>ids.Contains(l.ProductId)&&(admin||allowed.Contains(l.WarehouseId))).ToArrayAsync(ct);
        var open=Access.Can(User,Access.PurchaseRead)?await db.Database.SqlQueryRaw<PurchaseTask>("""
            SELECT o.PurchaseOrderId,o.OrderCode,o.WarehouseId,p.ProductCode,l.Remaining,l.Bad,l.Waiting
            FROM dbo.PurchaseProgress l JOIN dbo.PurchaseOrders o ON o.PurchaseOrderId=l.PurchaseOrderId JOIN dbo.Products p ON p.ProductId=l.ProductId
            WHERE o.Status IN('APPROVED','PARTIAL') AND l.Remaining>0
            """).Where(r=>wh.Contains(r.WarehouseId)).ToArrayAsync(ct):[];
        ViewData["Comparison"]=new SupplyComparisons(tasks,quotes,locations,open);
    }

    [HttpPost]
    public async Task<IActionResult> Propose(int warehouseId,int productId,string kind,string reason,decimal minimum,decimal target,bool enabled,CancellationToken ct,decimal safety=0,decimal? maximum=null)
    {
        if(!Access.CanAccess(User,warehouseId))return Forbid();
        if(!ModelState.IsValid||kind is not ("RULE" or "SOURCE")||string.IsNullOrWhiteSpace(reason)||reason.Length>250||
           !StockBand.Valid(safety,minimum,target,maximum))
        {
            TempData["Error"]=StockBand.Help+" Nhập lý do thay đổi (tối đa 250 ký tự).";
            return RedirectToAction(nameof(Index),new{warehouseId});
        }
        if(!await StockBand.Installed(db,ct))return View("Unavailable");
        int created=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.SourcingActions(WarehouseId,ProductId,Kind,Actor,Reason,Minimum,Target,Enabled,PreviousMinimum,PreviousTarget,PreviousEnabled,Safety,Maximum,PreviousSafety,PreviousMaximum)
            SELECT {warehouseId},{productId},{kind},{Actor},{reason.Trim()},{minimum},{target},{enabled},s.Minimum,s.Target,s.Enabled,{safety},{maximum},b.Safety,b.Maximum
            FROM dbo.WarehouseSupply s JOIN dbo.StockBands b ON s.WarehouseId=b.WarehouseId AND s.ProductId=b.ProductId
            WHERE s.WarehouseId={warehouseId} AND s.ProductId={productId} AND NOT EXISTS(
              SELECT 1 FROM dbo.SourcingActions WITH(UPDLOCK,HOLDLOCK) WHERE WarehouseId={warehouseId} AND ProductId={productId} AND Kind={kind} AND DecidedAt IS NULL)
            """,ct);
        if(created!=1)return Conflict("Đã có việc mở cho mã này hoặc mã không còn hoạt động.");
        return RedirectToAction(nameof(Index),new{warehouseId});
    }

    [HttpPost]
    public async Task<IActionResult> Decide(int id,string decision,CancellationToken ct)
    {
        if(!await StockBand.Installed(db,ct))return View("Unavailable");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT ActionId FROM dbo.SourcingActions WITH(UPDLOCK,HOLDLOCK) WHERE ActionId={id}",ct);
        var a=await Actions(db).SingleOrDefaultAsync(x=>x.ActionId==id,ct);
        if(a==null||a.Accepted!=null||decision is not ("yes" or "no"))return Conflict();
        if(!Access.CanAccess(User,a.WarehouseId)||!(a.Kind=="RULE"?Approver(User)&&a.Actor!=Actor:Access.Can(User,Access.PurchaseWrite)))return Forbid();
        bool yes=decision=="yes";
        var current=await SupplyPlanning.Query(db,WarehouseTime.Today).SingleOrDefaultAsync(x=>x.WarehouseId==a.WarehouseId&&x.ProductId==a.ProductId,ct);
        if(current==null)return Conflict("Sản phẩm hoặc kho đã ngừng hoạt động.");
        if(yes&&a.Kind=="SOURCE"&&!current.SupplierId.HasValue)return Conflict("Cần báo giá còn hiệu lực trước khi xác nhận đã tìm được nguồn.");
        if(yes&&a.Kind=="RULE")
        {
            var band=await StockBand.Query(db).SingleAsync(b=>b.WarehouseId==a.WarehouseId&&b.ProductId==a.ProductId,ct);
            if(band.Safety!=a.PreviousSafety||band.Maximum!=a.PreviousMaximum||current.Minimum!=a.PreviousMinimum||current.Target!=a.PreviousTarget||current.Enabled!=a.PreviousEnabled)return Conflict("Chính sách đã đổi, cần xem xét lại.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.WarehouseSupplyRules SET Minimum={a.Minimum},Target={a.Target},Safety={a.Safety},Maximum={a.Maximum},Enabled={a.Enabled},UpdatedBy={Actor},UpdatedAt=SYSUTCDATETIME()
                WHERE WarehouseId={a.WarehouseId} AND ProductId={a.ProductId};
                IF @@ROWCOUNT=0 INSERT dbo.WarehouseSupplyRules(WarehouseId,ProductId,Minimum,Target,Enabled,UpdatedBy,Safety,Maximum)
                  VALUES({a.WarehouseId},{a.ProductId},{a.Minimum},{a.Target},{a.Enabled},{Actor},{a.Safety},{a.Maximum});
                """,ct);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SourcingActions SET Accepted={yes},DecidedBy={Actor},DecidedAt=SYSUTCDATETIME() WHERE ActionId={id}",ct);
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Index),new{warehouseId=a.WarehouseId});
    }
}
