using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class ImportsController
{
    [HttpPost,Authorize(Policy=Access.Receive)]
    public async Task<IActionResult> Split(int id,int detailId,decimal quantity,decimal expected,CancellationToken ct)
    {
        if(!ModelState.IsValid||!InputNumbers.IsWhole(quantity)||quantity<1||!TryEmployee(out var employee)
           ||!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out var actor))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var source=await db.ImportReceipts.FromSqlInterpolated($"SELECT * FROM dbo.ImportReceipts WITH(UPDLOCK,HOLDLOCK) WHERE ImportId={id}").SingleOrDefaultAsync(ct);
        if(source==null)return NotFound();
        if(!Access.CanAccess(User,source.WarehouseId))return Forbid();
        var lines=await db.ImportDetails.Where(d=>d.ImportId==id).ToListAsync(ct);
        var selected=lines.SingleOrDefault(l=>l.ImportDetailId==detailId);
        if(source.Status!="CHECKING"||selected==null||selected.Quantity!=expected||quantity>selected.Quantity||
            lines.Count==1&&quantity==selected.Quantity||await db.ImportChecks.AnyAsync(c=>c.ImportId==id,ct)||
            await db.StockPostings.AnyAsync(p=>p.ImportId==id,ct))
            return Conflict("Chỉ tách lượng còn trên phiếu chưa kiểm và phải để lại ít nhất một dòng.");
        if(await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.ProductLotSettings') IS NOT NULL").AnyAsync(ct)
            &&await db.Database.SqlQuery<int>($"SELECT ProductId AS Value FROM dbo.ProductLotSettings WHERE ProductId={selected.ProductId} AND TrackingEnabled=1").AnyAsync(ct))
            return Conflict("Sản phẩm quản lý theo lô cần tách bằng quy trình lô.");
        var urgent=new ImportReceipt{ImportCode=await new CodeGenerator(db).NextAsync("IN",ct),
            ImportDate=DateTime.UtcNow,CreatedBy=employee,WarehouseId=source.WarehouseId,PurchaseOrderId=source.PurchaseOrderId,SupplierId=source.SupplierId};
        var split=new ImportDetail{ProductId=selected.ProductId,PurchaseOrderId=selected.PurchaseOrderId,OrderDetailId=selected.OrderDetailId,
            LocationId=selected.LocationId,WarehouseId=selected.WarehouseId,Quantity=quantity,UnitCost=selected.UnitCost};
        if(quantity==selected.Quantity)db.ImportDetails.Remove(selected);else selected.Quantity-=quantity;
        db.ImportReceipts.Add(urgent);await db.SaveChangesAsync(ct);
        split.ImportId=urgent.ImportId;db.ImportDetails.Add(split);await db.SaveChangesAsync(ct);
        string reason=$"Tách {quantity:0} từ {source.ImportCode} sang {urgent.ImportCode} để kiểm trước.";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({actor},'SPLIT_RECEIPT','ImportReceipts',{id.ToString()},{reason},SYSUTCDATETIME()),
                  ({actor},'SPLIT_RECEIPT','ImportReceipts',{urgent.ImportId.ToString()},{reason},SYSUTCDATETIME())
            """,ct);
        await tx.CommitAsync(ct);
        TempData["Success"]=reason+" Chưa tăng tồn kho.";
        return RedirectToAction(nameof(Details),new{id=urgent.ImportId});
    }

    private Task<bool> NotesReady(CancellationToken ct)=>db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.InspectionNotes') IS NOT NULL").AnyAsync(ct);
    private int InspectorId=>int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
    [HttpGet]
    public async Task<IActionResult> Index(int? warehouseId,CancellationToken ct)
    {
        if(warehouseId.HasValue&&!Access.CanAccess(User,warehouseId.Value))return Forbid();
        if(!await SupplyPlanning.HasReceiptsAsync(db,ct))return RedirectToAction("Index","Purchases",new{warehouseId});
        int[] assigned=Access.AssignedWarehouses(User);
        var ids=await db.Warehouses.Where(w=>w.IsActive&&(!warehouseId.HasValue||w.WarehouseId==warehouseId)
            &&(User.IsInRole(Access.Admin)||assigned.Contains(w.WarehouseId))).Select(w=>w.WarehouseId).ToArrayAsync(ct);
        var tasks=await db.Database.SqlQueryRaw<InspectionTask>("""
            SELECT r.ImportId,r.ImportCode,b.WarehouseCode,b.WarehouseId,b.ProductCode,b.ProductName,b.UnitName,r.Quantity,
                CASE WHEN b.SalesDemand+b.DepartmentDemand>b.Available THEN b.SalesDemand+b.DepartmentDemand-b.Available ELSE 0 END Shortage,
                owner.UserName Owner
            FROM dbo.WaitingReceipts r JOIN dbo.WarehouseSupply b ON r.WarehouseId=b.WarehouseId AND r.ProductId=b.ProductId
            OUTER APPLY(SELECT TOP(1) u.UserName FROM dbo.ReceiptAssignments a JOIN dbo.Users u ON u.UserId=a.AssignedTo
               WHERE a.ImportId=r.ImportId ORDER BY a.AssignmentId DESC) owner
            """).Where(t=>ids.Contains(t.WarehouseId)).ToArrayAsync(ct);
        var people=Access.Can(User,Access.ApprovePurchase)?await db.Database.SqlQueryRaw<ReceiptInspector>("SELECT * FROM dbo.ReceiptInspectors")
            .Where(p=>ids.Contains(p.WarehouseId)).ToArrayAsync(ct):[];
        if(await NotesReady(ct))
            ViewData["Priority"]=await db.Database.SqlQueryRaw<ReceiptPriority>("SELECT * FROM dbo.ReceiptPriority")
                .Where(p=>ids.Contains(p.WarehouseId)).ToDictionaryAsync(p=>p.ImportId,ct);
        return View(new InspectionQueue(tasks,people));
    }

    [HttpPost,Authorize(Policy=Access.ApprovePurchase)]
    public async Task<IActionResult> Assign(int id,int inspector,CancellationToken ct)
    {
        if(!int.TryParse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value,out int actor))return Forbid();
        var receipt=await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(i=>i.ImportId==id,ct);
        if(receipt==null||!Access.CanAccess(User,receipt.WarehouseId)||!await SupplyPlanning.HasReceiptsAsync(db,ct))return Forbid();
        int result=await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ReceiptAssignments(ImportId,AssignedTo,AssignedBy)
            SELECT i.ImportId,r.UserId,{actor} FROM dbo.ImportReceipts i JOIN dbo.ReceiptInspectors r ON r.WarehouseId=i.WarehouseId
            WHERE i.Status='CHECKING' AND i.ImportId={id} AND r.UserId={inspector}
            """,ct);
        if(result!=1)return BadRequest();
        TempData["Success"]="Đã phân công kiểm hàng.";
        return RedirectToAction(nameof(Index),new{warehouseId=receipt.WarehouseId});
    }
}
