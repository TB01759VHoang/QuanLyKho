using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed record ChangedArrival(int WarehouseId,int ProductId,int PurchaseOrderId,string OrderCode,string WarehouseCode,string ProductCode,
    DateOnly Previous,DateOnly Current,int DocumentId,string Code,string Kind);
[Authorize(Policy=Access.WarehouseRead)]
public sealed partial class SupplyController(WarehouseDbContext db):Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter,CancellationToken ct,int? productId=null)
    {
        if(filter.WarehouseId is int id&&!Access.CanAccess(User,id))return Forbid();
        if(!await StockBand.Installed(db,ct))return View("Unavailable");
        await ListQuery.PrepareAsync(db,User,filter,[],ct);
        var day=WarehouseTime.Today;
        var query=SupplyPlanning.Query(db,day);
        var assigned=Access.AssignedWarehouses(User);
        if(!User.IsInRole(Access.Admin))query=query.Where(r=>assigned.Contains(r.WarehouseId));
        if(filter.WarehouseId.HasValue)query=query.Where(r=>r.WarehouseId==filter.WarehouseId);
        if(productId.HasValue)query=query.Where(r=>r.ProductId==productId.Value);
        if(!string.IsNullOrEmpty(filter.Search))query=query.Where(r=>r.ProductCode.Contains(filter.Search)||r.ProductName.Contains(filter.Search));
        var bands=StockBand.Query(db);
        if(filter.Status is "MIN" or "MAX" or "SAFETY" or "OK" or "UNSET")
            query=query.Where(r=>bands.Any(b=>b.WarehouseId==r.WarehouseId&&b.ProductId==r.ProductId&&b.Band==filter.Status));
        if(filter.Status=="LOW") query=query.Where(r=>r.Enabled&&r.Available+r.Incoming-r.SalesDemand-r.DepartmentDemand<r.Minimum);
        if(filter.Status=="SHARED") query=query.Where(r=>r.SalesDemand+r.Held>0&&r.DepartmentDemand>0);
        var page=await ListQuery.PageAsync(query.OrderByDescending(r=>r.Enabled&&r.Available+r.Incoming-r.SalesDemand-r.DepartmentDemand<r.Minimum)
            .ThenBy(r=>r.WarehouseId).ThenBy(r=>r.ProductId),filter,ct);
        var pageProducts=page.Items.Select(r=>r.ProductId).Distinct().ToArray();
        var pageWarehouses=page.Items.Select(r=>r.WarehouseId).Distinct().ToArray();
        var limits=await bands.Where(b=>pageWarehouses.Contains(b.WarehouseId)&&pageProducts.Contains(b.ProductId))
            .ToDictionaryAsync(b=>(b.WarehouseId,b.ProductId),ct);
        foreach(var r in page.Items) r.Limits=limits.GetValueOrDefault((r.WarehouseId,r.ProductId));
        var due=page.Items.Where(r=>r.Incoming>0).ToArray();
        if(due.Length>0&&Access.Can(User,Access.PurchaseRead))
        {
            var warehouses=due.Select(r=>r.WarehouseId).Distinct().ToArray();
            var products=due.Select(r=>r.ProductId).Distinct().ToArray();
            var until=day.AddDays(due.Max(r=>r.LeadDays??0));
            var receipts=await db.Database.SqlQuery<SupplyArrival>($"""
                SELECT WarehouseId,ProductId,PurchaseOrderId,OrderCode,ExpectedOn,SUM(Pending) Pending
                FROM dbo.ConfirmedPurchaseBalance WHERE ExpectedOn BETWEEN {day} AND {until}
                GROUP BY WarehouseId,ProductId,PurchaseOrderId,OrderCode,ExpectedOn
                """).Where(r=>warehouses.Contains(r.WarehouseId)&&products.Contains(r.ProductId))
                .OrderBy(r=>r.ExpectedOn).ThenBy(r=>r.PurchaseOrderId).ToListAsync(ct);
            foreach(var item in due)
                item.Arrivals=receipts.Where(r=>r.WarehouseId==item.WarehouseId&&r.ProductId==item.ProductId
                    &&r.ExpectedOn<=day.AddDays(item.LeadDays??0)).ToList();
        }
        if(page.Items.Count>0&&Access.Can(User,Access.PurchaseRead)&&await SupplyPlanning.HasReceiptsAsync(db,ct))
        {
            var warehouses=page.Items.Select(r=>r.WarehouseId).Distinct().ToArray();
            var products=page.Items.Select(r=>r.ProductId).Distinct().ToArray();
            var checking=await SupplyPlanning.Waiting(db).Where(w=>warehouses.Contains(w.WarehouseId)&&products.Contains(w.ProductId)).ToArrayAsync(ct);
            var drafts=await (await SupplyPlanning.Drafts(db,ct)).Where(d=>warehouses.Contains(d.WarehouseId)&&products.Contains(d.ProductId)).ToArrayAsync(ct);
            foreach(var item in page.Items)
            {
                item.Waiting=checking.Where(w=>w.WarehouseId==item.WarehouseId&&w.ProductId==item.ProductId).ToArray();
                item.Drafts=drafts.Where(w=>w.WarehouseId==item.WarehouseId&&w.ProductId==item.ProductId).ToArray();
            }
        }
        if(Access.Can(User,Access.PurchaseRead)&&await Dock.Ready(db,ct))
        {
            bool department=Access.Can(User,Access.DepartmentWarehouseApprove)||Access.Can(User,Access.DepartmentIssue);
            bool sale=Access.Can(User,Access.SalesRead);
            var notices=db.Database.SqlQuery<ChangedArrival>($"""
                SELECT o.WarehouseId,l.ProductId,o.PurchaseOrderId,o.OrderCode,w.WarehouseCode,p.ProductCode,
                   old.DueOn Previous,f.DueOn [Current],a.DocumentId,a.Code,a.Kind
                FROM dbo.PurchaseFollowUps old JOIN dbo.PurchaseFollowUps f ON old.SupersededBy=f.EntryId
                JOIN dbo.PurchaseOrderDetails l ON l.OrderDetailId=f.OrderDetailId JOIN dbo.PurchaseOrders o ON o.PurchaseOrderId=l.PurchaseOrderId
                JOIN dbo.Warehouses w ON w.WarehouseId=o.WarehouseId JOIN dbo.Products p ON p.ProductId=l.ProductId
                CROSS APPLY(
                    SELECT DISTINCT r.RequestId DocumentId,r.RequestCode Code,'request' Kind
                    FROM dbo.DepartmentRequests r JOIN dbo.DepartmentRequestLines x ON x.RequestId=r.RequestId
                    WHERE {department}=1 AND r.Status IN('APPROVED','PARTIALLY_ISSUED') AND r.WarehouseId=o.WarehouseId AND x.ProductId=l.ProductId
                      AND x.Quantity>ISNULL((SELECT SUM(z.Quantity) FROM dbo.DepartmentIssueLines z JOIN dbo.StockPostings b ON b.DepartmentIssueId=z.IssueId WHERE z.RequestLineId=x.LineId),0)
                    UNION
                    SELECT s.SalesOrderId,s.OrderCode,'sale' FROM dbo.SalesUnreservedLines x JOIN dbo.SalesOrders s ON s.SalesOrderId=x.SalesOrderId
                    WHERE {sale}=1 AND x.WarehouseId=o.WarehouseId AND x.ProductId=l.ProductId AND x.Pending>0
                ) a
                WHERE old.Step='PROMISE' AND f.Step='PROMISE' AND f.SupersededBy IS NULL AND f.Delivered<f.Quantity
                 AND o.Status IN ('APPROVED','PARTIAL')
                """);
            if(!User.IsInRole(Access.Admin))notices=notices.Where(n=>assigned.Contains(n.WarehouseId));
            if(filter.WarehouseId.HasValue)notices=notices.Where(n=>n.WarehouseId==filter.WarehouseId);
            ViewData["Rescheduled"]=await notices.OrderBy(n=>n.Current).ThenBy(n=>n.Code).ToArrayAsync(ct);
        }
        await Compare(page.Items.ToArray(),ct);
        return View(page);
    }

    [HttpPost,Authorize(Policy=Access.ManageCatalog),Authorize(Policy=Access.ApprovePurchase)]
    public async Task<IActionResult> Rule(int warehouseId,int productId,decimal? minimum,decimal? target,bool enabled,CancellationToken ct,decimal safety=0,decimal? maximum=null)
    {
        if(!Access.CanAccess(User,warehouseId))return Forbid();
        if(!ModelState.IsValid||minimum is null||target is null||!StockBand.Valid(safety,minimum.Value,target.Value,maximum))
        {
            TempData["Error"]=StockBand.Help;
            return RedirectToAction(nameof(Index),new{warehouseId});
        }
        if(!await StockBand.Installed(db,ct)||!await db.Products.AnyAsync(p=>p.ProductId==productId&&p.IsActive,ct)
            ||!await db.Warehouses.AnyAsync(w=>w.WarehouseId==warehouseId&&w.IsActive,ct))return NotFound();
        int actor=int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        if(await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.SourcingActions') IS NOT NULL").AnyAsync(ct))
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.SourcingActions(WarehouseId,ProductId,Kind,Actor,Reason,Minimum,Target,Enabled,PreviousMinimum,PreviousTarget,PreviousEnabled,Accepted,DecidedAt,DecidedBy,Safety,Maximum,PreviousSafety,PreviousMaximum)
                SELECT {warehouseId},{productId},'RULE',{actor},N'Quản lý cập nhật trực tiếp',{minimum},{target},{enabled},s.Minimum,s.Target,s.Enabled,1,SYSUTCDATETIME(),{actor},{safety},{maximum},b.Safety,b.Maximum
                FROM dbo.WarehouseSupply s JOIN dbo.StockBands b ON s.WarehouseId=b.WarehouseId AND s.ProductId=b.ProductId
                WHERE s.WarehouseId={warehouseId} AND s.ProductId={productId}
                """,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.WarehouseSupplyRules WITH(UPDLOCK,HOLDLOCK) SET Minimum={minimum},Target={target},Safety={safety},Maximum={maximum},Enabled={enabled},
                UpdatedBy={actor},UpdatedAt=SYSUTCDATETIME() WHERE WarehouseId={warehouseId} AND ProductId={productId};
            IF @@ROWCOUNT=0 INSERT dbo.WarehouseSupplyRules(WarehouseId,ProductId,Minimum,Target,Enabled,UpdatedBy,Safety,Maximum)
                VALUES({warehouseId},{productId},{minimum},{target},{enabled},{actor},{safety},{maximum});
            """,ct);
        await tx.CommitAsync(ct);
        TempData["Success"]="Đã lưu ngưỡng bổ sung của kho.";
        return RedirectToAction(nameof(Index),new{warehouseId});
    }
}
