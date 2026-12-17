using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using QuanLyKho.Models;
using QuanLyKho.Data;
using System.Security.Claims;
using System.Data;

namespace QuanLyKho.Controllers;

public sealed record InternalReturnRow(int ReturnId,int RequestId,int IssueId,int LineId,int WarehouseId,int ProductId,decimal Quantity,
    string Product,string Reason,int ReportedBy,string? Rejected,bool? Bad,int? AdjustmentId,Guid PostKey,long? PostingId);
public sealed record ShelfAlert(int CaseId,string Product,string Bin,decimal Quantity,string Reason,int Reporter);
public sealed record ExceptionScreen(DepartmentRequestDetails Request,InternalReturnRow[] Returns,WarehouseLocation[] Bins,ShelfAlert[] Alerts,bool Warehouse,bool Supervisor);

[Authorize(Policy=Access.DepartmentRead),ServiceFilter(typeof(DepartmentRequestGate))]
public sealed class InternalExceptionsController(WarehouseDbContext db,DepartmentRequestService service,StockPostingService posting):Controller
{
    private int Actor=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private bool Operator(int wh)=>Access.Can(User,Access.DepartmentIssue)&&Access.CanAccess(User,wh);
    private bool Manager(int wh)=>Access.Can(User,Access.DepartmentWarehouseApprove)&&Access.CanAccess(User,wh);
    private static bool Valid(string? text)=>!string.IsNullOrWhiteSpace(text)&&text.Trim().Length<=250;
    private async Task<int> Location(int id,CancellationToken ct)=>await db.DepartmentRequests.Where(r=>r.RequestId==id).Select(r=>r.WarehouseId).SingleOrDefaultAsync(ct);
    private IQueryable<InternalReturnRow> Returns(int id)=>db.Database.SqlQuery<InternalReturnRow>($"""
        SELECT t.ReturnId,l.RequestId,t.IssueId,t.LineId,r.WarehouseId,l.ProductId,t.Quantity,p.ProductName Product,
            t.Reason,t.ReportedBy,t.Rejected,t.Bad,t.AdjustmentId,t.PostKey,s.PostingId
        FROM dbo.DepartmentReturns t JOIN dbo.DepartmentRequestLines l ON l.LineId=t.LineId
        JOIN dbo.DepartmentRequests r ON r.RequestId=l.RequestId JOIN dbo.Products p ON p.ProductId=l.ProductId
        LEFT JOIN dbo.StockPostings s ON s.AdjustmentId=t.AdjustmentId WHERE l.RequestId={id}
        """);

    [HttpGet]
    public async Task<IActionResult> Index(int id,CancellationToken ct)
    {
        var d=await service.DetailsAsync(User,id,Guid.NewGuid(),ct);
        if(d==null)return NotFound();
        int wh=d.Request.WarehouseId;
        bool staff=Operator(wh)||Manager(wh);
        if(!staff&&!d.CanCopy)return Forbid();
        var bins=staff?await db.WarehouseLocations.AsNoTracking().Where(b=>b.IsActive&&b.WarehouseId==wh).ToArrayAsync(ct):[];
        var alerts=staff?await db.Database.SqlQuery<ShelfAlert>($"""
            SELECT c.CaseId,p.ProductName Product,l.LocationCode Bin,c.Quantity,c.Reason,c.Reporter
            FROM dbo.BinDiscrepancies c JOIN dbo.WarehouseLocations l ON l.LocationId=c.LocationId
            JOIN dbo.Products p ON p.ProductId=c.ProductId WHERE c.WarehouseId={wh} AND c.ResolvedAt IS NULL
            """).ToArrayAsync(ct):[];
        return View(new ExceptionScreen(d,await Returns(id).ToArrayAsync(ct),bins,alerts,staff,Manager(wh)));
    }

    [HttpPost,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Return(int id,int issue,int line,decimal quantity,string? reason,CancellationToken ct)
    {
        if(!ModelState.IsValid||!Valid(reason)||quantity<1||!InputNumbers.IsWhole(quantity))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var actor=Actor;
        int saved=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DepartmentReturns(IssueId,LineId,Quantity,Reason,ReportedBy)
            SELECT i.IssueId,{line},{quantity},{reason},{actor} FROM dbo.DepartmentIssues i WITH(UPDLOCK,HOLDLOCK)
              JOIN dbo.DepartmentOwners o ON o.RequestId=i.DepartmentRequestId
              JOIN dbo.DepartmentHandoffs h ON h.IssueId=i.IssueId
              JOIN dbo.Users u ON u.UserId=o.OwnerId JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
            WHERE i.IssueId={issue} AND o.RequestId={id} AND o.OwnerId={actor} AND o.DepartmentId=e.DepartmentId
              AND {quantity}+COALESCE((SELECT SUM(Quantity) FROM dbo.DepartmentReturns t
                WHERE t.IssueId=i.IssueId AND t.LineId={line} AND Rejected IS NULL),0)
              <=(SELECT MIN(cap.Qty) FROM (
                  SELECT SUM(l.Quantity) Qty FROM dbo.DepartmentIssueLines l WHERE l.IssueId={issue} AND l.RequestLineId={line}
                  UNION ALL
                  SELECT c.Actual FROM dbo.DepartmentReceiptCases c
                  WHERE c.IssueId={issue} AND c.LineId={line} AND c.ResolvedAt IS NOT NULL
              ) cap)
            """,ct);
        if(saved!=1)return Conflict("Chỉ hoàn số đã nhận, sau khi trừ các lần hoàn và phiếu đang chờ kiểm.");
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Index),new{id});
    }

    [HttpPost,Authorize(Policy=Access.DepartmentIssue)]
    public async Task<IActionResult> Inspect(int id,int entry,int bin,bool bad,string? reject,CancellationToken ct)
    {
        if(!ModelState.IsValid||!int.TryParse(User.FindFirstValue(Access.EmployeeClaim),out var employee))return BadRequest();
        var actor=Actor;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"SELECT ReturnId FROM dbo.DepartmentReturns WITH(UPDLOCK,HOLDLOCK) WHERE ReturnId={entry}",ct);
        var row=await Returns(id).SingleOrDefaultAsync(t=>t.ReturnId==entry,ct);
        if(row==null||!Operator(row.WarehouseId)||actor==row.ReportedBy)return Forbid();
        if(row.Rejected!=null||row.AdjustmentId!=null)return Conflict("Phiếu đã xử lý.");
        if(Valid(reject))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentReturns SET InspectedBy={actor},Rejected={reject} WHERE ReturnId={entry}",ct);
        else
        {
            if(!string.IsNullOrEmpty(reject)||!await db.WarehouseLocations.AnyAsync(b=>b.LocationId==bin&&b.WarehouseId==row.WarehouseId&&b.IsActive&&b.IsQuarantine==bad,ct))
                return BadRequest("Hàng lỗi phải đưa vào ô cách ly. Hàng nguyên vẹn vào ô thường.");
            var doc=new StockAdjustment{WarehouseId=row.WarehouseId,AdjustmentCode=await new CodeGenerator(db).NextAsync("ADJ",ct),
                Reason=$"Hoàn nội bộ #{entry} từ đợt #{row.IssueId} · "+(bad?"Lỗi":"Đạt"),CreatedBy=employee,CreatedAt=DateTime.UtcNow};
            db.StockAdjustments.Add(doc);await db.SaveChangesAsync(ct);
            db.StockAdjustmentDetails.Add(new(){AdjustmentId=doc.AdjustmentId,LocationId=bin,ProductId=row.ProductId,WarehouseId=row.WarehouseId,QuantityChange=row.Quantity});
            await db.SaveChangesAsync(ct);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentReturns SET InspectedBy={actor},AdjustmentId={doc.AdjustmentId},Bad={bad} WHERE ReturnId={entry}",ct);
        }
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Index),new{id});
    }

    [HttpPost,Authorize(Policy=Access.DepartmentWarehouseApprove)]
    public async Task<IActionResult> Post(int id,int entry,CancellationToken ct)
    {
        var row=await Returns(id).SingleOrDefaultAsync(r=>r.ReturnId==entry,ct);
        if(row==null||!Manager(row.WarehouseId)||row.ReportedBy==Actor||!int.TryParse(User.FindFirstValue(Access.EmployeeClaim),out var employee))return Forbid();
        if(row.AdjustmentId is not int document)return Conflict();
        if(row.PostingId==null)
        {
            try{await posting.PostAsync("ADJUST",document,employee,row.PostKey,ct);}
            catch(SqlException e)when(StockPostingService.IsUserConflict(e.Number)){return Conflict(StockPostingService.MessageFor(e));}
        }
        return RedirectToAction(nameof(Index),new{id});
    }

    [HttpPost,Authorize(Policy=Access.DepartmentIssue)]
    public async Task<IActionResult> Short(int id,int product,int bin,decimal quantity,string? reason,CancellationToken ct)
    {
        var wh=await Location(id,ct);
        if(!Operator(wh))return Forbid();
        if(!ModelState.IsValid||quantity<1||!InputNumbers.IsWhole(quantity)||!Valid(reason))return BadRequest();
        var actor=Actor;
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        int reported=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.BinDiscrepancies(WarehouseId,LocationId,ProductId,Quantity,Reporter,RequestId,Reason)
            SELECT {wh},{bin},{product},{quantity},{actor},{id},{reason} FROM dbo.Stock s
            JOIN dbo.WarehouseLocations l ON l.LocationId=s.LocationId
            LEFT JOIN dbo.ProtectedBinQuantities h ON h.ProductId=s.ProductId AND h.LocationId=s.LocationId AND h.WarehouseId=s.WarehouseId
            WHERE s.LocationId={bin} AND s.ProductId={product} AND s.WarehouseId={wh} AND l.IsActive=1 AND l.IsQuarantine=0
              AND s.Quantity-ISNULL(h.Quantity,0)>={quantity} AND NOT EXISTS(
                SELECT 1 FROM dbo.BinDiscrepancies WHERE LocationId={bin} AND ProductId={product} AND ResolvedAt IS NULL)
              AND EXISTS(SELECT 1 FROM dbo.DepartmentRequestLines d JOIN dbo.DepartmentRequests r ON r.RequestId=d.RequestId
                WHERE r.RequestId={id} AND r.Status IN('APPROVED','PARTIALLY_ISSUED') AND d.ProductId={product})
            """,ct);
        if(reported!=1)return Conflict("Kiểm tra ô, lượng chưa giữ và biên bản đã mở.");
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Index),new{id});
    }

    [HttpPost,Authorize(Policy=Access.DepartmentWarehouseApprove)]
    public async Task<IActionResult> Resolve(int id,int entry,string? reason,CancellationToken ct)
    {
        int wh=await Location(id,ct);
        if(!Manager(wh)||!Valid(reason))return Forbid();
        int actor=Actor;
        int updated=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.BinDiscrepancies SET ResolvedAt=SYSUTCDATETIME(),ResolvedBy={actor},Evidence={reason}
            WHERE CaseId={entry} AND WarehouseId={wh} AND ResolvedAt IS NULL AND Reporter<>{actor}
            """,ct);
        if(updated!=1)return Conflict("Biên bản cần quản lý khác người báo xác minh.");
        return RedirectToAction(nameof(Index),new{id});
    }
}
