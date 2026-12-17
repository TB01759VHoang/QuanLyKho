using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record SalesDecision(int DecisionId,string Kind,int? LineId,decimal? Quantity,int? DeliveryId,string? OldAddress,
    string? NewAddress,string? Snapshot,string Reason,int RequestedBy,string UserName,bool? Accepted);
public sealed record PriceChange(int Id,string Product,decimal Standard,decimal Offered,decimal Quantity);
public sealed record SalesActionPanel(SalesDecision[] History,PriceChange[] Discounts,Delivery[] Trips,string Signature,string Version);
public sealed partial class SalesController
{
    private IQueryable<Delivery> ChangeableTrips()
    {
        var returned=db.Database.SqlQueryRaw<int>("SELECT DeliveryId AS Value FROM dbo.FailedReturns");
        return db.Deliveries.Where(t=>(t.DeliveryStatus=="WAITING"||t.DeliveryStatus=="SHIPPING"||t.DeliveryStatus=="FAILED")
            && t.DeliveryMethod!="PICKUP" && !returned.Contains(t.DeliveryId));
    }
    private Task<bool> HasDecisions(CancellationToken ct)=>db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.SalesDecisions') IS NOT NULL").AnyAsync(ct);
    private IQueryable<SalesDecision> Decisions(int id)=>db.Database.SqlQuery<SalesDecision>($"""
        SELECT d.DecisionId,d.Kind,d.LineId,d.Quantity,d.DeliveryId,d.OldAddress,d.NewAddress,d.Snapshot,d.Reason,d.RequestedBy,u.UserName,d.Accepted
        FROM dbo.SalesDecisions d JOIN dbo.Users u ON u.UserId=d.RequestedBy WHERE d.SalesOrderId={id}
        """);
    private async Task<SalesActionPanel> Policy(int id,string version,CancellationToken ct)
    {
        var discounts=await (from d in db.SalesOrderDetails join p in db.Products on d.ProductId equals p.ProductId
            where d.SalesOrderId==id&&d.UnitPrice<p.ListPrice orderby d.SalesOrderDetailId
            select new PriceChange(d.SalesOrderDetailId,p.ProductName,p.ListPrice!.Value,d.UnitPrice,d.Quantity)).ToArrayAsync(ct);
        var trips=await (from d in ChangeableTrips().AsNoTracking() join e in db.ExportReceipts on d.ExportId equals e.ExportId
            where e.SalesOrderId==id select d).ToArrayAsync(ct);
        var past=await Decisions(id).OrderByDescending(d=>d.DecisionId).ToArrayAsync(ct);
        string signature=DraftVersion.For(version,discounts);
        int? price=past.FirstOrDefault(x=>x.Kind=="PRICE"&&x.Snapshot==signature)?.DecisionId;
        return new(past,discounts,trips,signature,discounts.Length>0?DraftVersion.For(signature,price):version);
    }
    [HttpPost,Authorize(Policy=Access.SalesWrite)]
    public async Task<IActionResult> RequestChange(int id,string kind,string reason,int? line,decimal? quantity,int? delivery,
        string? address,string? snapshot,CancellationToken ct)
    {
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>300||!await HasDecisions(ct))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var order=await LockOrderAsync(id,ct);
        if(order==null||!Access.CanAccess(User,order.WarehouseId))return Forbid();
        string? old=null;
        if(kind=="PRICE")
        {
            if(!Access.Can(User,Access.SalesPrices)||order.Status!="NEW")return Forbid();
            var items=await db.SalesOrderDetails.AsNoTracking().Where(l=>l.SalesOrderId==id).OrderBy(l=>l.SalesOrderDetailId).ToArrayAsync(ct);
            var terms=await Policy(id,DraftVersion.For(order,items),ct);
            if(terms.Discounts.Length==0||snapshot!=terms.Signature)return Conflict();
        }
        else if(kind=="REDUCE")
        {
            if(order.Status is not ("APPROVED" or "PREPARING")||!quantity.HasValue||!InputNumbers.IsWhole(quantity.Value)||quantity<1||
                !await db.Set<SalesLineProgress>().AnyAsync(l=>l.SalesOrderId==id&&l.SalesOrderDetailId==line&&l.Quantity-l.Exported-l.Cancelled>=quantity,ct)
                ||await Decisions(id).AnyAsync(d=>d.Kind=="REDUCE"&&d.LineId==line&&d.Accepted==null,ct))return Conflict("Đã có đề nghị hoặc vượt phần còn chờ.");
        }
        else if(kind=="ADDRESS")
        {
            if(string.IsNullOrWhiteSpace(address)||address.Trim().Length>200)return BadRequest();
            old=await (from d in ChangeableTrips() join e in db.ExportReceipts on d.ExportId equals e.ExportId
                where d.DeliveryId==delivery&&e.SalesOrderId==id select d.DeliveryAddress).SingleOrDefaultAsync(ct);
            if(old==null||old==address.Trim()||await Decisions(id).AnyAsync(d=>d.Kind=="ADDRESS"&&d.DeliveryId==delivery&&d.Accepted==null,ct))
                return Conflict("Chuyến đã chốt hoặc đang có địa chỉ chờ xác nhận.");
        }
        else return BadRequest();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.SalesDecisions(SalesOrderId,Kind,LineId,Quantity,DeliveryId,OldAddress,NewAddress,Snapshot,Reason,RequestedBy)
            VALUES({id},{kind},{(kind=="REDUCE"?line:null)},{(kind=="REDUCE"?quantity:null)},{(kind=="ADDRESS"?delivery:null)},
                {old},{(kind=="ADDRESS"?address!.Trim():null)},{(kind=="PRICE"?snapshot:null)},{reason.Trim()},{CurrentUserId})
            """,ct);
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Details),new{id});
    }

    [HttpPost]
    public async Task<IActionResult> Decide(int id,int change,string result,CancellationToken ct)
    {
        if(result is not ("accept" or "refuse"))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var order=await LockOrderAsync(id,ct);
        if(order==null||!Access.CanAccess(User,order.WarehouseId))return Forbid();
        var d=await Decisions(id).SingleOrDefaultAsync(c=>c.DecisionId==change&&c.Accepted==null,ct);
        if(d==null||d.Kind=="PRICE")return Conflict();
        if(!Access.Can(User,d.Kind=="ADDRESS"?Access.Deliver:Access.ApproveSales)||d.RequestedBy==CurrentUserId)return Forbid();
        bool yes=result=="accept";
        if(yes&&d.Kind=="ADDRESS")
        {
            if(await ChangeableTrips().Where(t=>t.DeliveryId==d.DeliveryId&&t.DeliveryAddress==d.OldAddress)
                .ExecuteUpdateAsync(s=>s.SetProperty(t=>t.DeliveryAddress,d.NewAddress!),ct)!=1)return Conflict("Chuyến đã thay đổi.");
        }
        if(yes&&d.Kind=="REDUCE")
        {
            if(order.Status is not ("APPROVED" or "PREPARING")||await db.ExportReceipts.AnyAsync(e=>e.SalesOrderId==id&&(e.Status=="NEW"||e.Status=="APPROVED"),ct))
                return Conflict("Điều chỉnh hoặc chốt phiếu xuất đang mở trước khi giảm đơn.");
            var p=await db.Set<SalesLineProgress>().SingleAsync(l=>l.SalesOrderDetailId==d.LineId&&l.SalesOrderId==id,ct);
            if(p.Quantity-p.Exported-p.Cancelled<d.Quantity)return Conflict();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.SalesReservations SET Held=CASE WHEN Held>{d.Quantity} THEN Held-{d.Quantity} ELSE 0 END,
                Cancelled=Cancelled+{d.Quantity},ReleasedAt=SYSUTCDATETIME(),ReleasedByUserId={CurrentUserId},ReleaseReason={d.Reason[..Math.Min(250,d.Reason.Length)]}
                WHERE SalesOrderDetailId={d.LineId}
                """,ct);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.SalesDecisions SET Accepted={yes},DecidedBy={CurrentUserId},DecidedAt=SYSUTCDATETIME() WHERE DecisionId={change}",ct);
        if(yes&&d.Kind=="REDUCE"&&!await db.Set<SalesLineProgress>().AnyAsync(l=>l.SalesOrderId==id&&l.Quantity>l.Exported+l.Cancelled,ct))
        {order.Status="CANCELLED";await db.SaveChangesAsync(ct);}
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Details),new{id});
    }
}
