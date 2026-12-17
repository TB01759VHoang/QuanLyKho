using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy=Access.WarehouseRead),ServiceFilter(typeof(CountShortageGate))]
public sealed class CountShortagesController(WarehouseDbContext db,CountShortageWorkflow workflow) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter,CancellationToken ct)
    {
        if(filter.WarehouseId.HasValue&&!Access.CanAccess(User,filter.WarehouseId.Value)) return Forbid();
        await ListQuery.PrepareAsync(db,User,filter,CountShortageLabels.Statuses.Keys.ToArray(),ct);
        var query=db.CountShortageCases.AsNoTracking();
        if(!User.IsInRole(Access.Admin))
        { int[] assigned=Access.AssignedWarehouses(User); query=query.Where(c=>assigned.Contains(c.WarehouseId)); }
        if(filter.WarehouseId.HasValue) query=query.Where(c=>c.WarehouseId==filter.WarehouseId);
        if(!string.IsNullOrWhiteSpace(filter.Status)) query=query.Where(c=>c.Status==filter.Status);
        if(!string.IsNullOrWhiteSpace(filter.Search)) query=query.Where(c=>c.CaseCode.Contains(filter.Search)||db.StockChecks.Any(s=>s.StockCheckId==c.StockCheckId&&s.CheckCode.Contains(filter.Search)));
        if(filter.From.HasValue) query=query.Where(c=>c.CreatedAt>=filter.From.Value.ToDateTime(TimeOnly.MinValue));
        if(filter.To.HasValue) query=query.Where(c=>c.CreatedAt<=filter.To.Value.ToDateTime(TimeOnly.MaxValue));
        var rows=from c in query join s in db.StockChecks on c.StockCheckId equals s.StockCheckId
            join w in db.Warehouses on c.WarehouseId equals w.WarehouseId
            join e in db.Employees on c.AssignedTo equals (int?)e.EmployeeId into owners from owner in owners.DefaultIfEmpty()
            orderby c.CaseId descending select new CountShortageListRow(c.CaseId,c.CaseCode,c.StockCheckId,s.CheckCode,w.WarehouseName,c.Status,c.CreatedAt,owner==null?null:owner.FullName);
        return View(await ListQuery.PageAsync(rows,filter,ct));
    }
    [HttpGet]
    public async Task<IActionResult> Details(int id,CancellationToken ct)
    {
        try { var model=await workflow.DetailsAsync(User,id,ct); return model is null?NotFound():View(model); }
        catch(UnauthorizedAccessException) { return Forbid(); }
    }
    [HttpPost,Authorize(Policy=Access.Count)]
    public async Task<IActionResult> Open(int countId,CancellationToken ct)
    {
        try { return RedirectToAction(nameof(Details),new {id=await workflow.OpenAsync(User,countId,ct)}); }
        catch(UnauthorizedAccessException) { return Forbid(); }
        catch(CountShortageException e) { TempData["Error"]=e.Message; return RedirectToAction("Details","Counts",new {id=countId}); }
        catch(SqlException e) when(StockPostingService.IsUserConflict(e.Number))
        { TempData["Error"]=StockPostingService.MessageFor(e); return RedirectToAction("Details","Counts",new {id=countId}); }
    }
    [HttpPost,Authorize(Policy=Access.Count)]
    public async Task<IActionResult> Save(int id,CountShortageForm form,string? intent,CancellationToken ct)
    {
        try
        {
            if(ModelState.IsValid)
            {
                await workflow.SaveAsync(User,id,form,intent=="submit",ct);
                TempData["Success"]=intent=="submit"?"Đã gửi phương án cho quản lý duyệt.":"Đã lưu nội dung xác minh.";
                return RedirectToAction(nameof(Details),new {id});
            }
        }
        catch(UnauthorizedAccessException) { return Forbid(); }
        catch(Exception e) when(e is CountShortageException or DbUpdateConcurrencyException)
        { ModelState.AddModelError("",e is CountShortageException?e.Message:"Hồ sơ đã đổi. Hãy tải lại trang."); }
        catch(SqlException e) when(StockPostingService.IsUserConflict(e.Number))
        { ModelState.AddModelError("",StockPostingService.MessageFor(e)); }
        try { var model=await workflow.DetailsAsync(User,id,ct); return model is null?NotFound():View("Details",model with {Form=form}); }
        catch(UnauthorizedAccessException) { return Forbid(); }
    }
    [HttpPost]
    public async Task<IActionResult> Transition(int id,string? version,string? step,string? note,CancellationToken ct)
    {
        try { await workflow.TransitionAsync(User,id,version,step??"",note,ct); TempData["Success"]="Đã cập nhật hồ sơ xử lý thiếu."; }
        catch(UnauthorizedAccessException) { return Forbid(); }
        catch(Exception e) when(e is CountShortageException or DbUpdateConcurrencyException)
        { TempData["Error"]=e is CountShortageException?e.Message:"Hồ sơ đã đổi. Hãy tải lại trang."; }
        catch(SqlException e) when(StockPostingService.IsUserConflict(e.Number))
        { TempData["Error"]=StockPostingService.MessageFor(e); }
        return RedirectToAction(nameof(Details),new {id});
    }
}
