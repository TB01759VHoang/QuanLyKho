using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy=Access.DepartmentRead),ServiceFilter(typeof(DepartmentRequestGate))]
public sealed partial class DepartmentRequestsController(WarehouseDbContext db,DepartmentRequestService service):Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(string? status,int page=1,CancellationToken ct=default,bool work=false,int? warehouseId=null,string? search=null,bool own=false)
    {
        if(Access.Can(User,Access.DepartmentCreate)&&await service.HasDecisions(ct))ViewData["Shared"]=await SharedLines().ToArrayAsync(ct);
        if(Access.Can(User,Access.DepartmentWarehouseApprove))ViewData["Metrics"]=await HasMetrics(ct);
        ViewData["ShiftWarnings"]=await service.ShiftWarningsAsync(User,ct);
        var query=work?await service.WorkAsync(User,ct):await service.VisibleAsync(User,ct);
        ViewData["Own"]=own;
        if(own){
            int userId=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
            query=query.Where(r=>r.CreatedByUserId==userId);
        }
        if(warehouseId.HasValue)query=query.Where(r=>r.WarehouseId==warehouseId);
        if(status=="REVISION")query=query.Where(r=>r.Status=="DRAFT"&&db.DepartmentRequestEvents.Any(e=>e.RequestId==r.RequestId&&e.Action=="REVISION"));
        else if(!string.IsNullOrWhiteSpace(status))query=query.Where(r=>r.Status==status);
        search=search?.Trim();
        if(!string.IsNullOrEmpty(search))query=query.Where(r=>r.RequestCode.Contains(search)||r.Purpose.Contains(search));
        var filter=new ListFilter{Page=page,Status=status,Search=search,WarehouseId=warehouseId};
        ViewData["Work"]=work;
        var rows=from r in query join d in db.Departments on r.DepartmentId equals d.DepartmentId join w in db.Warehouses on r.WarehouseId equals w.WarehouseId
            orderby (work?r.CreatedAt:DateTime.MinValue),r.RequestId descending select new DepartmentRequestSummary(r.RequestId,r.RequestCode,d.DepartmentName,w.WarehouseName,r.Purpose,r.Status=="DRAFT"&&db.DepartmentRequestEvents.Any(e=>e.RequestId==r.RequestId&&e.Action=="REVISION")?"REVISION":r.Status,r.CreatedAt);
        return View(await ListQuery.PageAsync(rows,filter,ct));
    }
    [HttpGet,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Copy(int id,CancellationToken ct)
    {
        var form=await service.CopyAsync(User,id,ct);
        if(form==null)return NotFound();
        ViewData["Copy"]=true;
        return View("Create",form);
    }
    [HttpGet,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Create(CancellationToken ct)
    {
        var form=await service.PopulateAsync(new(),ct);
        if(form.Warehouses.Count==1&&int.TryParse(form.Warehouses[0].Value,out var id))form.WarehouseId=id;
        return View(form);
    }
    [HttpPost,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Create(DepartmentRequestForm form,string intent,CancellationToken ct)
    {
        if(!ModelState.IsValid)return View(await service.PopulateAsync(form,ct));
        try{return RedirectToAction(nameof(Details),new{id=await service.CreateAsync(User,form,intent=="submit",ct)});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){ModelState.AddModelError("",e.Message);return View(await service.PopulateAsync(form,ct));}
    }
    [HttpGet,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Edit(int id,CancellationToken ct)
    {
        try
        {
            var form=await service.EditableAsync(User,id,ct);
            if(form is null)return NotFound();
            ViewData["Editing"]=true;return View("Create",form);
        }
        catch(UnauthorizedAccessException){return Forbid();}
    }
    [HttpPost,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Edit(int id,DepartmentRequestForm form,string intent,CancellationToken ct)
    {
        try
        {
            // Authorization is checked even when validation fails.
            var original=await service.EditableAsync(User,id,ct);
            if(original is null)return NotFound();
            form.Review=original.Review;
            if(ModelState.IsValid)
            {
                await service.EditAsync(User,id,form,intent=="submit",ct);
                TempData["Success"]="Đã cập nhật yêu cầu.";return RedirectToAction(nameof(Details),new{id});
            }
        }
        catch(UnauthorizedAccessException){return Forbid();}
        catch(Exception e)when(e is DepartmentRequestException or DbUpdateConcurrencyException)
        {ModelState.AddModelError("",e is DepartmentRequestException?e.Message:"Yêu cầu đã đổi; hãy tải lại trang.");}
        ViewData["Editing"]=true;return View("Create",await service.PopulateAsync(form,ct));
    }
    [Microsoft.AspNetCore.RateLimiting.EnableRateLimiting("availability")]
    [HttpPost,Authorize(Policy=Access.DepartmentCreate),ResponseCache(Location=ResponseCacheLocation.None,NoStore=true)]
    public async Task<IActionResult> CheckShortages(int warehouseId,List<DepartmentLineInput>? lines,CancellationToken ct)
    {
        if(!ModelState.IsValid)return BadRequest();
        try{return Json(new{shortageProductIds=await service.CheckShortagesAsync(User,warehouseId,lines??[],ct)});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){return BadRequest(new{message=e.Message});}
    }
    [HttpGet]
    public async Task<IActionResult> Details(int id,CancellationToken ct,Guid? attempt=null)
    {
        var model=await service.DetailsAsync(User,id,Guid.NewGuid(),ct);
        if(model==null)return NotFound();
        if(await WorkDesk.Ready(db,ct)){
            ViewData["Reviewer"]=await db.Database.SqlQuery<string>($"""
                SELECT u.UserName AS Value FROM dbo.WorkRouting r JOIN dbo.Users u ON r.UserId=u.UserId
                WHERE r.RequestId={id} AND r.PriorityNo=1
                """).FirstOrDefaultAsync(ct);
            ViewData["Blocked"]=await db.DepartmentRequestEvents.Where(e=>e.RequestId==id).OrderByDescending(e=>e.EventId)
                .Select(e=>e.Action).FirstOrDefaultAsync(ct)=="BLOCKED";
        }
        if(attempt.HasValue&&Access.Can(User,Access.DepartmentIssue))
        {
            var receipt=await MyReceipts().SingleOrDefaultAsync(r=>r.RequestId==id&&r.Attempt==attempt.Value,ct);
            if(receipt!=null)ViewData["Recovered"]=receipt.PostingId;
            else
            {
                ViewData["PendingAttempt"]=attempt.Value;
                model=await service.DetailsAsync(User,id,attempt.Value,ct);
                if(model==null)return NotFound();
            }
        }
        if((model.CanDepartmentApprove||model.CanWarehouseApprove)&&await CanClaim(ct))
            ViewData["Discussing"]=await db.Database.SqlQuery<string>($"""
                SELECT u.UserName AS Value FROM dbo.ReadAssignments a JOIN dbo.Users u ON a.Actor=u.UserId
                JOIN dbo.ReviewerWork w ON w.UserId=a.Actor AND w.RequestId=a.RequestId
                WHERE a.RequestId={id} AND a.Stage={model.Request.Status} AND a.ClaimedAt>DATEADD(minute,-30,SYSUTCDATETIME())
                    AND NOT EXISTS(SELECT 1 FROM dbo.DepartmentRequestEvents e WHERE e.RequestId=a.RequestId AND e.CreatedAt>a.ClaimedAt)
                """).SingleOrDefaultAsync(ct)??"";
        if(User.IsInRole(Access.Admin)&&await HasMetrics(ct))
            ViewData["Sample"]=await db.Database.SqlQuery<int>($"SELECT RequestId AS Value FROM dbo.RequestSamples WHERE RequestId={id}").AnyAsync(ct);
        if(await service.HasDecisions(ct))
        {
            if(model.Issues.Count>0)ViewData["ReceiptActions"]=await service.ActionsFor(id,ct);
            if(model.CanCopy)ViewData["Readers"]=await Readers(id).ToArrayAsync(ct);
        }
        ViewData["Unsent"]=TempData[NoteKey(id)];
        return View(model);
    }
    [HttpPost]
    public async Task<IActionResult> Transition(int id,string? version,string step,string? note,CancellationToken ct,int? targetProductId=null,string? kind=null,ReviewInput[]? review=null)
    {
        if(!ModelState.IsValid){TempData["Error"]="Kiểm tra số lượng và hướng dẫn từng dòng.";return RedirectToAction(nameof(Details),new{id});}
        try{await service.TransitionAsync(User,id,version,step,note,ct,targetProductId,kind,review);TempData["Success"]="Đã cập nhật yêu cầu.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(SqlException e)when(e.Number==1205)
        {
            TempData["Error"]="Phiếu đang được xử lý ở phiên khác. Kiểm tra lịch sử trước khi thử lại.";
            if(!string.IsNullOrWhiteSpace(note))TempData[NoteKey(id)]=note[..Math.Min(500,note.Length)];
        }
        catch(Exception e)when(e is DepartmentRequestException or DbUpdateConcurrencyException)
        {
            TempData["Error"]=e is DepartmentRequestException?e.Message:"Yêu cầu đã đổi. Hãy tải lại trang.";
            if(!string.IsNullOrWhiteSpace(note))TempData[NoteKey(id)]=note[..Math.Min(500,note.Length)];
        }
        return RedirectToAction(nameof(Details),new{id});
    }
    [HttpPost]
    public async Task<IActionResult> Receive(int id,int issueId,CancellationToken ct)
    {
        try{await service.AcknowledgeAsync(User,id,issueId,ct);TempData["Success"]="Đã xác nhận nhận hàng.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Details),new{id});
    }
    [HttpPost,Authorize(Policy=Access.DepartmentIssue)]
    public async Task<IActionResult> Issue(int id,Guid requestId,List<DepartmentIssueInput>? lines,CancellationToken ct,string scanMode="auto")
    {
        if(scanMode is not ("auto" or "manual" or "scan"))return BadRequest();
        if(scanMode=="scan"&&lines?.Any(l=>l.Quantity>0&&(string.IsNullOrWhiteSpace(l.ScannedProduct)||string.IsNullOrWhiteSpace(l.ScannedLocation)))==true)
            ModelState.AddModelError("","Quét đầy đủ mã hàng và mã ô cho tất cả dòng có cấp.");
        if (!ModelState.IsValid)
        {
            var invalid = await service.DetailsAsync(User,id,requestId,ct);
            return invalid is null ? NotFound() : View("Details",invalid);
        }
        try{await service.IssueAsync(User,id,requestId,lines??[],ct);TempData["Success"]="Đã ghi sổ lượng thực cấp. Phần chưa cấp vẫn tiếp tục chờ.";return RedirectToAction(nameof(Details),new{id});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){ModelState.AddModelError("",e.Message);}
        catch(SqlException e)when(e.Number is >=52803 and <=52814 or 51121 or 53201 or 53202 or 1205)
        {ModelState.AddModelError("",e.Number switch{52811=>"Không đủ tồn thực tế tại ô đã chọn. Chỉ cấp phần đang có; phần còn lại tiếp tục chờ.",53201 or 53202=>"Đã có đợt nhận soạn. Hãy kiểm tra đợt xuất tự động.",52812 or 51121=>"Hàng đang được giữ cho cam kết khác; chưa được cấp phần này.",52806=>"Mã lần cấp đã dùng với nội dung khác. Tải lại để kiểm tra lịch sử.",52809=>"SKU đang theo dõi lô chưa hỗ trợ xuất nội bộ; chưa thay đổi tồn.",_=>"Phiếu hoặc số lượng không còn hợp lệ. Tải lại và kiểm tra trước khi cấp."});}
        // Preserve the GUID after a rejected attempt; no automatic retry or posting.
        var model=await service.DetailsAsync(User,id,requestId,ct);return model is null?NotFound():View("Details",model);
    }
    [HttpGet]
    public IActionResult Shortages()=>View();
    [HttpGet]
    public async Task<IActionResult> Posting(long id,CancellationToken ct)
    {
        var ids=await db.Database.SqlQuery<int>($"SELECT d.DepartmentRequestId AS Value FROM dbo.DepartmentIssues d JOIN dbo.StockPostings p ON p.DepartmentIssueId=d.IssueId WHERE p.PostingId={id}").ToArrayAsync(ct);
        if(ids.Length!=1)return NotFound();
        var visible=await service.VisibleAsync(User,ct);
        return await visible.AnyAsync(r=>r.RequestId==ids[0],ct)?RedirectToAction(nameof(Details),new{id=ids[0]}):NotFound();
    }
    [HttpGet,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> Departments(CancellationToken ct)=>View(await service.RosterAsync(ct));

    [HttpPost,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> Delegate(int department,int reviewer,int days,string? reason,long? revoke,CancellationToken ct)
    {
        try{await service.DelegateAsync(User,department,reviewer,days,reason,revoke,ct);TempData["Success"]="Đã cập nhật phân công.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Departments));
    }

    [HttpPost,RequestSizeLimit(2300000)]
    public async Task<IActionResult> Investigate(int id,int issue,int line,decimal? actual,string? reason,string intent,int? caseId,CancellationToken ct,string decision="VERIFIED",IFormFile? photo=null)
    {
        if(!ModelState.IsValid)return BadRequest();
        ReceiptPhoto? evidence=null;
        if(photo!=null)
        {
            if(intent!="report"||photo.Length is <8 or >2097152)return BadRequest("Ảnh tối đa 2 MB.");
            using var buffer=new MemoryStream();
            await photo.CopyToAsync(buffer,ct);
            byte[] bytes=buffer.ToArray();
            string? ext=bytes.AsSpan().StartsWith(new byte[]{137,80,78,71,13,10,26,10})?"png":
                bytes.AsSpan().StartsWith(new byte[]{255,216,255})&&bytes.AsSpan().EndsWith(new byte[]{255,217})?"jpg":null;
            if(ext==null)return BadRequest("Chọn ảnh JPEG hoặc PNG.");
            evidence=new(bytes,ext);
        }
        try{await service.InvestigateAsync(User,id,issue,line,actual,reason,intent,caseId,ct,decision,evidence);TempData["Success"]="Đã lưu đối soát. Sổ kho giữ nguyên.";}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){TempData["Error"]=e.Message;}
        return RedirectToAction(nameof(Details),new{id});
    }
    [HttpPost,Authorize(Roles=Access.Admin)]
    public async Task<IActionResult> AddDepartment(string? name,CancellationToken ct)
    {
        name=name?.Trim();
        if(string.IsNullOrEmpty(name)||name.Length>100){TempData["Error"]="Nhập tên phòng ban từ 1–100 ký tự.";return RedirectToAction(nameof(Departments));}
        db.Departments.Add(new(){DepartmentName=name});
        try{await db.SaveChangesAsync(ct);TempData["Success"]="Đã thêm phòng ban. Gắn phòng ban và role cho tài khoản tại Quản trị tài khoản.";}
        catch(DbUpdateException e)when(DocumentRules.IsConflict(e)){TempData["Error"]="Tên phòng ban đã tồn tại.";}
        return RedirectToAction(nameof(Departments));
    }
}
