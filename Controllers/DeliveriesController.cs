using System.Data;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.SalesRead)]
[Authorize(Policy = Access.Deliver)]
public sealed partial class DeliveriesController(WarehouseDbContext db) : Controller
{
    private int Actor => int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);

    private async Task LoadSource(DeliveryForm form, Delivery? trip, CancellationToken ct)
    {
        form.Source = await db.Database.SqlQuery<DeliverySource>($"""
            SELECT e.ExportCode, e.SalesOrderId, o.OrderCode, c.CustomerName Customer,
                   w.WarehouseName Warehouse, w.Address WarehouseAddress, a.Address CustomerAddress,
                   p.ContactName, COALESCE(NULLIF(p.Phone,''),c.Phone) Phone
            FROM dbo.ExportReceipts e JOIN dbo.Customers c ON c.CustomerId=e.CustomerId
            JOIN dbo.Warehouses w ON w.WarehouseId=e.WarehouseId
            LEFT JOIN dbo.SalesOrders o ON o.SalesOrderId=e.SalesOrderId
            OUTER APPLY (SELECT TOP 1 Address FROM dbo.CustomerAddresses WHERE CustomerId=c.CustomerId
                         ORDER BY IsDefault DESC, CustomerAddressId) a
            OUTER APPLY (SELECT TOP 1 ContactName, Phone FROM dbo.CustomerContacts WHERE CustomerId=c.CustomerId
                         ORDER BY CustomerContactId) p WHERE e.ExportId={form.ExportId}
            """).SingleAsync(ct);
        form.DeliveryId = trip?.DeliveryId;
        form.Confirmed = trip?.DeliveryStatus == "WAITING";
        int current = trip?.DeliveryId ?? 0;
        form.Sequence = 1 + await db.Deliveries.CountAsync(t => t.ExportId == form.ExportId && (current == 0 || t.DeliveryId < current), ct);
        form.SourceLines = await ExportsController.GetLinesAsync(db,form.ExportId,ct,current);
    }

    [HttpGet]
    public async Task<IActionResult> Create(int exportId, int? id, CancellationToken ct)
    {
        var receipt = await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ExportId == exportId, ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User, receipt.WarehouseId)) return Forbid();
        if (receipt.Status != "COMPLETED") return Conflict();
        Delivery? trip = null;
        if (id.HasValue)
        {
            trip = await db.Deliveries.AsNoTracking().SingleOrDefaultAsync(t=>t.DeliveryId==id && t.ExportId==exportId,ct);
            if (trip is null) return NotFound();
            if (trip.DeliveryStatus is not ("DRAFT" or "WAITING")) return Conflict("Đợt đã bàn giao hoặc đã hủy.");
        }
        var form = new DeliveryForm { ExportId=exportId, SubmissionId=Guid.NewGuid() };
        await LoadSource(form,trip,ct);
        if (trip is null)
        {
            form.Recipient = form.Source.ContactName ?? form.Source.Customer;
            form.Phone = form.Source.Phone;
            form.Address = form.Source.CustomerAddress;
            form.Lines = form.SourceLines.Select(l=>new DeliveryLineInput { ExportDetailId=l.Id, Quantity=l.Remaining }).ToList();
        }
        else
        {
            form.Code = trip.DeliveryCode;
            form.Revision = Convert.ToHexString(trip.Revision);
            form.Method = trip.DeliveryMethod == "LEGACY" ? "INTERNAL" : trip.DeliveryMethod;
            form.Address = trip.DeliveryMethod == "PICKUP" ? form.Source.CustomerAddress : trip.DeliveryAddress;
            form.Recipient = trip.Recipient ?? form.Source.ContactName ?? form.Source.Customer;
            form.Phone = trip.RecipientPhone ?? form.Source.Phone;
            form.Note = trip.DeliveryNote;
            form.Carrier = trip.Carrier;
            form.Planned = trip.PlannedUtc.HasValue ? WarehouseTime.Local(trip.PlannedUtc.Value) : null;
            form.Lines = trip.SavedLines is not null
                ? JsonSerializer.Deserialize<List<DeliveryLineInput>>(trip.SavedLines) ?? []
                : await db.DeliveryDetails.Where(l=>l.DeliveryId==id)
                    .Select(l=>new DeliveryLineInput{ExportDetailId=l.ExportDetailId,Quantity=l.Quantity}).ToListAsync(ct);
            Normalize(form);
        }
        return View(form);
    }

    private void ValidateTrip(DeliveryForm form, bool draft)
    {
        if (form.Method is not ("INTERNAL" or "CARRIER" or "PICKUP"))
            ModelState.AddModelError(nameof(form.Method),"Chọn hình thức giao nhận.");
        if (!draft)
        {
            if (string.IsNullOrWhiteSpace(form.Recipient)) ModelState.AddModelError(nameof(form.Recipient),"Nhập người nhận.");
            if (string.IsNullOrWhiteSpace(form.Phone) || !System.Text.RegularExpressions.Regex.IsMatch(form.Phone.Trim(),@"^\+?[0-9][0-9 .()-]*$")
                || form.Phone.Count(char.IsAsciiDigit) is < 8 or > 15)
                ModelState.AddModelError(nameof(form.Phone),"Số liên hệ cần có từ 8 đến 15 chữ số.");
            if (form.Method != "PICKUP" && string.IsNullOrWhiteSpace(form.Address))
                ModelState.AddModelError(nameof(form.Address),"Nhập địa chỉ giao hàng.");
            if (form.Method == "CARRIER" && string.IsNullOrWhiteSpace(form.Carrier))
                ModelState.AddModelError(nameof(form.Carrier),"Nhập đơn vị vận chuyển.");
            if (form.Planned is null || form.Planned <= WarehouseTime.Local(DateTime.UtcNow))
                ModelState.AddModelError(nameof(form.Planned),"Chọn giờ giao nhận sắp tới theo giờ Việt Nam.");
        }
        if (form.Planned is { Year: < 1900 }) ModelState.AddModelError(nameof(form.Planned),"Ngày không hợp lệ.");
        var sources = form.SourceLines.ToDictionary(l=>l.Id);
        if (form.Lines.Count > 50 || form.Lines.Select(l=>l.ExportDetailId).Distinct().Count()!=form.Lines.Count ||
            form.Lines.Any(l=>!sources.ContainsKey(l.ExportDetailId)))
            ModelState.AddModelError("","Các dòng hàng phải thuộc phiếu xuất và không trùng nhau.");
        else
        {
            foreach (var l in form.Lines)
            {
                var s = sources[l.ExportDetailId];
                if (!InputNumbers.IsWhole(l.Quantity) || l.Quantity<0 || l.Quantity>s.Remaining)
                    ModelState.AddModelError("",$"{s.Product} còn phân được {s.Remaining:0.##} {s.Unit}. Kiểm tra số giao.");
            }
            if (!draft && !form.Lines.Any(l=>l.Quantity>0))
                ModelState.AddModelError("","Chọn ít nhất một dòng có số giao lớn hơn 0.");
        }
    }

    private Task<Delivery?> LockTrip(int id, CancellationToken ct) =>
        db.Deliveries.FromSqlInterpolated($"SELECT * FROM dbo.Deliveries WITH(UPDLOCK,HOLDLOCK) WHERE DeliveryId={id}").SingleOrDefaultAsync(ct);

    private Task Log(int id, string action, string detail, CancellationToken ct) =>
        db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({Actor},{action},'Deliveries',{id.ToString()},{detail},SYSUTCDATETIME())
            """,ct);

    [HttpPost]
    public async Task<IActionResult> Create(int exportId, int? id, DeliveryForm form, string? intent, CancellationToken ct)
    {
        bool draft = intent=="draft";
        if (intent is not ("draft" or "confirm") || form.SubmissionId==Guid.Empty) return BadRequest("Hãy mở lại màn hình lập đợt giao.");
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var receipt=await db.ExportReceipts.FromSqlInterpolated($"SELECT * FROM dbo.ExportReceipts WITH(UPDLOCK,HOLDLOCK) WHERE ExportId={exportId}")
            .AsNoTracking().SingleOrDefaultAsync(ct);
        if (receipt is null) return NotFound();
        if (!Access.CanAccess(User,receipt.WarehouseId)) return Forbid();
        if (receipt.Status!="COMPLETED") return Conflict();
        Delivery? trip = null;
        if (id.HasValue)
        {
            trip = await LockTrip(id.Value,ct);
            if (trip is null || trip.ExportId!=exportId) return NotFound();
            if (trip.DeliveryStatus is not ("DRAFT" or "WAITING") || (draft && trip.DeliveryStatus=="WAITING") ||
                form.Revision!=Convert.ToHexString(trip.Revision)) return Conflict("Đợt giao đã thay đổi. Hãy mở lại phiếu xuất.");
            if (await ActiveDriver(id.Value,ct)) return Conflict("Thu hồi phân công tài xế trước khi sửa.");
        }
        else if (await db.Deliveries.AnyAsync(t=>t.SubmissionId==form.SubmissionId && t.ExportId==exportId,ct))
            return RedirectToAction("Details","Exports",new{id=exportId});

        form.ExportId=exportId;
        await LoadSource(form,trip,ct);
        ValidateTrip(form,draft);
        if (!ModelState.IsValid)
        {
            await tx.RollbackAsync(ct);
            Normalize(form);
            return View(form);
        }
        try
        {
            if (trip is null)
            {
                trip=new Delivery {ExportId=exportId,DeliveryCode=form.Code,SubmissionId=form.SubmissionId};
                db.Deliveries.Add(trip);
            }
            else
            {
                // Advance rowversion even if only the quantities changed.
                db.Entry(trip).Property(t=>t.DeliveryStatus).IsModified=true;
                if (form.Confirmed)
                    await db.DeliveryDetails.Where(l=>l.DeliveryId==trip.DeliveryId).ExecuteDeleteAsync(ct);
            }
            trip.DeliveryAddress=form.Method=="PICKUP" ? form.Source.WarehouseAddress ?? form.Source.Warehouse : form.Address?.Trim() ?? "";
            trip.DeliveryMethod=form.Method;
            trip.Recipient=form.Recipient?.Trim();
            trip.RecipientPhone=form.Phone?.Trim();
            trip.DeliveryNote=form.Note?.Trim();
            trip.Carrier=form.Method=="CARRIER" ? form.Carrier?.Trim() : null;
            trip.PlannedUtc=form.Planned?.AddHours(-7);
            trip.DeliveryStatus=draft ? "DRAFT" : "WAITING";
            trip.SavedLines=draft ? JsonSerializer.Serialize(form.Lines) : null;
            await db.SaveChangesAsync(ct);
            if (!draft)
            {
                db.DeliveryDetails.AddRange(form.Lines.Where(l=>l.Quantity>0).Select(l=>new DeliveryDetail
                {
                    DeliveryId=trip.DeliveryId,ExportId=exportId,ExportDetailId=l.ExportDetailId,Quantity=l.Quantity
                }));
                await db.SaveChangesAsync(ct);
            }
            await Log(trip.DeliveryId,form.Confirmed?"EDIT_TRIP":trip.DeliveryStatus,
                draft?"Lưu nháp, chưa phân hàng.":form.Confirmed?"Cập nhật trước bàn giao.":"Xác nhận phân hàng, chờ bàn giao.",ct);
            await tx.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error) || error.InnerException is Microsoft.Data.SqlClient.SqlException { Number: 51204 or 51205 or 1205 })
        {
            await tx.RollbackAsync(ct);
            return Conflict("Số lượng hoặc đợt giao vừa thay đổi. Hãy mở lại phiếu xuất.");
        }
        TempData["Success"]=draft?"Đã lưu nháp. Chưa giữ số lượng giao.":"Đã phân hàng. Xác nhận khi thực sự bàn giao.";
        return RedirectToAction("Details","Exports",new{id=exportId});
    }

    private Task<bool> ActiveDriver(int id,CancellationToken ct) =>
        db.Database.SqlQuery<int>($"""
            SELECT a.AssignmentId AS Value FROM dbo.DriverTrips a JOIN dbo.TripDrivers t ON t.UserId=a.DriverId
            WHERE a.DeliveryId={id} AND a.EndedAt IS NULL AND a.ExpiresAt>SYSUTCDATETIME()
            """).AnyAsync(ct);

    [HttpPost]
    public async Task<IActionResult> Cancel(int id, string revision, string reason, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length>250) return BadRequest("Nhập lý do hủy đợt giao.");
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        var trip=await LockTrip(id,ct);
        if (trip is null) return NotFound();
        var wh=await db.ExportReceipts.Where(e=>e.ExportId==trip.ExportId).Select(e=>e.WarehouseId).SingleAsync(ct);
        if (!Access.CanAccess(User,wh)) return Forbid();
        if (trip.DeliveryStatus is not ("DRAFT" or "WAITING") || revision!=Convert.ToHexString(trip.Revision))
            return Conflict("Đợt đã bàn giao, đã hủy hoặc đã thay đổi.");
        var lines=await db.DeliveryDetails.Where(l=>l.DeliveryId==id).ToListAsync(ct);
        trip.SavedLines ??= JsonSerializer.Serialize(lines.Select(l=>new DeliveryLineInput{ExportDetailId=l.ExportDetailId,Quantity=l.Quantity}));
        db.DeliveryDetails.RemoveRange(lines);
        trip.DeliveryStatus="CANCELLED";
        await db.SaveChangesAsync(ct);
        await Log(id,"CANCELLED",reason.Trim(),ct);
        await tx.CommitAsync(ct);
        TempData["Success"]="Đã hủy đợt giao và giải phóng phần phân giao. Tồn kho giữ nguyên.";
        return RedirectToAction("Details","Exports",new{id=trip.ExportId});
    }

    [HttpPost]
    public async Task<IActionResult> Status(int id, string status, CancellationToken ct, string? reason = null, DateOnly? retryOn = null, string? revision = null)
    {
        if (!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out int actor)) return Forbid();
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        var delivery = await db.Deliveries.FromSqlInterpolated($"SELECT * FROM dbo.Deliveries WITH(UPDLOCK,HOLDLOCK) WHERE DeliveryId={id}").AsNoTracking().SingleOrDefaultAsync(ct);
        if (delivery is null) return NotFound();
        int warehouseId = await db.ExportReceipts.Where(row => row.ExportId == delivery.ExportId).Select(row => row.WarehouseId).SingleAsync(ct);
        if (!Access.CanAccess(User, warehouseId)) return Forbid();
        if(delivery.DeliveryStatus=="FAILED"&&await DeliveryRecovery.Ready(db,ct)&&await DeliveryRecovery.Returns(db,delivery.ExportId).AnyAsync(r=>r.DeliveryId==id,ct))
            return Conflict("Hàng đã chuyển sang nhận lại, không giao tiếp chuyến này.");
        if (delivery.DeliveryMethod!="LEGACY" && revision!=Convert.ToHexString(delivery.Revision))
            return Conflict("Đợt giao đã thay đổi. Mở lại phiếu xuất trước khi bàn giao.");
        bool allowed = delivery.DeliveryMethod=="PICKUP"
            ? delivery.DeliveryStatus is "WAITING" or "FAILED" && status=="DELIVERED"
            : (delivery.DeliveryStatus, status) is ("WAITING", "SHIPPING") or ("SHIPPING", "DELIVERED")
                or ("SHIPPING", "FAILED") or ("FAILED", "SHIPPING");
        if (!allowed) return Conflict();
        if(status=="SHIPPING" && delivery.DeliveryMethod=="INTERNAL" && !await ActiveDriver(id,ct))
        {
            TempData["Error"]="Phân tài xế còn hiệu lực trước khi bàn giao.";
            return RedirectToAction("Details","Exports",new{id=delivery.ExportId});
        }
        if(status=="DELIVERED"&&(string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>400))
            return BadRequest("Ghi tên người nhận hoặc số biên bản trước khi xác nhận đã giao.");
        if (status == "FAILED" && (!ModelState.IsValid || string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 400 || retryOn < WarehouseTime.Today))
        {
            TempData["Error"]="Ghi lý do giao thất bại tối đa 400 ký tự và chọn ngày hẹn không trước hôm nay.";
            return RedirectToAction("Details", "Exports", new { id = delivery.ExportId });
        }
        DateTime? nextPlan=status=="FAILED" ? retryOn.HasValue ? WarehouseTime.StartUtc(retryOn.Value) : null : delivery.PlannedUtc;
        int affected=await db.Deliveries.Where(row => row.DeliveryId == id && row.DeliveryStatus == delivery.DeliveryStatus)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.DeliveryStatus, status)
                .SetProperty(row => row.PlannedUtc, nextPlan)
                .SetProperty(row => row.DeliveryDate, status == "DELIVERED" ? WarehouseTime.Today : (DateOnly?)null), ct);
        if(affected!=1) return Conflict("Trạng thái giao đã đổi. Hãy mở lại phiếu xuất.");
        string detail=status=="DELIVERED"?reason!.Trim():status=="FAILED"?reason!.Trim()+(retryOn.HasValue?$" · Hẹn giao lại {retryOn:dd/MM/yyyy}":""):"Đã bàn giao để vận chuyển";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({actor},{status},'Deliveries',{id.ToString()},{detail},SYSUTCDATETIME())
            """,ct);
        await DispatchLog.Delivery(db,id,warehouseId,actor,status,status=="SHIPPING"?"Đã chuyển đi giao":detail,status=="FAILED"?retryOn:null,ct);
        await transaction.CommitAsync(ct);
        return RedirectToAction("Details", "Exports", new { id = delivery.ExportId });
    }

    private void Normalize(DeliveryForm form)
    {
        var attempted = form.Lines.ToLookup(line => line.ExportDetailId);
        form.Lines = form.SourceLines.Select(line => attempted[line.Id].FirstOrDefault()
            ?? new DeliveryLineInput { ExportDetailId = line.Id }).ToList();
        for (int i=0;i<form.Lines.Count;i++)
        {
            if(form.SourceLines[i].Remaining==0 && form.Lines[i].Quantity!=0)
            {
                form.Lines[i].Quantity=0;
                ViewData["Released"]=true;
            }
        }
        foreach (var key in ModelState.Keys.Where(key => key.StartsWith("Lines[", StringComparison.Ordinal)).ToArray())
        {
            if (ModelState[key]!.Errors.Count!=0)
                ModelState.AddModelError("","Nhập số giao là số nguyên không âm trên từng dòng.");
            ModelState.Remove(key);
        }
    }
}
