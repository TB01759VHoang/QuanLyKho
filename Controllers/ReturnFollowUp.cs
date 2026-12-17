using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record ReturnWork(int DocumentId,int LineId,decimal Quantity,decimal RefundOpen,decimal Refunded,
    decimal ExchangeOpen,decimal Exchanged,bool Damaged,decimal Linked)
{
    public decimal Remaining => Quantity-RefundOpen-Refunded-ExchangeOpen-Exchanged;
}
public sealed record RefundCorrection(int RefundId,string Reason,DateTime CreatedAt,string Actor);
public sealed record RefundRow(int Id,int LineId,decimal Quantity,long Amount,string State,string Reason,
    string CreatedBy,DateTime CreatedAt,string? ClosedBy,DateTime? ClosedAt,string? Evidence);
public sealed record ReplacementOption(int DocumentId,int EntryId,int ImportId,string ImportCode,int ImportDetailId,decimal Remaining,decimal Available);
public sealed record ReplacementRow(int EntryId,int LineId,int ImportId,string ImportCode,decimal Quantity,string Actor,DateTime CreatedAt);
public sealed record DamagePair(int CustomerId,int CustomerLine,string CustomerCode,int SupplierId,int SupplierLine,string SupplierCode,
    decimal CustomerLeft,decimal SupplierLeft);
public sealed record DamageTrace(int CustomerLine,int CustomerId,string CustomerCode,int SupplierLine,int SupplierId,
    string SupplierCode,decimal Quantity,string Actor,DateTime CreatedAt);
public sealed record ExchangeStop(int EntryId,string Reason,string Actor,DateTime CreatedAt,decimal Quantity);
public sealed record ExchangeBin(int LineId,int LocationId,string LocationCode,decimal Available);
public sealed record FollowPanel(ReturnWork[] Lines,RefundRow[] Refunds,ReplacementOption[] Options,ReplacementRow[] Receipts,
    DamagePair[] Pairs,DamageTrace[] Traces,bool ShowMoney,ExchangeStop[] Stops,ExchangeBin[] Bins);

public sealed partial class ReturnsController
{
    private Task<bool> CorrectionReady(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.ReturnRefundCorrections') IS NOT NULL").AnyAsync(ct);
    private long ReviewFrom=>HttpContext.RequestServices.GetRequiredService<IConfiguration>().GetValue<long>("Returns:SecondReviewFrom");
    private Task<bool> FollowReady(CancellationToken ct) => db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.ReturnFollowLines','V') IS NOT NULL").AnyAsync(ct);

    private IQueryable<ReturnWork> WorkLines(string kind) => db.Database.SqlQuery<ReturnWork>($"""
        SELECT DocumentId,LineId,Quantity,RefundOpen,Refunded,ExchangeOpen,Exchanged,Damaged,Linked
        FROM dbo.ReturnFollowLines WHERE Kind={kind}
        """);

    private bool MoneyVisible(string kind) => Access.Can(User,kind=="customer"?Access.SalesPrices:Access.ViewPrices);
    private IQueryable<DamagePair> DamageOptions(string kind,int id) =>
        db.Database.SqlQueryRaw<DamagePair>("SELECT * FROM dbo.ReturnDamagePairs")
            .Where(p=>kind=="customer"?p.CustomerId==id:p.SupplierId==id);
    private IQueryable<ReplacementOption> ReceiptOptions(int id) =>
        db.Database.SqlQuery<ReplacementOption>($"SELECT * FROM dbo.ReplacementCandidates WHERE DocumentId={id}");

    private async Task<FollowPanel> Follow(string kind,int id,CancellationToken ct)
    {
        bool customer=kind=="customer";
        var lines=await WorkLines(kind).Where(l=>l.DocumentId==id).ToArrayAsync(ct);
        RefundRow[] refunds=MoneyVisible(kind)?await db.Database.SqlQuery<RefundRow>($"""
            SELECT f.RefundId Id,COALESCE(f.ReturnDetailId,f.PurchaseReturnDetailId) LineId,f.Quantity,f.Amount,f.State,f.Reason,
                   a.UserName CreatedBy,f.CreatedAt,b.UserName ClosedBy,f.ClosedAt,f.Evidence
            FROM dbo.ReturnRefunds f JOIN dbo.Users a ON a.UserId=f.Actor LEFT JOIN dbo.Users b ON b.UserId=f.ClosedBy
            LEFT JOIN dbo.ReturnDetails c ON c.ReturnDetailId=f.ReturnDetailId
            LEFT JOIN dbo.PurchaseReturnDetails s ON s.PurchaseReturnDetailId=f.PurchaseReturnDetailId
            WHERE ({customer}=1 AND c.SalesReturnId={id}) OR ({customer}=0 AND s.PurchaseReturnId={id})
            """).OrderByDescending(f=>f.Id).ToArrayAsync(ct):[];
        if(refunds.Length>0&&await CorrectionReady(ct)){
            var ids=refunds.Select(x=>x.Id).ToArray();
            ViewData["Corrections"]=await db.Database.SqlQueryRaw<RefundCorrection>("""
                SELECT c.RefundId,c.Reason,c.CreatedAt,u.UserName Actor
                FROM dbo.ReturnRefundCorrections c JOIN dbo.Users u ON u.UserId=c.Actor
                """).Where(x=>ids.Contains(x.RefundId)).ToDictionaryAsync(x=>x.RefundId,ct);
        }
        ViewData["ReviewFrom"]=ReviewFrom;
        ReplacementRow[] receipts=customer?[]:await db.Database.SqlQuery<ReplacementRow>($"""
            SELECT r.EntryId,d.PurchaseReturnDetailId LineId,i.ImportId,i.ImportCode,r.Quantity,u.UserName Actor,r.CreatedAt
            FROM dbo.SupplierReplacementReceipts r JOIN dbo.SupplierExchanges x ON x.EntryId=r.EntryId
            JOIN dbo.PurchaseReturnDetails d ON d.PurchaseReturnDetailId=x.PurchaseReturnDetailId
            JOIN dbo.ImportDetails l ON l.ImportDetailId=r.ImportDetailId JOIN dbo.ImportReceipts i ON i.ImportId=l.ImportId
            JOIN dbo.Users u ON u.UserId=r.Actor WHERE d.PurchaseReturnId={id}
            """).ToArrayAsync(ct);
        var traces=await db.Database.SqlQuery<DamageTrace>($"""
            SELECT d.ReturnDetailId CustomerLine,c.SalesReturnId CustomerId,c.ReturnCode CustomerCode,
                   b.PurchaseReturnDetailId SupplierLine,s.PurchaseReturnId SupplierId,s.ReturnCode SupplierCode,
                   l.Quantity,u.UserName Actor,l.CreatedAt
            FROM dbo.ReturnDamageLinks l JOIN dbo.ReturnDetails d ON d.ReturnDetailId=l.ReturnDetailId
            JOIN dbo.SalesReturns c ON c.SalesReturnId=d.SalesReturnId
            JOIN dbo.PurchaseReturnDetails b ON b.PurchaseReturnDetailId=l.PurchaseReturnDetailId
            JOIN dbo.PurchaseReturns s ON s.PurchaseReturnId=b.PurchaseReturnId JOIN dbo.Users u ON u.UserId=l.Actor
            WHERE c.WarehouseId=s.WarehouseId AND (({customer}=1 AND c.SalesReturnId={id}) OR ({customer}=0 AND s.PurchaseReturnId={id}))
            """).ToArrayAsync(ct);
        var options=customer?Array.Empty<ReplacementOption>():await ReceiptOptions(id).OrderByDescending(o=>o.ImportId).ToArrayAsync(ct);
        ExchangeStop[] stops=customer?[]:await db.Database.SqlQuery<ExchangeStop>($"""
            SELECT s.EntryId,s.Reason,u.UserName Actor,s.CreatedAt,s.Quantity
            FROM dbo.SupplierExchangeStops s JOIN dbo.SupplierExchanges e ON e.EntryId=s.EntryId
            JOIN dbo.PurchaseReturnDetails d ON d.PurchaseReturnDetailId=e.PurchaseReturnDetailId
            JOIN dbo.Users u ON u.UserId=s.Actor WHERE d.PurchaseReturnId={id}
            """).ToArrayAsync(ct);
        ExchangeBin[] bins=customer&&Access.Can(User,Access.Export)?await db.Database.SqlQuery<ExchangeBin>($"""
            SELECT d.ReturnDetailId LineId,b.LocationId,b.LocationCode,
                   CASE WHEN a.Available<s.Quantity THEN a.Available ELSE s.Quantity END Available
            FROM dbo.ReturnDetails d JOIN dbo.Stock s ON s.WarehouseId=d.WarehouseId AND s.ProductId=d.ProductId
            JOIN dbo.WarehouseLocations b ON b.LocationId=s.LocationId AND b.WarehouseId=d.WarehouseId
            JOIN dbo.SalesAvailability a ON a.ProductId=d.ProductId AND a.WarehouseId=d.WarehouseId
            WHERE d.SalesReturnId={id} AND s.Quantity>0 AND a.Available>0 AND b.IsActive=1 AND b.IsQuarantine=0
            """).OrderBy(b=>b.LocationCode).ToArrayAsync(ct):[];
        return new(lines,refunds,options,receipts,await DamageOptions(kind,id).ToArrayAsync(ct),traces,MoneyVisible(kind),stops,bins);
    }

    // All allocations and exchanges use the same transaction lock. No stock is posted here.
    private async Task<IActionResult> Record(string kind,int id,string permission,CancellationToken ct,
        Func<int,Task<string?>> write)
    {
        if(!ValidKind(kind)||!ModelState.IsValid)return BadRequest();
        if(!Access.Can(User,permission)||!int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out int actor))return Forbid();
        var wh=await ReturnWarehouseAsync(kind,id,ct);
        if(!wh.HasValue||!await FollowReady(ct))return NotFound();
        if(!Access.CanAccess(User,wh.Value))return Forbid();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        if(await ReturnWarehouseAsync(kind,id,ct)!=wh)return Conflict();
        var error=await write(actor);
        if(error==null)
        {
            await tx.CommitAsync(ct);
            TempData["Success"]="Đã cập nhật theo dõi phiếu trả.";
        }
        else TempData["Error"]=error;
        return RedirectToAction(nameof(Details),new{kind,id});
    }

    private static bool ValidQuantity(decimal q)=>q>0&&InputNumbers.IsWhole(q);
    private static bool ValidText(string? s,int limit)=>!string.IsNullOrWhiteSpace(s)&&s.Length<=limit;

    private async Task<decimal?> RefundLimit(bool customer,int line,decimal quantity,CancellationToken ct)
    {
        var price=customer?
            await (from d in db.ReturnDetails join e in db.ExportDetails on d.ExportDetailId equals e.ExportDetailId
                join l in db.SalesOrderDetails on e.SalesOrderDetailId equals l.SalesOrderDetailId
                where d.ReturnDetailId==line && d.ProductId==l.ProductId
                select new {Value=l.UnitPrice,Factor=l.UnitFactor??1m}).SingleOrDefaultAsync(ct):
            await (from d in db.PurchaseReturnDetails join i in db.ImportDetails on d.ImportDetailId equals i.ImportDetailId
                join l in db.PurchaseOrderDetails on i.OrderDetailId equals l.OrderDetailId into orders
                from l in orders.DefaultIfEmpty() where d.PurchaseReturnDetailId==line
                select new {Value=i.UnitCost,Factor=l.UnitFactor??1m}).SingleOrDefaultAsync(ct);
        if(price==null||price.Factor<=0||price.Value<=0)return null;
        return Math.Min(InputNumbers.Maximum,price.Value/price.Factor*quantity);
    }

    [HttpPost]
    public async Task<IActionResult> Refund(string kind,int id,int line,decimal quantity,long amount,string reason,Guid key,CancellationToken ct)
    {
        if(!MoneyVisible(kind))return Forbid();
        if(!ValidQuantity(quantity)||amount<1||amount>InputNumbers.Maximum||!ValidText(reason,250)||key==Guid.Empty)return BadRequest();
        return await Record(kind,id,Access.RefundCreate,ct,async actor=>{
            if(await db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM dbo.ReturnRefunds WHERE RequestKey={key}").AnyAsync(ct))
                return "Yêu cầu này đã được ghi nhận.";
            var row=await WorkLines(kind).SingleOrDefaultAsync(r=>r.DocumentId==id&&r.LineId==line,ct);
            if(row==null||row.Remaining<quantity)return "Số lượng vượt phần chưa hoàn hoặc đổi trên phiếu đã chốt.";
            bool customer=kind=="customer";
            var limit=await RefundLimit(customer,line,quantity,ct);
            if(!limit.HasValue)return "Thiếu giá gốc. Chuyển quản lý xác minh chứng từ trước khi hoàn.";
            if(amount>limit.Value)return $"Tiền hoàn vượt giá trị gốc của số lượng đã chọn ({limit:N0} đ).";
            int? sale=customer?line:null, purchase=customer?null:line;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ReturnRefunds(RequestKey,ReturnDetailId,PurchaseReturnDetailId,Quantity,Amount,Reason,Actor)
                VALUES({key},{sale},{purchase},{quantity},{amount},{reason.Trim()},{actor})
                """,ct);
            return null;
        });
    }

    [HttpPost]
    public async Task<IActionResult> ResolveRefund(string kind,int id,int refund,string decision,string evidence,CancellationToken ct)
    {
        if(!MoneyVisible(kind))return Forbid();
        if(decision is not ("PAID" or "CANCELLED")||!ValidText(evidence,150))return BadRequest();
        return await Record(kind,id,Access.RefundConfirm,ct,async actor=>{
            bool customer=kind=="customer";
            if(decision=="PAID"){
                var row=await db.Database.SqlQuery<PendingRefund>($"""
                    SELECT COALESCE(f.ReturnDetailId,f.PurchaseReturnDetailId) LineId,f.Quantity,f.Amount,f.Actor
                    FROM dbo.ReturnRefunds f LEFT JOIN dbo.ReturnDetails c ON c.ReturnDetailId=f.ReturnDetailId
                    LEFT JOIN dbo.PurchaseReturnDetails s ON s.PurchaseReturnDetailId=f.PurchaseReturnDetailId
                    WHERE f.State='PENDING' AND f.RefundId={refund}
                     AND (({customer}=1 AND c.SalesReturnId={id}) OR ({customer}=0 AND s.PurchaseReturnId={id}))
                    """).SingleOrDefaultAsync(ct);
                if(row==null)return "Không còn khoản chờ hoàn trên phiếu này.";
                if(row.Actor==actor)return "Người lập không được tự xác nhận khoản hoàn. Hãy chuyển người khác có quyền xác nhận.";
                if(ReviewFrom>0&&row.Amount>=ReviewFrom&&!Access.Can(User,Access.RefundHigh))return "Khoản hoàn đạt hạn mức. Chuyển người có quyền xác nhận từ hạn mức.";
                var limit=await RefundLimit(customer,row.LineId,row.Quantity,ct);
                if(limit==null||limit<row.Amount)return "Chưa xác minh được giá gốc hoặc số tiền vượt giá trị hàng trả.";
                if(await db.Database.SqlQuery<int>($"""
                    SELECT RefundId AS Value FROM dbo.ReturnRefunds WHERE State='PAID'
                    AND UPPER(LTRIM(RTRIM(Evidence)))=UPPER({evidence.Trim()})
                    """).AnyAsync(ct))return "Mã giao dịch đã được xác nhận. Hãy kiểm tra lại chứng từ.";
            }
            int n=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE f SET State={decision},ClosedBy={actor},ClosedAt=SYSUTCDATETIME(),Evidence={evidence.Trim()}
                FROM dbo.ReturnRefunds f
                LEFT JOIN dbo.ReturnDetails c ON c.ReturnDetailId=f.ReturnDetailId
                LEFT JOIN dbo.PurchaseReturnDetails s ON s.PurchaseReturnDetailId=f.PurchaseReturnDetailId
                WHERE f.RefundId={refund} AND f.State='PENDING'
                AND (({customer}=1 AND c.SalesReturnId={id}) OR ({customer}=0 AND s.PurchaseReturnId={id}))
                """,ct);
            return n==1?null:"Khoản hoàn đã xử lý hoặc không thuộc phiếu này.";
        });
    }

    private sealed record PendingRefund(int LineId,decimal Quantity,long Amount,int Actor);

    [HttpPost]
    public async Task<IActionResult> CorrectRefund(string kind,int id,int refund,string reason,CancellationToken ct)
    {
        if(!MoneyVisible(kind))return Forbid();
        if(!ValidText(reason,250))return BadRequest();
        if(!await CorrectionReady(ct))return NotFound();
        return await Record(kind,id,Access.RefundConfirm,ct,async actor=>{
            bool customer=kind=="customer";
            var n=await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ReturnRefundCorrections(RefundId,Actor,Reason)
                SELECT f.RefundId,{actor},{reason.Trim()} FROM dbo.ReturnRefunds f
                LEFT JOIN dbo.ReturnDetails c ON c.ReturnDetailId=f.ReturnDetailId
                LEFT JOIN dbo.PurchaseReturnDetails s ON s.PurchaseReturnDetailId=f.PurchaseReturnDetailId
                WHERE f.RefundId={refund} AND f.State='PAID' AND f.ClosedBy<>{actor}
                  AND (({customer}=1 AND c.SalesReturnId={id}) OR ({customer}=0 AND s.PurchaseReturnId={id}))
                """,ct);
            if(n!=1)return "Cần người khác có quyền xác nhận tiền kiểm tra giao dịch này.";
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ReturnRefunds SET State='CANCELLED' WHERE RefundId={refund}",ct);
            return null;
        });
    }

    [HttpPost]
    public async Task<IActionResult> StopExchange(int id,int entry,decimal remaining,string reason,CancellationToken ct)
    {
        if(!ValidText(reason,250)||!ValidQuantity(remaining))return BadRequest();
        return await Record("supplier",id,Access.PurchaseWrite,ct,async actor=>{
            var n=await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.SupplierExchangeStops(EntryId,Actor,Reason,Quantity)
                SELECT e.EntryId,{actor},{reason.Trim()},{remaining} FROM dbo.SupplierExchanges e
                JOIN dbo.PurchaseReturnDetails d ON d.PurchaseReturnDetailId=e.PurchaseReturnDetailId
                WHERE d.PurchaseReturnId={id} AND e.EntryId={entry}
                AND NOT EXISTS (SELECT 1 FROM dbo.SupplierExchangeStops s WHERE s.EntryId=e.EntryId)
                AND e.Quantity-{remaining}=ISNULL((SELECT SUM(r.Quantity) FROM dbo.SupplierReplacementReceipts r WHERE r.EntryId=e.EntryId),0)
                """,ct);
            return n==1?null:"Cam kết đã thay đổi. Hãy kiểm tra lại số hàng còn chờ đổi.";
        });
    }

    [HttpPost]
    public async Task<IActionResult> MatchReceipt(int id,int entry,int receipt,decimal quantity,Guid key,CancellationToken ct)
    {
        if(!ValidQuantity(quantity)||key==Guid.Empty)return BadRequest();
        return await Record("supplier",id,Access.PurchaseWrite,ct,async actor=>{
            var option=await ReceiptOptions(id).SingleOrDefaultAsync(o=>o.EntryId==entry&&o.ImportDetailId==receipt,ct);
            if(option==null||quantity>Math.Min(option.Remaining,option.Available))
                return "Kiểm tra lại cam kết, số lượng hàng đạt và phiếu nhập bù đã chốt.";
            if(await db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM dbo.SupplierReplacementReceipts WHERE RequestKey={key}").AnyAsync(ct))
                return "Đã ghi nhận lần nhập bù này.";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.SupplierReplacementReceipts(RequestKey,EntryId,ImportDetailId,Quantity,Actor)
                VALUES({key},{entry},{receipt},{quantity},{actor})
                """,ct);
            return null;
        });
    }

    [HttpPost]
    public async Task<IActionResult> LinkDamage(string kind,int id,int line,int other,decimal quantity,Guid key,CancellationToken ct)
    {
        if(!ValidQuantity(quantity)||key==Guid.Empty)return BadRequest();
        return await Record(kind,id,Access.ReturnWrite,ct,async actor=>{
            int c=kind=="customer"?line:other, s=kind=="customer"?other:line;
            var pair=await DamageOptions(kind,id).SingleOrDefaultAsync(p=>p.CustomerLine==c&&p.SupplierLine==s,ct);
            if(pair==null||quantity>Math.Min(pair.CustomerLeft,pair.SupplierLeft))
                return "Phiếu không khớp hàng lỗi hoặc vượt số lượng còn liên kết được.";
            if(await db.Database.SqlQuery<int>($"SELECT 1 AS Value FROM dbo.ReturnDamageLinks WHERE RequestKey={key}").AnyAsync(ct))
                return "Liên kết này đã được ghi nhận.";
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ReturnDamageLinks(RequestKey,ReturnDetailId,PurchaseReturnDetailId,Quantity,Actor)
                VALUES({key},{c},{s},{quantity},{actor})
                """,ct);
            return null;
        });
    }
}
