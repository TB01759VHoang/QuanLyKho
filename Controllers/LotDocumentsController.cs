using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy=Access.WarehouseRead),ServiceFilter(typeof(DocumentLotHttpGate)),ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class LotDocumentsController(WarehouseDbContext db,LotReceiptDraftService receipts,LotExportDraftService exports,
    LotCountDraftService counts,ILogger<LotDocumentsController> logger):Controller
{
    [HttpGet,Authorize(Policy=Access.PurchaseRead),Authorize(Policy=Access.Inspect)]
    public Task<IActionResult> Receipt(int id,CancellationToken ct)=>Read(async()=>
    {
        var preview=await receipts.PreviewAsync(User,id,ct);
        return View(new LotReceiptPage(id,preview,await ProductLabels(preview.Sources.Lines.Select(x=>x.ProductId),ct)));
    });

    [HttpPost,Authorize(Policy=Access.PurchaseRead),Authorize(Policy=Access.Inspect),RequestSizeLimit(131072),RequestFormLimits(ValueCountLimit=4096)]
    public Task<IActionResult> SaveReceipt(int id,LotReceiptForm form,CancellationToken ct)=>Write(async()=>
    {
        if(form.Lines is null||form.Lines.Any(x=>x is null))return InvalidForm();
        await receipts.SaveAsync(User,form.RequestId,id,form.ExpectedRevision,form.InspectionId,form.Lines,ct);
        TempData["LotSuccess"]="Đã lưu phân bổ lô theo biên bản kiểm hàng. Tồn kho chưa thay đổi.";
        return RedirectToAction(nameof(Receipt),new{id});
    });

    [HttpGet,Authorize(Policy=Access.SalesRead),Authorize(Policy=Access.Export)]
    public Task<IActionResult> Export(int id,CancellationToken ct)=>Read(async()=>
    {
        var preview=await exports.PreviewAsync(User,id,ct);
        int[] lotIds=preview.Plan.SuggestedPicks.Select(x=>x.LotId).Distinct().ToArray();
        var lots=await LotLabels(lotIds,ct);
        return View(new LotExportPage(id,preview,await ProductLabels(preview.Plan.SuggestedPicks.Select(x=>x.ProductId),ct),
            await LocationLabels(preview.Plan.SuggestedPicks.Select(x=>x.LocationId),ct),lots));
    });

    [HttpPost,Authorize(Policy=Access.SalesRead),Authorize(Policy=Access.Export),RequestSizeLimit(16384)]
    public Task<IActionResult> SaveExport(int id,LotCommandForm form,CancellationToken ct)=>Write(async()=>
    {
        await exports.SaveAsync(User,form.RequestId,id,form.ExpectedRevision,form.SourceVersion,form.PolicyVersion,ct);
        TempData["LotSuccess"]="Đã lưu phân bổ xuất theo thứ tự lấy hàng hiện tại. Tồn kho chưa thay đổi.";
        return RedirectToAction(nameof(Export),new{id});
    });

    [HttpGet,Authorize(Policy=Access.Count)]
    public Task<IActionResult> Count(int id,CancellationToken ct)=>Read(async()=>
    {
        var preview=await counts.PreviewAsync(User,id,ct);
        return View(new LotCountPage(id,preview,await ProductLabels(preview.Snapshot.Cells.Select(x=>x.ProductId),ct),
            await LocationLabels(preview.Snapshot.Cells.Select(x=>x.LocationId),ct)));
    });

    [HttpPost,Authorize(Policy=Access.Count),RequestSizeLimit(16384)]
    public Task<IActionResult> CaptureCount(int id,LotCommandForm form,CancellationToken ct)=>Write(async()=>
    {
        await counts.CaptureAsync(User,form.RequestId,id,form.SourceVersion,form.PolicyVersion,form.WarehouseDate,ct);
        TempData["LotSuccess"]="Đã chụp tồn cho phiên đếm. Hãy đối chiếu từng ô và từng lô.";
        return RedirectToAction(nameof(Count),new{id});
    });

    [HttpPost,Authorize(Policy=Access.Count),RequestSizeLimit(131072),RequestFormLimits(ValueCountLimit=2048)]
    public Task<IActionResult> SaveCount(int id,LotCountRoundForm form,CancellationToken ct)=>Write(async()=>
    {
        if(form.Lines is null||form.Lines.Any(x=>x is null))return InvalidForm();
        await counts.SaveRoundAsync(User,form.RequestId,id,form.DetailId,form.Round,form.ExpectedRevision,
            form.SourceVersion,form.PolicyVersion,form.WarehouseDate,form.Lines,ct);
        TempData["LotSuccess"]="Đã lưu lượt đếm của ô. Tồn kho chưa thay đổi.";
        return RedirectToAction(nameof(Count),new{id});
    });

    [HttpGet,Authorize(Policy=Access.ApproveCount)]
    public Task<IActionResult> ReviewCount(int id,CancellationToken ct)=>Read(async()=>
    {
        var preview=await counts.PreviewApprovalAsync(User,id,ct);
        int[] products=preview.Plan.Cells.Select(x=>x.ProductId).Distinct().ToArray();
        int[] locations=preview.Plan.Cells.Select(x=>x.LocationId).Distinct().ToArray();
        int[] lotIds=preview.Plan.Lots.Deltas.Select(x=>x.LotId).Distinct().ToArray();
        var lots=await LotLabels(lotIds,ct);
        return View(new LotCountReviewPage(id,preview,await ProductLabels(products,ct),await LocationLabels(locations,ct),lots));
    });

    [HttpPost,Authorize(Policy=Access.ApproveCount),RequestSizeLimit(16384)]
    public Task<IActionResult> ApproveCount(int id,LotCountApproveForm form,CancellationToken ct)=>Write(async()=>
    {
        var result=await counts.ApproveAsync(User,form.RequestId,id,form.ExpectedRevision,form.SourceVersion,form.ReviewVersion,
            form.PolicyVersion,form.WarehouseDate,form.Reason,ct);
        TempData["Success"]=result.ClosedWithoutPosting?"Kiểm kê khớp và đã đóng phiên.":"Đã duyệt kiểm kê. Phiếu điều chỉnh đang chờ ghi sổ.";
        return RedirectToAction("Details","Counts",new{id});
    });

    private Task<Dictionary<int,string>> ProductLabels(IEnumerable<int> values,CancellationToken ct)
    {int[] ids=values.Distinct().ToArray();return db.Products.Where(x=>ids.Contains(x.ProductId)).ToDictionaryAsync(x=>x.ProductId,x=>x.ProductCode+" · "+x.ProductName,ct);}
    private Task<Dictionary<int,string>> LocationLabels(IEnumerable<int> values,CancellationToken ct)
    {int[] ids=values.Distinct().ToArray();return db.WarehouseLocations.Where(x=>ids.Contains(x.LocationId)).ToDictionaryAsync(x=>x.LocationId,x=>x.LocationCode,ct);}
    private sealed record LotIdentity(int LotId,string LotCode);
    private Task<Dictionary<int,string>> LotLabels(IEnumerable<int> values,CancellationToken ct)
    {int[] ids=values.Distinct().ToArray();return db.Database.SqlQuery<LotIdentity>($"SELECT LotId,LotCode FROM dbo.InventoryLots")
        .Where(x=>ids.Contains(x.LotId)).ToDictionaryAsync(x=>x.LotId,x=>x.LotCode,ct);}
    private IActionResult InvalidForm()=>Failure("Dữ liệu chưa hợp lệ. Tải lại phiếu và kiểm tra các trường bắt buộc, ngày và số lượng.",400);
    private IActionResult Failure(string message,int status=409){Response.StatusCode=status;return View("Failure",message);}
    private async Task<IActionResult> Write(Func<Task<IActionResult>> action)
    {if(!ModelState.IsValid)return InvalidForm();return await Read(action);}
    private async Task<IActionResult> Read(Func<Task<IActionResult>> action)
    {
        try{return await action();}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception error)when(error is LotReceiptValidationException or LotExportValidationException or LotCountValidationException)
        {return Failure(error.Message);}
        catch(Exception error)when(error is not OperationCanceledException)
        {
            logger.LogError(error,"Lot document action failed for {Path}",Request.Path);
            return Failure("Chưa xác nhận được kết quả. Mở lại chứng từ và kiểm tra bản đã lưu hoặc lịch sử ghi sổ trước khi thực hiện tiếp.");
        }
    }
}
