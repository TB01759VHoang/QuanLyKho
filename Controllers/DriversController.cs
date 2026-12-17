using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record NamedDriver(int UserId,string UserName);
public sealed record DispatchAssignment(int AssignmentId,int DeliveryId,string UserName,int Parcels,DateTime ExpiresAt);
public sealed record DriverStop(int AssignmentId,string DeliveryCode,string DeliveryAddress,string? Phone,int Parcels,DateTime ExpiresAt,string? Recipient,DateTime? PlannedUtc,string? DeliveryNote);

[Authorize,ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class DriversController(WarehouseDbContext db):Controller
{
    private int Actor=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    internal static Task<bool> Ready(WarehouseDbContext db,CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.DriverTrips') IS NOT NULL").AnyAsync(ct);

    [HttpGet,Authorize(Policy=Access.Drive)]
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        if(!await Ready(db,ct))return NotFound();
        return View(await Stops(db,Actor,ct));
    }

    internal static Task<DriverStop[]> Stops(WarehouseDbContext db,int actor,CancellationToken ct)=>
        db.Database.SqlQuery<DriverStop>($"""
            SELECT a.AssignmentId,d.DeliveryCode,d.DeliveryAddress,COALESCE(d.RecipientPhone,c.Phone) Phone,a.Parcels,a.ExpiresAt,
                   d.Recipient,d.PlannedUtc,d.DeliveryNote
            FROM dbo.DriverTrips a JOIN dbo.Deliveries d ON d.DeliveryId=a.DeliveryId
            JOIN dbo.ExportReceipts e ON e.ExportId=d.ExportId JOIN dbo.Customers c ON c.CustomerId=e.CustomerId
            JOIN dbo.TripDrivers t ON t.UserId=a.DriverId
            WHERE a.DriverId={actor} AND a.EndedAt IS NULL AND a.ExpiresAt>SYSUTCDATETIME() AND d.DeliveryStatus='SHIPPING'
            ORDER BY a.ExpiresAt,a.AssignmentId
            """).ToArrayAsync(ct);

    internal static WorkChart TripChart(DriverStop[] stops,string? link=null)
    {
        var cutoff=DateTime.UtcNow.AddHours(2);
        var soon=stops.Count(d=>d.ExpiresAt<=cutoff);
        return new("driver-trips","Thời hạn xem chuyến",$"{stops.Sum(d=>(long)d.Parcels)} kiện trên các chuyến đang được giao cho bạn.",
            [new("Còn tối đa 2 giờ",soon,Tone:"warning"),new("Còn trên 2 giờ",stops.Length-soon,Tone:"info")],
            link,"Chuyến của tôi",true,"chuyến");
    }

    [HttpPost,Authorize(Policy=Access.Deliver),Authorize(Policy=Access.SalesRead)]
    public async Task<IActionResult> Assign(int id,int driver,int parcels,int hours,int? revoke,CancellationToken ct,string? revision=null)
    {
        if(!ModelState.IsValid||!await Ready(db,ct))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var trip=await db.Deliveries.FromSqlInterpolated($"SELECT * FROM dbo.Deliveries WITH(UPDLOCK,HOLDLOCK) WHERE DeliveryId={id}").AsNoTracking().SingleOrDefaultAsync(ct);
        if(trip==null)return NotFound();
        var export=await db.ExportReceipts.AsNoTracking().SingleAsync(e=>e.ExportId==trip.ExportId,ct);
        if(!Access.CanAccess(User,export.WarehouseId))return Forbid();
        if(trip.DeliveryStatus is not ("WAITING" or "FAILED" or "SHIPPING") || export.Status!="COMPLETED" ||
           trip.DeliveryMethod is "PICKUP" or "CARRIER")return Conflict();
        if(revoke is null && trip.DeliveryMethod!="LEGACY" && revision!=Convert.ToHexString(trip.Revision))
            return Conflict("Thông tin giao nhận đã đổi. Mở lại phiếu xuất trước khi phân tài xế.");
        if(trip.DeliveryStatus=="FAILED" && await DeliveryRecovery.Returns(db,trip.ExportId).AnyAsync(r=>r.DeliveryId==id,ct))
            return Conflict("Chuyến đã chuyển sang nhận lại tại kho.");
        if(revoke.HasValue)
        {
            if(await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DriverTrips SET EndedAt=SYSUTCDATETIME(),EndedBy={Actor},EndReason='REVOKED'
                WHERE AssignmentId={revoke} AND DeliveryId={id} AND EndedAt IS NULL
                """,ct)!=1)return Conflict();
        }
        else
        {
            if(parcels is <1 or >9999||hours is <1 or >48)return BadRequest();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DriverTrips SET EndedAt=SYSUTCDATETIME(),EndReason='EXPIRED'
                WHERE DeliveryId={id} AND EndedAt IS NULL AND ExpiresAt<=SYSUTCDATETIME()
                """,ct);
            int changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DriverTrips(DeliveryId,DriverId,AssignedBy,Parcels,ExpiresAt)
                SELECT {id},t.UserId,{Actor},{parcels},DATEADD(hour,{hours},SYSUTCDATETIME()) FROM dbo.TripDrivers t
                WHERE t.UserId={driver} AND t.UserId<>{Actor} AND NOT EXISTS(
                  SELECT 1 FROM dbo.DriverTrips WHERE DeliveryId={id} AND EndedAt IS NULL)
                """,ct);
            if(changed!=1)return Conflict("Kiểm tra tài xế và phân công hiện tại trước khi giao chuyến.");
        }
        await tx.CommitAsync(ct);
        return RedirectToAction("Details","Exports",new{id=trip.ExportId});
    }

    [HttpPost,Authorize(Policy=Access.Drive)]
    public async Task<IActionResult> Result(int id,string status,string reason,CancellationToken ct)
    {
        if(!ModelState.IsValid||status is not ("DELIVERED" or "FAILED")||string.IsNullOrWhiteSpace(reason)||reason.Length>400)return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(ct);
        int actor=Actor;
        var delivery=await db.Database.SqlQuery<int>($"""
            SELECT a.DeliveryId AS Value FROM dbo.DriverTrips a WHERE a.AssignmentId={id} AND a.DriverId={actor}
            """).SingleOrDefaultAsync(ct);
        if(delivery<=0)return NotFound();
        var trip=await db.Deliveries.FromSqlInterpolated($"SELECT * FROM dbo.Deliveries WITH(UPDLOCK,HOLDLOCK) WHERE DeliveryId={delivery}").AsNoTracking().SingleOrDefaultAsync(ct);
        if(trip?.DeliveryStatus!="SHIPPING")return NotFound();
        var day=status=="DELIVERED"?(DateOnly?)WarehouseTime.Today:null;
        int changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE d SET DeliveryStatus={status},DeliveryDate={day},
                PlannedUtc=CASE WHEN {status}='FAILED' THEN NULL ELSE d.PlannedUtc END FROM dbo.Deliveries d
            JOIN dbo.DriverTrips a ON a.DeliveryId=d.DeliveryId JOIN dbo.TripDrivers t ON t.UserId=a.DriverId
            WHERE d.DeliveryId={delivery} AND a.AssignmentId={id} AND a.DriverId={actor}
             AND a.EndedAt IS NULL AND a.ExpiresAt>SYSUTCDATETIME() AND d.DeliveryStatus='SHIPPING'
            """,ct);
        if(changed!=1)return NotFound();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({actor},{status},'Deliveries',{delivery.ToString()},{reason.Trim()},SYSUTCDATETIME())
            """,ct);
        var warehouse=await db.ExportReceipts.Where(e=>e.ExportId==trip.ExportId).Select(e=>e.WarehouseId).SingleAsync(ct);
        await DispatchLog.Delivery(db,delivery,warehouse,actor,status,reason.Trim(),null,ct);
        await tx.CommitAsync(ct);
        TempData["Success"]="Đã ghi nhận kết quả chuyến. Quyền xem điểm giao đã kết thúc.";
        return RedirectToAction(nameof(Index));
    }
}
