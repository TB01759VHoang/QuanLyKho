using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record BookShift(int ShiftId,string Code,DateTime StartsAt,DateTime EndsAt);
public sealed record EntryCorrection(int CorrectionId,long SourcePosting,string Code,string Bin,decimal Delta,string Reason,string Requester,
    int Actor,int? ApprovedBy,long? PostingId,DateTime? PostedAt);
public sealed record BookRow(long PostingId,string ChangeType,string Product,int ProductId,string Bin,int LocationId,decimal QuantityChange,DateTime ChangedAt,string Name);
public sealed record BookPage(Warehouse[] Warehouses,int WarehouseId,BookShift[] Shifts,int? Shift,BookRow[] Entries,EntryCorrection[] Corrections,
    DateTime? ClosedUntil,int Page,int Pages,long? Posting);

[Authorize]
public sealed class BooksController(WarehouseDbContext db,StockPostingService posting):Controller
{
    private int Actor=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private Task<bool> Ready(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.BookClosings') IS NOT NULL").AnyAsync(ct);
    private Task<DateTime?> Cut(int wh,CancellationToken ct)=>db.Database.SqlQuery<DateTime?>(
        $"SELECT MAX(EndExclusive) AS Value FROM dbo.BookClosings WHERE WarehouseId={wh}").SingleAsync(ct);

    [HttpGet]
    public async Task<IActionResult> Index(int? warehouseId,int? shift,long? postingId,CancellationToken ct,int page=1,bool report=false)
    {
        if(!Access.Can(User,Access.Audit)&&!Access.Can(User,Access.ApproveCount))return Forbid();
        if(!await Ready(ct))return NotFound();
        bool all=User.IsInRole(Access.Admin);int[] assigned=Access.AssignedWarehouses(User);
        var stores=await db.Warehouses.AsNoTracking().Where(w=>all||assigned.Contains(w.WarehouseId)).OrderBy(w=>w.WarehouseName).ToArrayAsync(ct);
        var wh=warehouseId??stores.FirstOrDefault()?.WarehouseId;
        if(wh==null||stores.All(w=>w.WarehouseId!=wh))return Forbid();
        var shifts=await db.Database.SqlQuery<BookShift>($"SELECT ShiftId,Code,StartsAt,EndsAt FROM dbo.StockShifts WHERE WarehouseId={wh}")
            .OrderByDescending(s=>s.StartsAt).ToArrayAsync(ct);
        var log=from h in db.StockHistory.AsNoTracking()
            join p in db.Products on h.ProductId equals p.ProductId join l in db.WarehouseLocations on h.LocationId equals l.LocationId
            join e in db.Employees on h.ChangedBy equals e.EmployeeId where h.WarehouseId==wh
            select new {History=h,Product=p.ProductCode+" · "+p.ProductName,Bin=l.LocationCode,e.FullName};
        if(shift.HasValue)
        {
            var period=shifts.SingleOrDefault(s=>s.ShiftId==shift);
            if(period==null)return NotFound();
            log=log.Where(r=>r.History.ChangedAt>=period.StartsAt&&r.History.ChangedAt<period.EndsAt);
        }
        if(postingId.HasValue)log=log.Where(r=>r.History.PostingId==postingId);
        if(report){
            var start=WarehouseTime.StartUtc(WarehouseTime.Today.AddDays(-29));
            var end=WarehouseTime.EndUtc(WarehouseTime.Today);
            var totals=await log.Where(x=>x.History.ChangedAt>=start&&x.History.ChangedAt<end)
                .GroupBy(x=>x.History.ChangeType=="IMPORT_QUARANTINE"?"IMPORT":x.History.ChangeType)
                .Select(g=>new{Kind=g.Key,Total=g.Select(x=>x.History.PostingId).Distinct().Count()}).ToDictionaryAsync(x=>x.Kind,x=>x.Total,ct);
            ViewData["Totals"]=totals;
            log=log.Where(x=>x.History.ChangedAt>=start&&x.History.ChangedAt<end);
        }
        var postings=log.GroupBy(x=>x.History.PostingId).Select(g=>new{Id=g.Key,Latest=g.Max(x=>x.History.ChangedAt)});
        const int pageSize=12;
        int pages=Math.Max(1,((await postings.CountAsync(ct))+pageSize-1)/pageSize);
        page=Math.Clamp(page,1,pages);
        var ids=await postings.OrderByDescending(x=>x.Latest).ThenByDescending(x=>x.Id).Skip((page-1)*pageSize).Take(pageSize).Select(x=>x.Id).ToListAsync(ct);
        var entries=await log.Where(x=>ids.Contains(x.History.PostingId)).OrderByDescending(x=>x.History.ChangedAt).ThenByDescending(x=>x.History.PostingId).ThenBy(x=>x.History.DetailId)
            .ThenBy(x=>x.History.ChangeType).Select(x=>new BookRow(x.History.PostingId,x.History.ChangeType,
              x.Product,x.History.ProductId,x.Bin,x.History.LocationId,x.History.QuantityChange,x.History.ChangedAt,x.FullName)).ToArrayAsync(ct);
        var changes=await db.Database.SqlQuery<EntryCorrection>($"""
           SELECT c.CorrectionId,c.SourcePosting,p.ProductCode Code,l.LocationCode Bin,c.Delta,c.Reason,u.UserName Requester,c.Actor,c.ApprovedBy,s.PostingId,s.PostedAt
           FROM dbo.BookCorrections c JOIN dbo.Users u ON u.UserId=c.Actor JOIN dbo.Products p ON p.ProductId=c.ProductId
           JOIN dbo.WarehouseLocations l ON l.LocationId=c.LocationId LEFT JOIN dbo.StockPostings s ON s.AdjustmentId=c.DocumentId
           WHERE c.WarehouseId={wh} ORDER BY c.CorrectionId DESC
           """).ToArrayAsync(ct);
        return View(new BookPage(stores,wh.Value,shifts,shift,entries,changes,await Cut(wh.Value,ct),page,pages,postingId));
    }

    [HttpPost,Authorize(Policy=Access.ApproveCount)]
    public async Task<IActionResult> Shift(int warehouseId,string code,DateTime starts,DateTime ends,CancellationToken ct)
    {
        if(!Access.CanAccess(User,warehouseId))return Forbid();
        if(!ModelState.IsValid||starts.Year<2000||starts>=ends||string.IsNullOrWhiteSpace(code)||code.Length>40)return BadRequest();
        starts=starts.AddHours(-7);ends=ends.AddHours(-7);
        int added=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.StockShifts(WarehouseId,Code,StartsAt,EndsAt,Actor)
            SELECT {warehouseId},{code.Trim()},{starts},{ends},{Actor}
            WHERE NOT EXISTS(SELECT 1 FROM dbo.StockShifts WITH(UPDLOCK,HOLDLOCK) WHERE WarehouseId={warehouseId}
               AND (Code={code.Trim()} OR StartsAt<{ends} AND EndsAt>{starts}))
            """,ct);
        if(added!=1)return Conflict("Mã ca đã dùng hoặc khoảng thời gian trùng ca khác tại kho.");
        return RedirectToAction(nameof(Index),new{warehouseId});
    }

    [HttpPost,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> Close(int warehouseId,DateOnly through,string reason,CancellationToken ct)
    {
        if(!ModelState.IsValid||through.Year<2000||through>=WarehouseTime.Today||string.IsNullOrWhiteSpace(reason)||reason.Length>250||
           !await db.Warehouses.AnyAsync(w=>w.WarehouseId==warehouseId,ct))return BadRequest();
        DateTime end=WarehouseTime.EndUtc(through);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        if(await Cut(warehouseId,ct)>=end)return Conflict("Ngày này thuộc kỳ đã chốt.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.BookClosings(WarehouseId,EndExclusive,Actor,Reason) VALUES({warehouseId},{end},{Actor},{reason.Trim()});
            DECLARE @closing int=SCOPE_IDENTITY();
            INSERT dbo.LockedPostings(ClosingId,PostingId)
            SELECT DISTINCT @closing,h.PostingId FROM dbo.StockHistory h WHERE h.WarehouseId={warehouseId} AND h.ChangedAt<{end}
              AND NOT EXISTS(SELECT 1 FROM dbo.LockedPostings p WHERE p.PostingId=h.PostingId);
            """,ct);
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Index),new{warehouseId});
    }

    [HttpPost,Authorize(Policy=Access.ApproveCount)]
    public async Task<IActionResult> Propose(int warehouseId,long source,int product,int bin,decimal delta,string reason,Guid attempt,CancellationToken ct)
    {
        if(!Access.CanAccess(User,warehouseId))return Forbid();
        if(!ModelState.IsValid||attempt==Guid.Empty||delta==0||decimal.Truncate(delta)!=delta||delta is < -999999999 or >999999999||
            string.IsNullOrWhiteSpace(reason)||reason.Length>250)return BadRequest();
        int added=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.BookCorrections(WarehouseId,SourcePosting,ProductId,LocationId,Delta,Reason,Actor,Attempt)
            SELECT {warehouseId},{source},{product},{bin},{delta},{reason.Trim()},{Actor},{attempt}
            WHERE EXISTS(SELECT 1 FROM dbo.StockHistory h JOIN dbo.LockedPostings k ON k.PostingId=h.PostingId
              WHERE h.WarehouseId={warehouseId} AND h.ProductId={product} AND h.LocationId={bin} AND h.PostingId={source})
              AND NOT EXISTS(SELECT 1 FROM dbo.BookCorrections WITH(UPDLOCK,HOLDLOCK) WHERE Attempt={attempt})
            """,ct);
        if(added!=1)return Conflict("Dòng gốc không thuộc kỳ đã chốt hoặc đã nhận đề nghị này.");
        return RedirectToAction(nameof(Index),new{warehouseId});
    }

    private sealed record Correction(int Actor,int WarehouseId,int ProductId,int LocationId,decimal Delta,long SourcePosting,int? ApprovedBy,int? DocumentId,Guid Attempt);
    [HttpPost,Authorize(Policy=Access.PostCount)]
    public async Task<IActionResult> Apply(int id,CancellationToken ct)
    {
        if(!int.TryParse(User.FindFirstValue(Access.EmployeeClaim),out var employee))return Forbid();
        int wh,document;Guid request;
        await using(var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct))
        {
            var row=await db.Database.SqlQuery<Correction>($"""
                SELECT Actor,WarehouseId,ProductId,LocationId,Delta,SourcePosting,ApprovedBy,DocumentId,Attempt
                FROM dbo.BookCorrections WITH(UPDLOCK,HOLDLOCK) WHERE CorrectionId={id}
                """).SingleOrDefaultAsync(ct);
            if(row==null)return NotFound();
            wh=row.WarehouseId;request=row.Attempt;
            if(!Access.CanAccess(User,wh)||row.Actor==Actor||row.ApprovedBy.HasValue&&row.ApprovedBy!=Actor)return Forbid();
            if(row.DocumentId.HasValue)document=row.DocumentId.Value;
            else
            {
                var doc=new StockAdjustment{AdjustmentCode=await new CodeGenerator(db).NextAsync("ADJ",ct),CreatedBy=employee,
                    CreatedAt=DateTime.UtcNow,WarehouseId=wh,Reason=$"Điều chỉnh kỳ sau #{id} cho bút toán #{row.SourcePosting}"};
                db.StockAdjustments.Add(doc);await db.SaveChangesAsync(ct);document=doc.AdjustmentId;
                db.StockAdjustmentDetails.Add(new(){AdjustmentId=document,ProductId=row.ProductId,LocationId=row.LocationId,WarehouseId=wh,QuantityChange=row.Delta});
                await db.SaveChangesAsync(ct);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.BookCorrections SET ApprovedBy={Actor},DocumentId={document} WHERE CorrectionId={id}",ct);
            }
            await tx.CommitAsync(ct);
        }
        try{await posting.PostAsync("ADJUST",document,employee,request,ct);}
        catch(SqlException e)when(StockPostingService.IsUserConflict(e.Number)){return Conflict(StockPostingService.MessageFor(e));}
        return RedirectToAction(nameof(Index),new{warehouseId=wh});
    }
}
