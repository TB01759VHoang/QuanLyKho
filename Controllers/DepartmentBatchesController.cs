using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using QuanLyKho.Data;

namespace QuanLyKho.Controllers;

[Authorize(Policy=Access.DepartmentIssue),ServiceFilter(typeof(DepartmentRequestGate))]
[ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
public sealed class DepartmentBatchesController(DepartmentRequestService service):Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(int? warehouseId,Guid? batchId,CancellationToken ct,string policy="fifo")
    {
        if(!ModelState.IsValid)return BadRequest();
        try{return View(await service.ScreenAsync(User,warehouseId,policy,batchId,ct));}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e)
        {
            TempData["Error"]=e.Message;
            return RedirectToAction("Index","DepartmentRequests");
        }
    }

    [HttpPost]
    public Task<IActionResult> Pick(int warehouseId,string policy,string digest,CancellationToken ct)=>
        Run(warehouseId,()=>service.StartBatchAsync(User,warehouseId,policy,digest,ct));

    [HttpPost]
    public Task<IActionResult> HandOver(int warehouseId,Guid batchId,int receiver,int last,string tray,decimal[] taken,CancellationToken ct)=>
        Run(warehouseId,async()=>{
            await service.HandOverAsync(User,warehouseId,batchId,receiver,last,tray,taken,ct);
            TempData["Success"]="Đã lưu khay và người phụ trách. Đối chiếu lại trước khi ghi sổ.";
            return batchId;
        });

    [HttpPost]
    public Task<IActionResult> Finish(int warehouseId,Guid batchId,string intent,bool counted,CancellationToken ct,bool trayReturned=false)=>
        Run(warehouseId,async()=>{
            if(intent!="cancel"&&(intent!="post"||!counted))throw new DepartmentRequestException("Hãy kiểm đếm trước khi xác nhận.");
            await service.FinishBatchAsync(User,warehouseId,batchId,intent=="cancel",ct,trayReturned);
            TempData["Success"]=intent=="cancel"?"Đã bỏ đợt và giải phóng hàng.":"Đã ghi sổ đợt xuất. Người nhận xác nhận từng phiếu riêng.";
            return batchId;
        });

    [HttpPost,Authorize(Policy=Access.DepartmentWarehouseApprove)]
    public Task<IActionResult> Priority(int warehouseId,int requestId,string reason,bool clear,CancellationToken ct)=>
        Run(warehouseId,async()=>{
            await service.PriorityAsync(User,requestId,reason,clear,ct);
            TempData["Success"]=clear?"Đã bỏ mức khẩn.":"Đã xác nhận khẩn trong 8 giờ. Chọn ưu tiên khẩn để xem phân bổ.";
            return Guid.Empty;
        });

    private async Task<IActionResult> Run(int warehouseId,Func<Task<Guid>> work)
    {
        if(!ModelState.IsValid||warehouseId<=0)return BadRequest();
        try{
            Guid id=await work();
            if(id!=Guid.Empty)return RedirectToAction(nameof(Index),new{warehouseId,batchId=id});
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){TempData["Error"]=e.Message;}
        catch(SqlException e)when(e.Number is 1205 or -2 or >=52800 and <=53299)
        {
            TempData["Error"]="Kho đang bận hoặc dữ liệu đã thay đổi. Kiểm tra trạng thái đợt trước khi thử lại.";
        }
        return RedirectToAction(nameof(Index),new{warehouseId});
    }
}
