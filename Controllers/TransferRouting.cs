using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;
using System.Security.Claims;

namespace QuanLyKho.Controllers;

public sealed record SourceRisk(int ProductId,string ProductCode,string UnitName,decimal AfterShip,decimal Minimum,bool Approved);
public sealed record BinRoute(int RouteId,int TransferDetailId,string OldBin,string NewBin,string Reason,bool? Accepted,string UserName);
public sealed record CurrentBin(int TransferDetailId,string Code);
public sealed partial class TransfersController
{
    private Task<bool> RoutesReady(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.ActiveDestinations') IS NOT NULL").AnyAsync(ct);

    private IQueryable<SourceRisk> SourceLimits(int id)=>db.Database.SqlQuery<SourceRisk>($"""
        SELECT ProductId,ProductCode,UnitName,AfterShip,Minimum,Approved FROM dbo.SourceRisks WHERE TransferId={id}
        """);

    [HttpPost,Microsoft.AspNetCore.Authorization.Authorize(Policy=Access.PostTransfer)]
    public async Task<IActionResult> AcceptLimit(int id,int product,decimal after,decimal minimum,string reason,CancellationToken ct)
    {
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(reason)||reason.Length>250)return BadRequest();
        int actor=int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var transfer=await db.StockTransfers.AsNoTracking().SingleOrDefaultAsync(t=>t.TransferId==id,ct);
        if(transfer==null||!Access.CanAccess(User,transfer.FromWarehouseId))return Forbid();
        if(transfer.Status!="APPROVED"||!await SourceLimits(id).AnyAsync(s=>s.ProductId==product&&s.AfterShip==after&&after>=0&&s.Minimum==minimum&&!s.Approved,ct))
            return Conflict("Mức còn đã đổi. Kiểm tra lại trước khi chấp thuận.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE dbo.SourceExceptions WHERE TransferId={id} AND ProductId={product};
            INSERT dbo.SourceExceptions(TransferId,ProductId,ApprovedBy,Reason,Minimum,AfterShip)
              VALUES({id},{product},{actor},{reason.Trim()},{minimum},{after});
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
              VALUES({actor},'APPROVE_SOURCE_MIN','StockTransfers',{id.ToString()},{product+" · "+after+"/"+minimum+" · "+reason.Trim()},SYSUTCDATETIME())
            """,ct);
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Details),new{id});
    }

    private async Task LoadRoutes(StockTransfer transfer,CancellationToken ct)
    {
        if(!await RoutesReady(ct)||transfer.ToWarehouseId==transfer.FromWarehouseId)return;
        int id=transfer.TransferId;
        if(transfer.Status=="APPROVED"&&Access.CanAccess(User,transfer.FromWarehouseId)&&
            await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.SourceRisks') IS NOT NULL").AnyAsync(ct))
            ViewData["SourceLimits"]=await SourceLimits(id).ToArrayAsync(ct);
        ViewData["Routes"]=await db.Database.SqlQuery<BinRoute>($"""
            SELECT r.RouteId,r.TransferDetailId,a.LocationCode OldBin,b.LocationCode NewBin,r.Reason,r.Accepted,u.UserName
            FROM dbo.TransferRoutes r JOIN dbo.StockTransferDetails d ON d.TransferDetailId=r.TransferDetailId
            JOIN dbo.WarehouseLocations a ON a.LocationId=r.PreviousBin JOIN dbo.WarehouseLocations b ON b.LocationId=r.NewBin
            JOIN dbo.Users u ON u.UserId=r.ProposedBy WHERE d.TransferId={id} ORDER BY r.RouteId DESC
            """).ToArrayAsync(ct);
        ViewData["ActualBins"]=await db.Database.SqlQuery<CurrentBin>($"""
            SELECT r.TransferDetailId,b.LocationCode Code FROM dbo.ActiveDestinations r JOIN dbo.WarehouseLocations b ON b.LocationId=r.LocationId WHERE r.TransferId={id}
            """).ToDictionaryAsync(a=>a.TransferDetailId,a=>a.Code,ct);
        ViewData["NewBins"]=await db.WarehouseLocations.AsNoTracking().Where(b=>b.WarehouseId==transfer.ToWarehouseId&&b.IsActive&&!b.IsQuarantine).ToArrayAsync(ct);
    }

    [HttpPost]
    public async Task<IActionResult> Reroute(int id,int line,int bin,string? reason,int? route,string? decision,CancellationToken ct)
    {
        if(!ModelState.IsValid||!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out int actor))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var trip=await db.StockTransfers.AsNoTracking().SingleOrDefaultAsync(t=>t.TransferId==id,ct);
        if(trip==null||trip.Status!="IN_TRANSIT"||trip.FromWarehouseId==trip.ToWarehouseId||
            !await db.Set<TransferLineProgress>().AnyAsync(t=>t.TransferDetailId==line&&t.TransferId==id&&t.Pending>0,ct))return Conflict();
        bool dest=Access.CanAccess(User,trip.ToWarehouseId)&&(Access.Can(User,Access.Receive)||Access.Can(User,Access.PostTransfer));
        bool source=Access.CanAccess(User,trip.FromWarehouseId)&&Access.Can(User,Access.Transfer);
        if(route==null)
        {
            if(!dest&&!source)return Forbid();
            if(string.IsNullOrWhiteSpace(reason)||reason.Length>250)return BadRequest();
            if(await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.ProductLotSettings') IS NOT NULL").AnyAsync(ct)
                &&await db.Database.SqlQuery<int>($"SELECT p.ProductId AS Value FROM dbo.ProductLotSettings p JOIN dbo.StockTransferDetails d ON d.ProductId=p.ProductId WHERE d.TransferDetailId={line} AND p.TrackingEnabled=1").AnyAsync(ct))
                return Conflict("Phiếu quản lý theo lô phải dùng quy trình lô.");
            int n=await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.TransferRoutes(TransferDetailId,PreviousBin,NewBin,ProposedBy,Reason)
                SELECT r.TransferDetailId,r.LocationId,b.LocationId,{actor},{reason.Trim()}
                FROM dbo.ActiveDestinations r JOIN dbo.WarehouseLocations b ON b.WarehouseId=r.ToWarehouseId
                WHERE r.TransferId={id} AND r.TransferDetailId={line} AND b.LocationId={bin} AND b.IsActive=1 AND b.IsQuarantine=0 AND b.LocationId<>r.LocationId
                  AND NOT EXISTS(SELECT 1 FROM dbo.TransferRoutes WHERE TransferDetailId={line} AND Accepted IS NULL)
                """,ct);
            if(n!=1)return Conflict("Chọn ô khác cùng kho nhận và xử lý đề nghị cũ trước.");
        }
        else
        {
            if(!dest||decision is not ("yes" or "no"))return Forbid();
            int n=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE r SET ConfirmedBy={actor},ConfirmedAt=SYSUTCDATETIME(),Accepted={decision=="yes"}
                FROM dbo.TransferRoutes r JOIN dbo.WarehouseLocations b ON b.LocationId=r.NewBin
                WHERE r.RouteId={route} AND r.TransferDetailId={line} AND r.Accepted IS NULL
                  AND ({decision}='no' OR (b.WarehouseId={trip.ToWarehouseId} AND b.IsActive=1 AND b.IsQuarantine=0))
                """,ct);
            if(n!=1)return Conflict("Ô hoặc yêu cầu đã đổi.");
        }
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Details),new{id});
    }
}
