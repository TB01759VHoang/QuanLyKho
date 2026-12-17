using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;
using QuanLyKho.Models;
using System.Data;
using System.Security.Claims;

namespace QuanLyKho.Controllers;

public sealed record ExchangeLine(int Id,string Product,decimal Quantity,decimal Planned);
public sealed record ExchangeEvent(string Product,decimal Quantity,string Reason,DateOnly? Due,int? ExportId,int LineId,int EntryId,string? ExportCode,string? ExportStatus);
public sealed record BackToDock(int DeliveryId,int AdjustmentId,Guid PostKey,long? PostingId);

public sealed partial class ReturnsController
{
    private Task<bool> ExchangesReady(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.ExchangeOrders') IS NOT NULL").AnyAsync(ct);

    private IQueryable<ExchangeLine> Exchanges(string kind,int id)=>kind=="customer"?db.Database.SqlQuery<ExchangeLine>($"""
        SELECT d.ReturnDetailId Id,CONCAT(p.ProductCode,N' · ',p.ProductName,N' · ',b.LocationCode) Product,d.Quantity,ISNULL((
           SELECT SUM(x.Quantity) FROM dbo.ExchangeOrders x JOIN dbo.ExportReceipts e ON e.ExportId=x.ExportId
           WHERE x.ReturnDetailId=d.ReturnDetailId AND e.Status<>'CANCELLED'),0) Planned
        FROM dbo.ReturnDetails d JOIN dbo.Products p ON p.ProductId=d.ProductId JOIN dbo.WarehouseLocations b ON b.LocationId=d.LocationId
        JOIN dbo.StockPostings s ON s.SalesReturnId=d.SalesReturnId WHERE d.SalesReturnId={id}
        """):db.Database.SqlQuery<ExchangeLine>($"""
        SELECT d.PurchaseReturnDetailId Id,CONCAT(p.ProductCode,N' · ',p.ProductName,N' · ',b.LocationCode) Product,d.Quantity,ISNULL((
           SELECT SUM(x.Quantity) FROM dbo.SupplierExchanges x WHERE x.PurchaseReturnDetailId=d.PurchaseReturnDetailId),0) Planned
        FROM dbo.PurchaseReturnDetails d JOIN dbo.Products p ON p.ProductId=d.ProductId JOIN dbo.WarehouseLocations b ON b.LocationId=d.LocationId
        JOIN dbo.StockPostings s ON s.PurchaseReturnId=d.PurchaseReturnId WHERE d.PurchaseReturnId={id}
        """);

    private async Task Progress(string kind,int id,int wh,CancellationToken ct)
    {
        if(!await ExchangesReady(ct))return;
        if(await FollowReady(ct))ViewData["Follow"]=await Follow(kind,id,ct);
        ViewData["ExchangeLines"]=await Exchanges(kind,id).ToArrayAsync(ct);
        ViewData["ExchangeLog"]=kind=="customer"?
            await db.Database.SqlQuery<ExchangeEvent>($"""
            SELECT p.ProductName Product,x.Quantity,x.Reason,CAST(NULL AS date) Due,x.ExportId,x.ReturnDetailId LineId,x.ExportId EntryId,
              h.ExportCode,CASE WHEN s.PostingId IS NOT NULL THEN 'POSTED' ELSE h.Status END ExportStatus FROM dbo.ExchangeOrders x
            JOIN dbo.ExportReceipts h ON h.ExportId=x.ExportId LEFT JOIN dbo.StockPostings s ON s.ExportId=x.ExportId
            JOIN dbo.ReturnDetails l ON l.ReturnDetailId=x.ReturnDetailId JOIN dbo.Products p ON p.ProductId=l.ProductId WHERE l.SalesReturnId={id}
            """).ToArrayAsync(ct):
            await db.Database.SqlQuery<ExchangeEvent>($"""
            SELECT p.ProductName Product,x.Quantity,x.Confirmation Reason,x.Due,CAST(NULL AS int) ExportId,x.PurchaseReturnDetailId LineId,x.EntryId,
              CAST(NULL AS varchar(100)) ExportCode,CAST(NULL AS varchar(20)) ExportStatus FROM dbo.SupplierExchanges x
            JOIN dbo.PurchaseReturnDetails l ON l.PurchaseReturnDetailId=x.PurchaseReturnDetailId JOIN dbo.Products p ON p.ProductId=l.ProductId WHERE l.PurchaseReturnId={id}
            """).ToArrayAsync(ct);
        if(ViewData["Follow"]==null)ViewData["ExchangeBins"]=await db.WarehouseLocations.AsNoTracking().Where(b=>b.WarehouseId==wh&&b.IsActive&&!b.IsQuarantine).ToArrayAsync(ct);
    }

    [HttpPost]
    public async Task<IActionResult> Exchange(string kind,int id,int line,decimal quantity,string? reason,int? bin,DateOnly? due,CancellationToken ct,decimal? expected=null)
    {
        if(!ValidKind(kind)||!ModelState.IsValid||!InputNumbers.IsWhole(quantity)||quantity<1||string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>250)return BadRequest();
        if(!Access.Can(User,kind=="customer"?Access.Export:Access.PurchaseWrite)||!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var actor)
            ||!int.TryParse(User.FindFirstValue(Access.EmployeeClaim),out var employee))return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        int? wh=await ReturnWarehouseAsync(kind,id,ct);
        if(wh==null||!Access.CanAccess(User,wh.Value))return Forbid();
        var origin=await Exchanges(kind,id).SingleOrDefaultAsync(l=>l.Id==line,ct);
        if(origin==null)return Conflict("Vượt số đã trả chưa xử lý.");
        if(await FollowReady(ct))
        {
            var current=await WorkLines(kind).SingleAsync(r=>r.DocumentId==id&&r.LineId==line,ct);
            if(quantity>current.Remaining||(expected.HasValue&&expected!=current.Remaining))
                return Conflict("Số lượng đã thay đổi. Tải lại phiếu để kiểm tra phần còn được đổi.");
        }
        else if(origin.Planned+quantity>origin.Quantity)return Conflict("Vượt số đã trả chưa xử lý.");
        if(kind=="supplier")
        {
            if(!due.HasValue||due<WarehouseTime.Today)return BadRequest();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.SupplierExchanges(PurchaseReturnDetailId,Actor,Quantity,Due,Confirmation) VALUES({line},{actor},{quantity},{due},{reason.Trim()})
                """,ct);
            await tx.CommitAsync(ct);
            return RedirectToAction(nameof(Details),new{kind,id});
        }
        var product=await db.ReturnDetails.Where(l=>l.ReturnDetailId==line).Select(l=>l.ProductId).SingleAsync(ct);
        if(!bin.HasValue||!await db.Stock.AnyAsync(s=>s.WarehouseId==wh&&s.LocationId==bin&&s.ProductId==product&&s.Quantity>=quantity,ct)||
            !await db.WarehouseLocations.AnyAsync(b=>b.LocationId==bin&&b.IsActive&&!b.IsQuarantine,ct)||
            !await db.Database.SqlQuery<decimal>($"SELECT Available AS Value FROM dbo.SalesAvailability WHERE WarehouseId={wh} AND ProductId={product}").AnyAsync(q=>q>=quantity,ct))
            return Conflict("Ô này không đủ hàng khả dụng.");
        var export=new ExportReceipt{ExportCode=await new CodeGenerator(db).NextAsync("OUT",ct),
            CustomerId=await db.SalesReturns.Where(r=>r.SalesReturnId==id).Select(r=>r.CustomerId).SingleAsync(ct),
            WarehouseId=wh.Value,CreatedBy=employee,ExportDate=DateTime.UtcNow};
        db.ExportReceipts.Add(export);await db.SaveChangesAsync(ct);
        db.ExportDetails.Add(new(){ExportId=export.ExportId,WarehouseId=wh.Value,LocationId=bin.Value,ProductId=product,Quantity=quantity});
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.ExchangeOrders(ExportId,ReturnDetailId,Quantity,Actor,Reason) VALUES({export.ExportId},{line},{quantity},{actor},{reason.Trim()})",ct);
        await tx.CommitAsync(ct);
        return RedirectToAction("Details","Exports",new{id=export.ExportId});
    }
}

public sealed partial class DeliveriesController
{
    [HttpPost,Authorize(Policy=Access.PostReturn)]
    public async Task<IActionResult> Back(int id,int bin,string? reason,[FromServices] StockPostingService posting,CancellationToken ct)
    {
        if(!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out int actor)||!int.TryParse(User.FindFirstValue(Access.EmployeeClaim),out int employee))return Forbid();
        var trip=await db.Deliveries.AsNoTracking().SingleOrDefaultAsync(d=>d.DeliveryId==id,ct);
        if(trip==null)return NotFound();
        var wh=await db.ExportReceipts.Where(e=>e.ExportId==trip.ExportId).Select(e=>e.WarehouseId).SingleAsync(ct);
        if(!Access.CanAccess(User,wh))return Forbid();
        await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct))
        {
            var current=await db.Deliveries.FromSqlInterpolated($"SELECT * FROM dbo.Deliveries WITH (UPDLOCK,HOLDLOCK) WHERE DeliveryId={id}").AsNoTracking().SingleAsync(ct);
            if(current.DeliveryStatus!="FAILED")return Conflict();
            if(!await db.Database.SqlQuery<int>($"SELECT DeliveryId AS Value FROM dbo.FailedReturns WHERE DeliveryId={id}").AnyAsync(ct))
            {
                if(string.IsNullOrWhiteSpace(reason)||reason.Length>180||!await db.WarehouseLocations.AnyAsync(b=>b.LocationId==bin&&b.WarehouseId==wh&&b.IsActive&&b.IsQuarantine,ct))
                    return BadRequest("Chọn ô cách ly và ghi căn cứ hàng quay về.");
                var doc=new StockAdjustment{AdjustmentCode=await new CodeGenerator(db).NextAsync("ADJ",ct),WarehouseId=wh,CreatedBy=employee,
                    CreatedAt=DateTime.UtcNow,Reason=$"Hoàn giao thất bại #{id} · {reason.Trim()}"};
                var goods=await (from d in db.DeliveryDetails join l in db.ExportDetails on d.ExportDetailId equals l.ExportDetailId
                    where d.DeliveryId==id group d by l.ProductId into g select new{Product=g.Key,Quantity=g.Sum(x=>x.Quantity)}).ToArrayAsync(ct);
                if(goods.Length==0)return Conflict();
                db.StockAdjustments.Add(doc);await db.SaveChangesAsync(ct);
                db.StockAdjustmentDetails.AddRange(goods.Select(g=>new StockAdjustmentDetail{AdjustmentId=doc.AdjustmentId,ProductId=g.Product,
                    LocationId=bin,WarehouseId=wh,QuantityChange=g.Quantity}));
                await db.SaveChangesAsync(ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.FailedReturns(DeliveryId,AdjustmentId,Actor) VALUES({id},{doc.AdjustmentId},{actor})",ct);
                await DispatchLog.Delivery(db,id,wh,actor,"BACK","Đang nhận lại hàng giao thất bại",null,ct);
            }
            await tx.CommitAsync(ct);
        }
        var back=await DeliveryRecovery.Returns(db,trip.ExportId).SingleAsync(x=>x.DeliveryId==id,ct);
        if(back.PostingId==null)
        {
            try{await posting.PostAsync("ADJUST",back.AdjustmentId,employee,back.PostKey,ct);}
            catch(SqlException e)when(StockPostingService.IsUserConflict(e.Number)){return Conflict(StockPostingService.MessageFor(e));}
        }
        return RedirectToAction("Details","Exports",new{id=trip.ExportId});
    }
}

public static class DeliveryRecovery
{
    public static Task<bool> Ready(WarehouseDbContext db,CancellationToken ct)=>db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.FailedReturns') IS NOT NULL").AnyAsync(ct);
    public static IQueryable<BackToDock> Returns(WarehouseDbContext db,int export)=>db.Database.SqlQuery<BackToDock>($"""
        SELECT f.DeliveryId,f.AdjustmentId,f.PostKey,s.PostingId FROM dbo.FailedReturns f
        JOIN dbo.Deliveries d ON d.DeliveryId=f.DeliveryId LEFT JOIN dbo.StockPostings s ON s.AdjustmentId=f.AdjustmentId WHERE d.ExportId={export}
        """);
}
