using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Mvc.Rendering;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class DepartmentRequestException(string message):Exception(message);

public sealed partial class DepartmentRequestService(WarehouseDbContext db)
{
    private sealed record Actor(int UserId,int? DepartmentId,int EmployeeId);
    private sealed record BinHold(int ProductId,int LocationId,decimal Quantity);
    private sealed record IssuedRow(int LineId,[property:System.ComponentModel.DataAnnotations.Schema.Column(TypeName="decimal(18,2)")] decimal Issued);
    private Task<bool> HasBinAlertsAsync(CancellationToken ct)=>db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.ProtectedBinQuantities') IS NOT NULL").AnyAsync(ct);
    private sealed record AvailabilityRow(int ProductId,[property:System.ComponentModel.DataAnnotations.Schema.Column(TypeName="decimal(18,2)")] decimal Available);
    private async Task<Actor> ActorAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        if(!int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier),out int id))throw new UnauthorizedAccessException();
        return await (from u in db.Users.AsNoTracking() join e in db.Employees on u.EmployeeId equals e.EmployeeId
            where u.UserId==id&&u.IsActive&&e.IsActive select new Actor(u.UserId,e.DepartmentId,e.EmployeeId)).SingleOrDefaultAsync(ct)
            ??throw new UnauthorizedAccessException();
    }
    public async Task<IQueryable<DepartmentRequest>> VisibleAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        var actor=await ActorAsync(user,ct);var query=db.DepartmentRequests.AsNoTracking();
        if(user.IsInRole(Access.Admin))return query;
        int department=actor.DepartmentId??-1;int[] warehouses=Access.AssignedWarehouses(user);
        bool warehouse=Access.Can(user,Access.DepartmentWarehouseApprove)||Access.Can(user,Access.DepartmentIssue);
        bool nativeHead=Access.Can(user,Access.DepartmentApprove);
        int[] review=await DepartmentsAsync(user,actor,ct);
        var assists=await AssistsAsync(user,ct);
        var mine=await OwnedAsync(actor.UserId,ct);
        int[] shifts=await ShiftsAsync(user,actor,ct);
        return query.Where(r=>(r.DepartmentId==department&&mine.Contains(r.RequestId))
            ||(assists.Contains(r.WarehouseId)&&(r.Status=="APPROVED"||r.Status=="PARTIALLY_ISSUED"))
            ||(shifts.Contains(r.WarehouseId)&&r.Status=="DEPARTMENT_APPROVED")
            || (review.Contains(r.DepartmentId)&&((r.DepartmentId==department&&nativeHead)||r.Status=="SUBMITTED")
                && (r.Status!="DRAFT"||db.DepartmentRequestEvents.Any(e=>e.RequestId==r.RequestId&&e.Action=="REVISION")))
            || (warehouse&&warehouses.Contains(r.WarehouseId)&&r.Status!="DRAFT"));
    }
    private async Task<int[]> TrackedProductsAsync(CancellationToken ct)
    {
        if(!await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.ProductLotSettings','U') IS NOT NULL").AnyAsync(ct))return [];
        return await db.Database.SqlQueryRaw<int>("SELECT ProductId AS Value FROM dbo.ProductLotSettings WHERE TrackingEnabled=1").ToArrayAsync(ct);
    }
    public async Task<DepartmentRequestForm> PopulateAsync(DepartmentRequestForm form,CancellationToken ct)
    {
        form.Warehouses=await db.Warehouses.Where(w=>w.IsActive).OrderBy(w=>w.WarehouseCode)
            .Select(w=>new SelectListItem(w.WarehouseCode+" · "+w.WarehouseName,w.WarehouseId.ToString())).ToArrayAsync(ct);
        var tracked=await TrackedProductsAsync(ct);
        form.ExcludesTracked=tracked.Length>0;
        var products=await(from p in db.Products join u in db.Units on p.UnitId equals u.UnitId where p.IsActive && !tracked.Contains(p.ProductId) orderby p.ProductCode
            select new{p.ProductId,Label=p.ProductCode+" · "+p.ProductName,u.UnitName}).ToArrayAsync(ct);
        form.Products=products.Select(p=>new SelectListItem(p.Label,p.ProductId.ToString())).ToArray();
        form.ProductUnits=products.ToDictionary(p=>p.ProductId,p=>p.UnitName);
        if(await OrderUnits.IsEnabledAsync(db,ct))
        {
            var packages=await (from c in db.Set<ProductUnitConversion>() join u in db.Units on c.UnitId equals u.UnitId
                where c.IsActive select new{c.ProductId,c.Factor,u.UnitName}).ToArrayAsync(ct);
            form.Conversions=packages.Where(p=>form.ProductUnits.ContainsKey(p.ProductId)).GroupBy(p=>p.ProductId)
                .ToDictionary(g=>g.Key,g=>string.Join(", ",g.Select(c=>$"1 {c.UnitName} = {c.Factor:0.##} {form.ProductUnits[g.Key]}")));
        }
        return form;
    }
    public async Task<int[]> CheckShortagesAsync(ClaimsPrincipal user,int warehouseId,IReadOnlyList<DepartmentLineInput> input,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentCreate))throw new UnauthorizedAccessException();
        var actor=await ActorAsync(user,ct);
        if(actor.DepartmentId is null)throw new UnauthorizedAccessException();
        if(input.Count>50||input.Any(l=>l.ProductId<0||l.Quantity<0||!InputNumbers.IsWhole(l.Quantity)))throw Invalid("Dòng yêu cầu không hợp lệ.");
        if(!await db.Warehouses.AnyAsync(w=>w.WarehouseId==warehouseId&&w.IsActive,ct))throw Invalid("Chọn kho cấp đang hoạt động.");
        var lines=input.Where(l=>l.ProductId>0&&l.Quantity>0).ToArray();
        if(await db.Products.CountAsync(p=>lines.Select(l=>l.ProductId).Contains(p.ProductId)&&p.IsActive,ct)!=lines.Select(l=>l.ProductId).Distinct().Count())
            throw Invalid("Sản phẩm không còn hoạt động.");
        if((await TrackedProductsAsync(ct)).Intersect(lines.Select(l=>l.ProductId)).Any())throw Invalid("Không thể cấp sản phẩm quản lý theo lô qua yêu cầu nội bộ.");
        return await ShortProductIdsAsync(warehouseId,lines,ct);
    }
    // Only product IDs leave this boundary; balances never enter the requester's view model or JSON.
    private async Task<int[]> ShortProductIdsAsync(int warehouseId,IReadOnlyList<DepartmentLineInput> input,CancellationToken ct)
    {
        var quantities=input.Where(l=>l.Quantity>0).GroupBy(l=>l.ProductId).ToDictionary(g=>g.Key,g=>g.Sum(l=>l.Quantity));
        if(quantities.Count==0)return [];
        int[] ids=quantities.Keys.ToArray();
        var available=await db.Database.SqlQuery<AvailabilityRow>($"SELECT ProductId,Available FROM dbo.SalesAvailability WHERE WarehouseId={warehouseId}")
            .Where(s=>ids.Contains(s.ProductId)).ToDictionaryAsync(s=>s.ProductId,s=>s.Available,ct);
        return quantities.Where(l=>l.Value>available.GetValueOrDefault(l.Key)).Select(l=>l.Key).ToArray();
    }
    public async Task<DepartmentRequestForm?> EditableAsync(ClaimsPrincipal user,int id,CancellationToken ct)
    {
        var actor=await ActorAsync(user,ct);
        var request=await db.DepartmentRequests.AsNoTracking().SingleOrDefaultAsync(r=>r.RequestId==id,ct);
        if(request is null)return null;
        if(!CanEdit(user,actor,request,await OwnerAsync(request,ct)))throw new UnauthorizedAccessException();
        var review=await ReviewAsync(id,ct);
        var options=await PreferencesAsync(id,ct);
        return await PopulateAsync(new(){NeededOn=options.NeededOn,Impact=options.Impact,WholeOnly=options.WholeOnly,AllowAlternative=options.AllowAlternative,Review=review,Explanation=review.FirstOrDefault()?.Explanation,WarehouseId=request.WarehouseId,Purpose=request.Purpose,Version=Convert.ToBase64String(request.Version),
            Lines=await db.DepartmentRequestLines.Where(l=>l.RequestId==id).OrderBy(l=>l.LineId).Select(l=>new DepartmentLineInput{ProductId=l.ProductId,Quantity=l.Quantity}).ToListAsync(ct)},ct);
    }
    public async Task EditAsync(ClaimsPrincipal user,int id,DepartmentRequestForm form,bool submit,CancellationToken ct)
    {
        var actor=await ActorAsync(user,ct);
        await using var transaction=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var request=await db.DepartmentRequests.FromSqlInterpolated($"SELECT * FROM dbo.DepartmentRequests WITH(UPDLOCK,HOLDLOCK) WHERE RequestId={id}").SingleOrDefaultAsync(ct)
            ??throw Invalid("Không tìm thấy yêu cầu.");
        if(!CanEdit(user,actor,request,await OwnerAsync(request,ct)))throw new UnauthorizedAccessException();
        RequireVersion(request,form.Version);
        var input=await ValidLinesAsync(form,ct);
        if(await HasDecisions(ct))
        {
            var limit=await Compensation(id,null).SingleOrDefaultAsync(ct);
            if(limit!=null&&(input.Length!=1||input[0].ProductId!=limit.ProductId||input[0].Quantity>limit.Quantity||form.WarehouseId!=limit.WarehouseId))
                throw Invalid("Phiếu cấp bù chỉ được giảm số lượng, giữ nguyên kho và sản phẩm đã xác minh.");
        }
        var old=await db.DepartmentRequestLines.Where(l=>l.RequestId==id).ToArrayAsync(ct);
        foreach(var line in old)
        {
            var updated=input.SingleOrDefault(l=>l.ProductId==line.ProductId);
            if(updated is null){db.DepartmentRequestLines.Remove(line);Event(id,actor.UserId,"EDITED",$"Bỏ sản phẩm #{line.ProductId}, số lượng cũ {line.Quantity:0.##}.");}
            else if(updated.Quantity!=line.Quantity){Event(id,actor.UserId,"EDITED",$"Sản phẩm #{line.ProductId}: số lượng yêu cầu từ {line.Quantity:0.##} thành {updated.Quantity:0.##}.");line.Quantity=updated.Quantity;}
        }
        foreach(var line in input.Where(l=>!old.Any(o=>o.ProductId==l.ProductId)))
        {db.DepartmentRequestLines.Add(new(){RequestId=id,ProductId=line.ProductId,Quantity=line.Quantity});Event(id,actor.UserId,"EDITED",$"Thêm sản phẩm #{line.ProductId}, số lượng yêu cầu {line.Quantity:0.##}.");}
        if(request.Purpose!=form.Purpose.Trim()||request.WarehouseId!=form.WarehouseId)Event(id,actor.UserId,"EDITED","Đã cập nhật kho cấp hoặc mục đích sử dụng.");
        if(request.WarehouseId!=form.WarehouseId&&await HasBatchesAsync(ct))
            await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.DepartmentQueueParts WHERE RequestId={id}",ct);
        request.Purpose=form.Purpose.Trim();request.WarehouseId=form.WarehouseId;
        db.Entry(request).Property(r=>r.Purpose).IsModified=true;
        // SQL freezes lines outside DRAFT: persist their edits before submitting, in the same transaction.
        await db.SaveChangesAsync(ct);
        await SavePreferencesAsync(id,form,ct);
        if(await ReviewsAsync(ct))
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentReviewContext SET Explanation={form.Explanation} WHERE EventId=(SELECT MAX(EventId) FROM dbo.DepartmentRequestEvents WHERE RequestId={id} AND Action='REVISION')",ct);
        if(submit&&!await HasReviewerAsync(request,ct)){submit=false;Event(id,actor.UserId,"BLOCKED",NoApprover);await db.SaveChangesAsync(ct);}
        if(submit){await CheckRevisionAsync(id,actor.UserId,form.Explanation,ct);request.Status="SUBMITTED";Event(id,actor.UserId,"SUBMITTED","Đã gửi trưởng phòng duyệt lại.");await db.SaveChangesAsync(ct);await QueueAsync(id,ct);}
        await transaction.CommitAsync(ct);
    }
    private static bool CanEdit(ClaimsPrincipal user,Actor actor,DepartmentRequest request,int owner)=>request.Status=="DRAFT"&&owner==actor.UserId&&request.DepartmentId==actor.DepartmentId&&Access.Can(user,Access.DepartmentCreate);
    private static void RequireVersion(DepartmentRequest request,string? version)
    {
        byte[] expected;
        try{expected=Convert.FromBase64String(version??"");}catch(FormatException){throw Invalid("Phiên bản yêu cầu không hợp lệ.");}
        if(!request.Version.AsSpan().SequenceEqual(expected))throw Invalid("Yêu cầu đã được xử lý ở phiên khác. Tải lại trang trước khi tiếp tục.");
    }
    private async Task<DepartmentLineInput[]> ValidLinesAsync(DepartmentRequestForm form,CancellationToken ct)
    {
        var lines=form.Lines.Where(l=>l.ProductId!=0||l.Quantity!=0).ToArray();
        if(lines.Length is <1 or >50||form.Lines.Count>50||lines.Any(l=>l.ProductId<=0||l.Quantity<=0||!InputNumbers.IsWhole(l.Quantity))
            ||lines.Select(l=>l.ProductId).Distinct().Count()!=lines.Length||string.IsNullOrWhiteSpace(form.Purpose)||form.Purpose.Trim().Length>500)
            throw Invalid("Chọn 1–50 sản phẩm không trùng; số lượng phải là số nguyên dương và cần có mục đích sử dụng.");
        if(!await db.Warehouses.AnyAsync(w=>w.WarehouseId==form.WarehouseId&&w.IsActive,ct)
            ||await db.Products.CountAsync(p=>lines.Select(l=>l.ProductId).Contains(p.ProductId)&&p.IsActive,ct)!=lines.Length)
            throw Invalid("Kho hoặc sản phẩm không còn hoạt động.");
        if((await TrackedProductsAsync(ct)).Intersect(lines.Select(l=>l.ProductId)).Any())throw Invalid("Không thể cấp sản phẩm quản lý theo lô qua yêu cầu nội bộ.");
        return lines;
    }
    public async Task<int> CreateAsync(ClaimsPrincipal user,DepartmentRequestForm form,bool submit,CancellationToken ct)
    {
        await using var transaction=await db.Database.BeginTransactionAsync(ct);
        int id=await CreateInsideAsync(user,form,submit,ct);
        await transaction.CommitAsync(ct);
        return id;
    }
    private async Task<int> CreateInsideAsync(ClaimsPrincipal user,DepartmentRequestForm form,bool submit,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentCreate))throw new UnauthorizedAccessException();
        var actor=await ActorAsync(user,ct);
        if(actor.DepartmentId is null)throw Invalid("Tài khoản chưa được gắn phòng ban. Liên hệ Admin phân công trước khi lập yêu cầu.");
        var lines=await ValidLinesAsync(form,ct);
        string payload=DraftVersion.For(actor.DepartmentId,form.WarehouseId,form.Purpose.Trim(),form.NeededOn,
            form.Impact,form.WholeOnly,form.AllowAlternative,submit,lines.OrderBy(l=>l.ProductId).Select(l=>new {l.ProductId,l.Quantity}));
        if(await OptionsAsync(ct))
        {
            if(form.Attempt==Guid.Empty)throw Invalid("Mở biểu mẫu mới để lấy mã lần gửi.");
            var past=await db.Database.SqlQuery<PreviousAttempt>($"""
                SELECT RequestId,Payload FROM dbo.RequestAttempts WITH(UPDLOCK,HOLDLOCK)
                WHERE Actor={actor.UserId} AND Attempt={form.Attempt}
                """).SingleOrDefaultAsync(ct);
            if(past!=null)
            {
                if(past.Payload!=payload)throw Invalid("Lần gửi đã lưu nội dung khác. Mở phiếu cũ hoặc lập yêu cầu mới.");
                return past.RequestId;
            }
        }
        long number=(await db.Database.SqlQuery<long>($"SELECT NEXT VALUE FOR dbo.DepartmentRequestSequence AS Value").ToArrayAsync(ct)).Single();
        var request=new DepartmentRequest{RequestCode="YCX-"+WarehouseTime.Today.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+"-"+number.ToString("D6",CultureInfo.InvariantCulture),
            DepartmentId=actor.DepartmentId.Value,WarehouseId=form.WarehouseId,CreatedByUserId=actor.UserId,Purpose=form.Purpose.Trim(),CreatedAt=DateTime.UtcNow};
        db.DepartmentRequests.Add(request);await db.SaveChangesAsync(ct);
        db.DepartmentRequestLines.AddRange(lines.Select(l=>new DepartmentRequestLine{RequestId=request.RequestId,ProductId=l.ProductId,Quantity=l.Quantity}));
        await db.SaveChangesAsync(ct);
        await SavePreferencesAsync(request.RequestId,form,ct);
        if(await OptionsAsync(ct))
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.RequestAttempts(Actor,Attempt,Payload,RequestId) VALUES({actor.UserId},{form.Attempt},{payload},{request.RequestId})",ct);
        Event(request.RequestId,actor.UserId,"CREATED","Đã lập yêu cầu xuất nội bộ.");
        if(submit&&!await HasReviewerAsync(request,ct)){submit=false;Event(request.RequestId,actor.UserId,"BLOCKED",NoApprover);}
        if(submit){request.Status="SUBMITTED";Event(request.RequestId,actor.UserId,"SUBMITTED","Đã gửi trưởng phòng duyệt.");}
        await db.SaveChangesAsync(ct);
        if(submit)await QueueAsync(request.RequestId,ct);
        return request.RequestId;
    }
    public async Task TransitionAsync(ClaimsPrincipal user,int id,string? version,string action,string? note,CancellationToken ct,int? targetProductId=null,string? kind=null,ReviewInput[]? review=null,bool bulk=false)
    {
        var actor=await ActorAsync(user,ct);
        await using var transaction=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var r=await db.DepartmentRequests.FromSqlInterpolated($"SELECT * FROM dbo.DepartmentRequests WITH(UPDLOCK,HOLDLOCK) WHERE RequestId={id}").SingleOrDefaultAsync(ct)
            ??throw Invalid("Không tìm thấy yêu cầu.");
        RequireVersion(r,version);
        if(bulk&&(action is not ("department" or "warehouse")||
            !await WorkDesk.BulkEligible(db,id,actor.UserId,ct)))
            throw Invalid("Phiếu cần xem riêng hoặc đã đổi người duyệt.");
        int owner=await OwnerAsync(r,ct);
        bool head=actor.UserId!=owner&&actor.UserId!=r.CreatedByUserId&&await CanReviewAsync(user,actor,r,ct);
        bool manager=actor.UserId!=owner&&Access.Can(user,Access.DepartmentWarehouseApprove)
            &&(Access.CanAccess(user,r.WarehouseId)||(await ShiftsAsync(user,actor,ct)).Contains(r.WarehouseId))
            &&actor.UserId!=r.CreatedByUserId&&actor.UserId!=r.DepartmentApprovedByUserId;
        string message;
        if((action=="cancel"||action=="close"||action=="revision")&&await HasBatchesAsync(ct)&&await db.Database.SqlQuery<int>($"""
            SELECT p.RequestId AS Value FROM dbo.DepartmentBatchPicks p JOIN dbo.DepartmentProtectedBatches b ON p.BatchId=b.BatchId
            WHERE p.RequestId={id}
            """).AnyAsync(ct))throw Invalid("Kho đang soạn. Hãy để kho trả hàng về ô và bỏ đợt trước khi thu hồi.");
        switch(action)
        {
            case "submit" when r.Status=="DRAFT"&&actor.UserId==owner&&actor.DepartmentId==r.DepartmentId&&Access.Can(user,Access.DepartmentCreate):
                if(!await HasReviewerAsync(r,ct)){
                    Event(id,actor.UserId,"BLOCKED",NoApprover);
                    await db.SaveChangesAsync(ct);await transaction.CommitAsync(ct);throw Invalid(NoApprover);
                }
                await CheckRevisionAsync(id,actor.UserId,note,ct);
                r.Status="SUBMITTED";message="Đã gửi trưởng phòng duyệt.";break;
            case "department" when r.Status=="SUBMITTED"&&head:
                if(await WorkDesk.Ready(db,ct)&&!await db.Database.SqlQuery<int>($"""
                    SELECT HeadId AS Value FROM dbo.WorkApprovalPairs WHERE RequestId={id} AND HeadId={actor.UserId}
                    """).AnyAsync(ct)&&!user.IsInRole(Access.Admin))
                    throw Invalid("Chưa có người duyệt kho độc lập. Hãy phân công trước khi duyệt.");
                r.DepartmentApprovedByUserId=actor.UserId;r.Status="DEPARTMENT_APPROVED";message="Trưởng phòng đã duyệt; chờ quản lý kho.";break;
            case "revision" when (r.Status=="SUBMITTED"&&head)
                || (r.Status=="DEPARTMENT_APPROVED"&&(manager||head))
                || (r.Status=="APPROVED"&&head):
                if(string.IsNullOrWhiteSpace(note)||note.Trim().Length>450)throw Invalid("Nhập nội dung cần chỉnh sửa tối đa 450 ký tự.");
                if(targetProductId.HasValue&&!await db.DepartmentRequestLines.AnyAsync(l=>l.RequestId==id&&l.ProductId==targetProductId,ct))
                    throw Invalid("Sản phẩm cần điều chỉnh phải thuộc yêu cầu.");
                r.Status="DRAFT";r.DepartmentApprovedByUserId=null;r.WarehouseApprovedByUserId=null;message=(head?"Trưởng phòng":"Quản lý kho")+" yêu cầu chỉnh sửa: "+note.Trim();break;
            case "warehouse" when r.Status=="DEPARTMENT_APPROVED"&&manager:
                r.WarehouseApprovedByUserId=actor.UserId;r.Status="APPROVED";message="Quản lý kho đã duyệt. Kho được cấp từng phần theo lượng khả dụng.";break;
            case "reject" when (r.Status=="SUBMITTED"&&head)||(r.Status=="DEPARTMENT_APPROVED"&&manager):
                if(string.IsNullOrWhiteSpace(note)||note.Trim().Length>500)throw Invalid("Nhập lý do từ chối tối đa 500 ký tự.");
                r.Status="REJECTED";message=note.Trim();break;
            case "cancel" when r.Status is "DRAFT" or "SUBMITTED"&&actor.UserId==owner&&actor.DepartmentId==r.DepartmentId:
                r.Status="CANCELLED";message="Người lập đã hủy yêu cầu trước khi được trưởng phòng duyệt.";break;
            case "close" when head&&r.Status=="PARTIALLY_ISSUED":
                if(!await HasFollowUpAsync(ct)) throw Invalid("Cần cập nhật dữ liệu 030 trước khi đóng phần còn lại.");
                if(string.IsNullOrWhiteSpace(note)||note.Trim().Length>450)throw Invalid("Nhập lý do đóng tối đa 450 ký tự.");
                r.Status="CLOSED";message="Trưởng phòng đóng phần chưa cấp. "+note.Trim();break;
            case "cancel" when head&&Access.Can(user,Access.DepartmentApprove)&&actor.DepartmentId==r.DepartmentId&&(r.Status is "SUBMITTED" or "DEPARTMENT_APPROVED" or "APPROVED"
                || (r.Status=="DRAFT"&&await db.DepartmentRequestEvents.AnyAsync(e=>e.RequestId==id&&e.Action=="REVISION",ct))):
                if(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.DepartmentIssues WHERE DepartmentRequestId={id}").SingleAsync(ct)>0)
                    throw Invalid("Kho đã bắt đầu cấp hàng; không được hủy yêu cầu này.");
                if(string.IsNullOrWhiteSpace(note)||note.Trim().Length>450)throw Invalid("Nhập lý do hủy tối đa 450 ký tự.");
                r.Status="CANCELLED";message="Trưởng phòng hủy yêu cầu: "+note.Trim();break;
            default:throw new UnauthorizedAccessException("Không được thực hiện bước này hoặc trạng thái không còn phù hợp.");
        }
        var audit=new DepartmentRequestEvent{RequestId=id,ActorUserId=actor.UserId,Action=action.ToUpperInvariant(),Note=message,CreatedAt=DateTime.UtcNow};
        db.DepartmentRequestEvents.Add(audit);
        await db.SaveChangesAsync(ct);
        if(action=="submit")await QueueAsync(id,ct);
        if(action=="revision" && await HasFollowUpAsync(ct))
        {
            int target=targetProductId??0;
            if(await ReviewsAsync(ct))await SaveReviewAsync(r,audit.EventId,kind,review,target,ct);
            else await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DepartmentRevisionLines(EventId,ProductId,Quantity,Targeted)
                SELECT {audit.EventId},ProductId,Quantity,CASE WHEN ProductId={target} THEN 1 ELSE 0 END
                FROM dbo.DepartmentRequestLines WHERE RequestId={id}
                """,ct);
        }
        await transaction.CommitAsync(ct);
    }
    public async Task IssueAsync(ClaimsPrincipal user,int id,Guid requestId,IReadOnlyList<DepartmentIssueInput> input,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentIssue))throw new UnauthorizedAccessException();
        var actor=await ActorAsync(user,ct);
        var visible=await VisibleAsync(user,ct);
        var r=await visible.SingleOrDefaultAsync(r=>r.RequestId==id,ct)??throw new UnauthorizedAccessException();
        if(!await CanPickAsync(user,r.WarehouseId,ct))throw new UnauthorizedAccessException();
        var lines=input.Where(l=>l.Quantity!=0).OrderBy(l=>l.LineId).ThenBy(l=>l.LocationId).ToArray();
        if(requestId==Guid.Empty||lines.Length>50||lines.Length==0||lines.Any(l=>l.Quantity<=0||!InputNumbers.IsWhole(l.Quantity)||l.LocationId<=0))
            throw Invalid("Nhập số lượng thực cấp là số nguyên dương và ô nguồn cho ít nhất một dòng; các dòng còn lại để 0.");
        if(lines.GroupBy(l=>(l.LineId,l.LocationId)).Any(g=>g.Count()>1))
            throw Invalid("Mỗi ô nguồn chỉ được nhập một lần cho cùng sản phẩm.");
        if(lines.Any(l=>!string.IsNullOrWhiteSpace(l.ScannedProduct)||!string.IsNullOrWhiteSpace(l.ScannedLocation)))
        {
            var expected=await (from l in db.DepartmentRequestLines join p in db.Products on l.ProductId equals p.ProductId
                where l.RequestId==id select new{l.LineId,p.ProductId,p.ProductCode}).ToDictionaryAsync(x=>x.LineId,ct);
            int[] ids=expected.Values.Select(x=>x.ProductId).ToArray();
            int[] bins=lines.Select(l=>l.LocationId).ToArray();
            var codes=await db.ProductBarcodes.Where(b=>ids.Contains(b.ProductId)).Select(b=>new{b.ProductId,b.Barcode}).ToListAsync(ct);
            var locations=await db.WarehouseLocations.Where(b=>bins.Contains(b.LocationId)&&b.WarehouseId==r.WarehouseId)
                .ToDictionaryAsync(b=>b.LocationId,b=>b.LocationCode,ct);
            foreach(var l in lines)
                if(!expected.TryGetValue(l.LineId,out var product) || l.ScannedProduct?.Trim() is not string scanned
                   || (product.ProductCode!=scanned&&!codes.Any(b=>b.ProductId==product.ProductId&&b.Barcode==scanned))
                   || !locations.TryGetValue(l.LocationId,out var location) || location!=l.ScannedLocation?.Trim())
                    throw Invalid("Mã sản phẩm hoặc ô vừa quét không khớp. Kiểm tra lại cả hai mã trước khi ghi sổ.");
        }
        if((await PreferencesAsync(id,ct)).WholeOnly)
        {
            var expected=await db.DepartmentRequestLines.Where(l=>l.RequestId==id).Select(l=>new{l.LineId,l.Quantity}).ToListAsync(ct);
            if(expected.Any(l=>lines.Where(s=>s.LineId==l.LineId).Sum(s=>s.Quantity)!=l.Quantity))
                throw Invalid("Người nhận cần đủ cả phiếu. Chờ bổ sung trước khi cấp.");
        }
        string json=JsonSerializer.Serialize(lines.Select(l=>new{l.LineId,l.LocationId,l.Quantity}));
        await db.Database.ExecuteSqlInterpolatedAsync($"EXEC dbo.PostDepartmentIssue @RequestId={requestId},@DepartmentRequestId={id},@ActorUserId={actor.UserId},@Lines={json}",ct);
    }
    public async Task<DepartmentRequestDetails?> DetailsAsync(ClaimsPrincipal user,int id,Guid issueRequestId,CancellationToken ct)
    {
        var actor=await ActorAsync(user,ct);var visible=await VisibleAsync(user,ct);
        var r=await visible.SingleOrDefaultAsync(r=>r.RequestId==id,ct);if(r is null)return null;
        var raw=await(from l in db.DepartmentRequestLines join p in db.Products on l.ProductId equals p.ProductId join u in db.Units on p.UnitId equals u.UnitId
            where l.RequestId==id orderby l.LineId select new{l.LineId,l.ProductId,p.ProductCode,Product=p.ProductCode+" · "+p.ProductName,Unit=u.UnitName,l.Quantity}).ToArrayAsync(ct);
        var issued=await db.Database.SqlQuery<IssuedRow>($"""
            SELECT l.RequestLineId LineId,CONVERT(decimal(18,2),SUM(l.Quantity)) Issued FROM dbo.DepartmentIssueLines l
            JOIN dbo.StockPostings p ON p.DepartmentIssueId=l.IssueId WHERE l.DepartmentRequestId={id} GROUP BY l.RequestLineId
            """).ToDictionaryAsync(x=>x.LineId,x=>x.Issued,ct);
        bool extended=await HasFollowUpAsync(ct);
        var units=extended?await db.Database.SqlQuery<LineUnit>($"""
            SELECT u.LineId,u.UnitName FROM dbo.DepartmentLineUnits u JOIN dbo.DepartmentRequestLines l ON l.LineId=u.LineId
            WHERE l.RequestId={id}
            """).ToDictionaryAsync(l=>l.LineId,l=>l.UnitName,ct):new Dictionary<int,string>();
        int[] products=raw.Select(l=>l.ProductId).ToArray();
        bool hasTracked=(await TrackedProductsAsync(ct)).Intersect(products).Any();
        bool canIssue=!hasTracked&&await CanPickAsync(user,r.WarehouseId,ct)&&r.Status is "APPROVED" or "PARTIALLY_ISSUED";
        var stocks=canIssue?await(from s in db.Stock join l in db.WarehouseLocations on s.LocationId equals l.LocationId
            where s.WarehouseId==r.WarehouseId&&products.Contains(s.ProductId)&&l.IsActive&&!l.IsQuarantine&&s.Quantity>0
            select new{s.ProductId,s.LocationId,l.LocationCode,s.Quantity}).ToArrayAsync(ct):[];
        if(canIssue)
        {
            var held=await HasBatchesAsync(ct);
            if(held&&await db.Database.SqlQuery<int>($"""
                SELECT p.RequestId AS Value FROM dbo.DepartmentBatchPicks p JOIN dbo.DepartmentProtectedBatches b ON p.BatchId=b.BatchId
                WHERE p.RequestId={id}
                """).AnyAsync(ct))stocks=[];
            var supply=await db.Database.SqlQuery<AvailabilityRow>($"SELECT ProductId,Available FROM dbo.SalesAvailability WHERE WarehouseId={r.WarehouseId}")
                .Where(x=>products.Contains(x.ProductId)).ToDictionaryAsync(x=>x.ProductId,x=>x.Available,ct);
            var holds=held&&await HasBinAlertsAsync(ct)?await db.Database.SqlQuery<BinHold>($"SELECT ProductId,LocationId,Quantity FROM dbo.ProtectedBinQuantities WHERE WarehouseId={r.WarehouseId}")
                .ToDictionaryAsync(x=>(x.ProductId,x.LocationId),x=>x.Quantity,ct):held?await db.Database.SqlQuery<BinHold>($"SELECT ProductId,LocationId,Quantity FROM dbo.DepartmentPickHolds WHERE WarehouseId={r.WarehouseId}")
                .ToDictionaryAsync(x=>(x.ProductId,x.LocationId),x=>x.Quantity,ct):[];
            stocks=stocks.Where(s=>s.Quantity-holds.GetValueOrDefault((s.ProductId,s.LocationId))>=1&&supply.GetValueOrDefault(s.ProductId)>=1).ToArray();
        }
        var barcodes=canIssue?await db.ProductBarcodes.Where(b=>products.Contains(b.ProductId)).Select(b=>new{b.ProductId,b.Barcode}).ToListAsync(ct):[];
        var lines=raw.Select(l=>new DepartmentLineView(l.LineId,l.ProductId,l.Product,units.GetValueOrDefault(l.LineId,l.Unit),l.Quantity,issued.GetValueOrDefault(l.LineId),
            stocks.Where(s=>s.ProductId==l.ProductId).OrderBy(s=>s.LocationCode).Select(s=>new SelectListItem(s.LocationCode+" (tồn ô "+s.Quantity.ToString("0.##",CultureInfo.InvariantCulture)+")",s.LocationId.ToString())).ToArray(),false)
            { BinCodes=stocks.Where(s=>s.ProductId==l.ProductId).ToDictionary(s=>s.LocationId.ToString(),s=>s.LocationCode),
              ScanCodes=canIssue?[l.ProductCode,..barcodes.Where(b=>b.ProductId==l.ProductId).Select(b=>b.Barcode)]:[] }).ToArray();
        if(!hasTracked&&r.Status is not ("CANCELLED" or "REJECTED" or "COMPLETED" or "CLOSED"))
        {
            var shortages=await ShortProductIdsAsync(r.WarehouseId,raw.Select(l=>new DepartmentLineInput{ProductId=l.ProductId,Quantity=l.Quantity-issued.GetValueOrDefault(l.LineId)}).ToArray(),ct);
            lines=lines.Select(l=>l with{IsShort=shortages.Contains(l.ProductId)}).ToArray();
        }
        var events=await(from e in db.DepartmentRequestEvents join u in db.Users on e.ActorUserId equals u.UserId where e.RequestId==id
            orderby e.EventId select new DepartmentEventView(u.UserName,e.Action,e.Note,e.CreatedAt)).ToArrayAsync(ct);
        var issues=await db.Database.SqlQuery<DepartmentIssueReceipt>($"""
            SELECT p.PostingId,d.IssueId,p.PostedAt,u.UserName Actor FROM dbo.DepartmentIssues d JOIN dbo.StockPostings p ON p.DepartmentIssueId=d.IssueId
            JOIN dbo.Users u ON u.UserId=d.ActorUserId WHERE d.DepartmentRequestId={id} ORDER BY p.PostingId
            """).ToArrayAsync(ct);
        var revision = r.Status=="DRAFT"?events.LastOrDefault(e=>e.Action=="REVISION")?.Note:null;
        int? target=extended&&revision is not null?await db.Database.SqlQuery<int?>($"""
            SELECT ProductId AS Value FROM dbo.DepartmentRevisionLines WHERE Targeted=1 AND EventId=(
              SELECT MAX(EventId) FROM dbo.DepartmentRequestEvents WHERE RequestId={id} AND Action='REVISION')
            """).SingleOrDefaultAsync(ct):null;
        if(issues.Length>0)
        {
            var allocations=await db.Database.SqlQuery<DepartmentAllocation>($"""
                SELECT d.IssueId,d.RequestLineId AS LineId, d.Quantity, l.LocationCode
                FROM dbo.DepartmentIssueLines d JOIN dbo.WarehouseLocations l ON l.LocationId=d.LocationId
                WHERE d.DepartmentRequestId={id} ORDER BY d.IssueLineId
                """).ToListAsync(ct);
            Handoff[] received=extended?await db.Database.SqlQuery<Handoff>($"""
                SELECT h.IssueId,u.UserName Receiver,h.ReceivedAt FROM dbo.DepartmentHandoffs h
                JOIN dbo.Users u ON u.UserId=h.ReceiverUserId JOIN dbo.DepartmentIssues d ON d.IssueId=h.IssueId
                WHERE d.DepartmentRequestId={id}
                """).ToArrayAsync(ct):[];
            bool showBins=await CanPickAsync(user,r.WarehouseId,ct);
            foreach(var issue in issues)
            {
                var receipt=received.FirstOrDefault(h=>h.IssueId==issue.IssueId);
                issue.ReceivedAt=receipt?.ReceivedAt;
                issue.Receiver=receipt?.Receiver;
                issue.Allocations=allocations.Where(a=>a.IssueId==issue.IssueId)
                    .GroupBy(a=>new{a.LineId,Location=showBins?a.LocationCode:""})
                    .Select(g=>new DepartmentAllocation(issue.IssueId,g.Key.LineId,g.Sum(a=>a.Quantity),g.Key.Location)).ToArray();
            }
        }
        int owner=await OwnerAsync(r,ct);
        bool isHead=actor.UserId!=owner&&actor.UserId!=r.CreatedByUserId&&await CanReviewAsync(user,actor,r,ct);
        bool enhanced=await ReviewsAsync(ct);
        bool departmentCancel=isHead&&Access.Can(user,Access.DepartmentApprove)&&actor.DepartmentId==r.DepartmentId&&(r.Status is "SUBMITTED" or "DEPARTMENT_APPROVED" or "APPROVED" || revision!=null)&&issues.Length==0;
        return new(r,await db.Departments.Where(d=>d.DepartmentId==r.DepartmentId).Select(d=>d.DepartmentName).SingleAsync(ct),
            await db.Warehouses.Where(w=>w.WarehouseId==r.WarehouseId).Select(w=>w.WarehouseName).SingleAsync(ct),
            await db.Users.Where(u=>u.UserId==r.CreatedByUserId).Select(u=>u.UserName).SingleAsync(ct),lines,events,issues,
            r.Status=="DRAFT"&&owner==actor.UserId&&actor.DepartmentId==r.DepartmentId&&Access.Can(user,Access.DepartmentCreate),
            r.Status=="SUBMITTED"&&isHead,
            r.Status=="DEPARTMENT_APPROVED"&&actor.UserId!=owner&&actor.UserId!=r.CreatedByUserId&&actor.UserId!=r.DepartmentApprovedByUserId&&Access.Can(user,Access.DepartmentWarehouseApprove)&&(Access.CanAccess(user,r.WarehouseId)||(await ShiftsAsync(user,actor,ct)).Contains(r.WarehouseId)),
            canIssue,departmentCancel||(r.Status is "DRAFT" or "SUBMITTED"&&owner==actor.UserId&&actor.DepartmentId==r.DepartmentId),issueRequestId,
            CanEdit(user,actor,r,owner),departmentCancel,revision,target,extended&&isHead&&r.Status=="PARTIALLY_ISSUED",
            extended&&actor.UserId==owner&&actor.DepartmentId==r.DepartmentId,hasTracked)
        {
            Preferences=await PreferencesAsync(id,ct),
            CanCopy=actor.UserId==owner&&actor.DepartmentId==r.DepartmentId&&Access.Can(user,Access.DepartmentCreate),
            Enhanced=enhanced,Review=await ReviewAsync(id,ct),Cases=enhanced&&issues.Length>0?await CasesAsync(id,ct):[],
            Legacy=enhanced&&issues.Length>0?await LegacyAsync(id,ct):[],
            CanRecall=isHead&&r.Status is "DEPARTMENT_APPROVED" or "APPROVED"&&issues.Length==0,
            CanInvestigate=enhanced&&actor.UserId!=owner&&Access.Can(user,Access.DepartmentWarehouseApprove)&&Access.CanAccess(user,r.WarehouseId)&&actor.UserId!=r.CreatedByUserId
        };
    }
    private void Event(int id,int actor,string action,string note)=>db.DepartmentRequestEvents.Add(new(){RequestId=id,ActorUserId=actor,Action=action,Note=note,CreatedAt=DateTime.UtcNow});
    private static DepartmentRequestException Invalid(string message)=>new(message);
}
