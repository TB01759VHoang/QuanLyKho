using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class DeliveriesController
{
    // Split only the delivery. Keep the posted export and all stock movements unchanged.
    [HttpPost]
    public async Task<IActionResult> AcceptPart(int id,ReceivedLine[] items,string? reason,string? receiver,DateOnly? retryOn,string? revision,CancellationToken ct)
    {
        if(!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out var actor))return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var d=await db.Deliveries.FromSqlInterpolated($"SELECT * FROM dbo.Deliveries WITH(UPDLOCK,HOLDLOCK) WHERE DeliveryId={id}").SingleOrDefaultAsync(ct);
        if(d==null)return NotFound();
        var export=await db.ExportReceipts.AsNoTracking().SingleAsync(x=>x.ExportId==d.ExportId,ct);
        if(!Access.CanAccess(User,export.WarehouseId))return Forbid();
        if(d.DeliveryMethod!="LEGACY" && revision!=Convert.ToHexString(d.Revision))return Conflict("Đợt giao đã thay đổi.");
        if((d.DeliveryMethod=="PICKUP" ? d.DeliveryStatus is not ("WAITING" or "FAILED") : d.DeliveryStatus!="SHIPPING")
            || export.Status!="COMPLETED" || (d.DeliveryStatus=="FAILED" && await DeliveryRecovery.Returns(db,d.ExportId).AnyAsync(r=>r.DeliveryId==id,ct)))return Conflict("Đợt đã thay đổi. Hãy mở lại phiếu xuất.");
        var lines=await db.DeliveryDetails.Where(l=>l.DeliveryId==id).ToArrayAsync(ct);
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(reason)||reason.Length>250||string.IsNullOrWhiteSpace(receiver)||receiver.Length>100
            ||retryOn<WarehouseTime.Today||items.Length!=lines.Length||items.Select(x=>x.DetailId).Distinct().Count()!=items.Length
            ||items.Any(i=>!i.Accepted.HasValue||i.Accepted<0||!InputNumbers.IsWhole(i.Accepted.Value)
                ||!lines.Any(l=>l.DeliveryDetailId==i.DetailId&&i.Accepted<=l.Quantity))
            ||items.All(x=>x.Accepted==0)||items.Sum(x=>x.Accepted)==lines.Sum(l=>l.Quantity))
        {
            TempData["Error"]="Nhập số khách nhận trên từng dòng, tên người nhận và lý do. Dùng giao đủ hoặc giao thất bại nếu nhận tất cả hoặc không nhận.";
            return RedirectToAction("Details","Exports",new{id=d.ExportId});
        }
        var child=new Delivery{DeliveryAddress=d.DeliveryAddress,DeliveryCode=await new CodeGenerator(db).NextAsync("DEL",ct),
            DeliveryMethod=d.DeliveryMethod,Recipient=d.Recipient,RecipientPhone=d.RecipientPhone,Carrier=d.Carrier,
            DeliveryNote=d.DeliveryNote,PlannedUtc=retryOn.HasValue?WarehouseTime.StartUtc(retryOn.Value):null,
            ExportId=d.ExportId,DeliveryStatus="FAILED"};
        db.Deliveries.Add(child);
        d.DeliveryDate=WarehouseTime.Today;d.DeliveryStatus="DELIVERED";
        List<DeliveryDetail> remaining=[];
        foreach(var l in lines)
        {
            decimal accepted=items.Single(i=>i.DetailId==l.DeliveryDetailId).Accepted!.Value;
            if(l.Quantity==accepted)continue;
            remaining.Add(new(){ExportId=l.ExportId,ExportDetailId=l.ExportDetailId,Quantity=l.Quantity-accepted});
            if(accepted==0)db.DeliveryDetails.Remove(l);else l.Quantity=accepted;
        }
        await db.SaveChangesAsync(ct);
        foreach(var item in remaining)item.DeliveryId=child.DeliveryId;
        db.DeliveryDetails.AddRange(remaining);
        await db.SaveChangesAsync(ct);
        string received=$"{receiver.Trim()} nhận một phần. Còn lại chuyển sang {child.DeliveryCode}. {reason.Trim()}";
        string failed=$"Còn lại từ {d.DeliveryCode}. {reason.Trim()}"+(retryOn==null?"":$" · Hẹn giao lại {retryOn:dd/MM/yyyy}");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({actor},'PARTIAL_DROP','Deliveries',{id.ToString()},{received},SYSUTCDATETIME()),
                  ({actor},'FAILED','Deliveries',{child.DeliveryId.ToString()},{failed},SYSUTCDATETIME())
            """,ct);
        await DispatchLog.Delivery(db,child.DeliveryId,export.WarehouseId,actor,"FAILED",failed,retryOn,ct);
        await tx.CommitAsync(ct);
        TempData["Success"]=$"Đã ghi phần khách nhận. Đợt {child.DeliveryCode} giữ phần chưa giao. Không phát sinh xuất kho mới.";
        return RedirectToAction("Details","Exports",new{id=d.ExportId});
    }
}
