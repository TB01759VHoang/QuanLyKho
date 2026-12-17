using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using QuanLyKho.Data;

namespace QuanLyKho.Controllers;
public sealed record CostReview(int ReviewId,int ProposedBy,string Author,string Basis,bool? Accepted,string? Signer,string? Evidence);
public sealed record ValueItem(string ProductCode,string ProductName,string UnitName,string Bucket,decimal Quantity,decimal? BaseQuantity,decimal? Paid)
{
    public decimal? Cost=>BaseQuantity is >0?Paid/BaseQuantity:null;
    public decimal? Value=>Cost is decimal amount?decimal.Round(amount*Quantity,0,MidpointRounding.AwayFromZero):null;
}
public sealed record ValueSheet(int WarehouseId,string Warehouse,CostReview? Policy,ValueItem[] Items,bool CanSign);

[Authorize(Policy=Access.Audit),Authorize(Policy=Access.ViewPrices),ResponseCache(Location=ResponseCacheLocation.None,NoStore=true)]
public sealed class ValuationController(WarehouseDbContext db):Controller
{
    private int Actor=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private bool Accountant=>User.HasClaim(Access.PermissionClaim,Access.Audit);
    private Task<bool> Ready(CancellationToken ct)=>db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.CostReviews') IS NOT NULL").AnyAsync(ct);

    [HttpGet]
    public async Task<IActionResult> Index(int warehouseId,CancellationToken ct)
    {
        if(!Access.CanAccess(User,warehouseId))return Forbid();
        var wh=await db.Warehouses.AsNoTracking().SingleOrDefaultAsync(w=>w.WarehouseId==warehouseId,ct);
        if(wh==null||!await Ready(ct))return NotFound();
        var review=await db.Database.SqlQuery<CostReview>($"""
            SELECT r.ReviewId,r.ProposedBy,u.UserName Author,r.Basis,r.Accepted,v.UserName Signer,r.Evidence
            FROM dbo.CostReviews r JOIN dbo.Users u ON u.UserId=r.ProposedBy LEFT JOIN dbo.Users v ON v.UserId=r.ReviewedBy
            WHERE r.WarehouseId={warehouseId} AND r.RetiredAt IS NULL AND r.MethodCode='RECEIPT_WEIGHTED_V1'
            """).SingleOrDefaultAsync(ct);
        var rows=review?.Accepted==true?await db.Database.SqlQuery<ValueItem>($"""
            SELECT ProductCode,ProductName,UnitName,Bucket,Quantity,BaseQuantity,Paid FROM dbo.ReferenceValues
            WHERE WarehouseId={warehouseId} ORDER BY Bucket,ProductCode
            """).ToArrayAsync(ct):[];
        return View(new ValueSheet(warehouseId,wh.WarehouseName,review,rows,Accountant&&review?.ProposedBy!=Actor));
    }

    [HttpPost,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> Propose(int warehouseId,string basis,int? replace,CancellationToken ct)
    {
        if(!ModelState.IsValid||string.IsNullOrWhiteSpace(basis)||basis.Length>300||!await Ready(ct))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        int actor=Actor;
        if(replace!=null&&await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CostReviews SET RetiredAt=SYSUTCDATETIME() WHERE WarehouseId={warehouseId} AND ReviewId={replace} AND RetiredAt IS NULL
            """,ct)!=1)return Conflict();
        int made=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CostReviews(WarehouseId,ProposedBy,MethodCode,Basis)
            SELECT w.WarehouseId,{actor},'RECEIPT_WEIGHTED_V1',{basis.Trim()} FROM dbo.Warehouses w WHERE w.WarehouseId={warehouseId}
             AND NOT EXISTS(SELECT 1 FROM dbo.CostReviews WITH(UPDLOCK,HOLDLOCK) WHERE WarehouseId={warehouseId} AND RetiredAt IS NULL)
            """,ct);
        if(made!=1)return Conflict();
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Index),new{warehouseId});
    }

    [HttpPost]
    public async Task<IActionResult> Review(int warehouseId,int id,string decision,decimal? sample,string evidence,CancellationToken ct)
    {
        if(!Accountant||!Access.CanAccess(User,warehouseId))return Forbid();
        if(!ModelState.IsValid||decision is not ("yes" or "no")||string.IsNullOrWhiteSpace(evidence)||evidence.Length>300)return BadRequest();
        var check=new ValueItem("","","","",40,40,10*10000+30*12000);
        if(decision=="yes"&&sample!=check.Cost)return Conflict("Giá mẫu chưa khớp bảng tính. Báo cáo vẫn đóng.");
        int changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CostReviews SET Accepted={decision=="yes"},ReviewedBy={Actor},ReviewedAt=SYSUTCDATETIME(),Evidence={evidence.Trim()},SampleCost={sample}
            WHERE WarehouseId={warehouseId} AND ReviewId={id} AND ProposedBy<>{Actor} AND Accepted IS NULL AND RetiredAt IS NULL
            """,ct);
        if(changed!=1)return Conflict("Cần người kiểm tra độc lập và bản đề nghị còn hiệu lực.");
        return RedirectToAction(nameof(Index),new{warehouseId});
    }
}
