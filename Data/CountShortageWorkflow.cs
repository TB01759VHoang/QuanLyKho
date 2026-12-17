using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class CountShortageException(string message) : Exception(message);

public sealed class CountShortageWorkflow(WarehouseDbContext db, IConfiguration configuration)
{
    private sealed record Availability(int ProductId,decimal Available);
    public bool IsEnabled => configuration.GetValue<bool>("CountShortages:Enabled");
    private static CountShortageException Invalid(string message) => new(message);
    private static int Employee(ClaimsPrincipal user)
        => int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,out int id)&&id>0 ? id : throw new UnauthorizedAccessException();
    private static void Require(ClaimsPrincipal user,string permission,int warehouse)
    { if(!Access.Can(user,permission)||!Access.CanAccess(user,warehouse)) throw new UnauthorizedAccessException(); }
    private void Enabled() { if(!IsEnabled) throw Invalid("Luồng xử lý thiếu kiểm kê chưa được bật."); }

    private sealed record Source(StockCheckDetail Line, StockCheckRecount? Recount, Stock? Stock)
    {
        public decimal? Actual => Recount?.Quantity ?? Line.ActualQuantity;
        public bool Current => Stock is not null && Stock.Quantity==Line.SystemQuantity
            && (!Line.SnapshotStockVersion.HasValue || Stock.UpdatedAt==Line.SnapshotStockVersion);
    }
    private async Task<Source[]> SourcesAsync(StockCheck count,CancellationToken ct)
    {
        var lines=await db.StockCheckDetails.AsNoTracking().Where(l=>l.StockCheckId==count.StockCheckId).OrderBy(l=>l.StockCheckDetailId).ToArrayAsync(ct);
        int[] ids=lines.Select(l=>l.StockCheckDetailId).ToArray();
        var recounts=await db.Set<StockCheckRecount>().AsNoTracking().Where(r=>ids.Contains(r.StockCheckDetailId)).ToDictionaryAsync(r=>r.StockCheckDetailId,ct);
        var stock=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==count.WarehouseId &&
            db.StockCheckDetails.Any(l=>l.StockCheckId==count.StockCheckId && l.LocationId==s.LocationId && l.ProductId==s.ProductId)).ToDictionaryAsync(s=>(s.LocationId,s.ProductId),ct);
        return lines.Select(l=>new Source(l,recounts.GetValueOrDefault(l.StockCheckDetailId),stock.GetValueOrDefault((l.LocationId,l.ProductId)))).ToArray();
    }
    private void Event(CountShortageCase item,int actor,string action,string note,Source[]? sources=null)
    {
        db.CountShortageEvents.Add(new CountShortageEvent { CaseId=item.CaseId,EmployeeId=actor,Action=action,Note=note,
            Payload=JsonSerializer.Serialize(new {item.Status,item.CauseCode,item.Findings,item.Evidence,item.ResolutionCode,
                Lines=sources?.Select(s=>new {Id=s.Line.StockCheckDetailId,s.Line.SystemQuantity,Actual=s.Actual})}) });
    }
    public async Task<string?> EditErrorAsync(int countId,CancellationToken ct)
    {
        if(!IsEnabled) return null;
        string? status=await db.CountShortageCases.Where(c=>c.StockCheckId==countId).Select(c=>c.Status).SingleOrDefaultAsync(ct);
        return status is "SUBMITTED" or "APPROVED" or "CLOSED" or "CANCELLED"
            ? "Hồ sơ thiếu đã gửi duyệt hoặc đóng. Cần rút đề xuất hoặc quản lý trả về xác minh trước khi sửa số đếm." : null;
    }
    // Called inside the existing count transaction, under the shared stock lock.
    public async Task SyncAsync(StockCheck count,int actor,CancellationToken ct)
    {
        if(!IsEnabled) return;
        if(db.Database.CurrentTransaction is null) throw new InvalidOperationException("A count transaction is required.");
        if(!await db.Set<CountShortageScope>().AnyAsync(s=>s.StockCheckId==count.StockCheckId,ct))
            db.Add(new CountShortageScope { StockCheckId=count.StockCheckId });
        await db.SaveChangesAsync(ct);
        var sources=await SourcesAsync(count,ct);
        var item=await db.CountShortageCases.SingleOrDefaultAsync(c=>c.StockCheckId==count.StockCheckId,ct);
        bool created=item is null;
        if(created && !sources.Any(s=>s.Actual<s.Line.SystemQuantity)) return;
        if(item is null)
        {
            item=new CountShortageCase { StockCheckId=count.StockCheckId,WarehouseId=count.WarehouseId,CreatedBy=actor,
                CaseCode=$"XLTH-{count.StockCheckId:D6}" };
            db.Add(item); await db.SaveChangesAsync(ct);
        }
        if(item.Status is not ("OPEN" or "INVESTIGATING")) return;
        var existing=await db.CountShortageLines.Where(l=>l.CaseId==item.CaseId).ToDictionaryAsync(l=>l.StockCheckDetailId,ct);
        bool changed=false;
        foreach(var source in sources)
        {
            if(!existing.TryGetValue(source.Line.StockCheckDetailId,out var line))
            {
                line=new CountShortageLine { CaseId=item.CaseId,StockCheckDetailId=source.Line.StockCheckDetailId,
                    SystemQuantity=source.Line.SystemQuantity,ReportedQuantity=source.Recount?.FirstQuantity??source.Line.ActualQuantity,
                    ConfirmedQuantity=source.Actual };
                db.Add(line); changed=true;
            }
            else if(line.ConfirmedQuantity!=source.Actual)
            { line.ConfirmedQuantity=source.Actual; changed=true; }
        }
        if(created||changed)
        {
            item.UpdatedAt=DateTime.UtcNow;
            Event(item,actor,created?"OPENED":"COUNTS_UPDATED",created?"Phát hiện chênh lệch thiếu; đã mở hồ sơ xác minh.":"Đã cập nhật số kiểm kê đối chiếu; chưa điều chỉnh tồn.",sources);
            await db.SaveChangesAsync(ct);
        }
    }
    public async Task<int> OpenAsync(ClaimsPrincipal user,int countId,CancellationToken ct)
    {
        Enabled(); int actor=Employee(user);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var count=await LockCountAsync(countId,ct); Require(user,Access.Count,count.WarehouseId);
        int? existing=await db.CountShortageCases.Where(c=>c.StockCheckId==countId).Select(c=>(int?)c.CaseId).SingleOrDefaultAsync(ct);
        if(existing is int caseId) return caseId;
        if(count.Status!="COUNTING") throw Invalid("Chỉ mở hồ sơ khi phiên đang kiểm đếm.");
        if(!(await SourcesAsync(count,ct)).Any(s=>s.Actual<s.Line.SystemQuantity)) throw Invalid("Phiên chưa có dòng thiếu đã ghi số đếm.");
        await SyncAsync(count,actor,ct);
        int id=await db.CountShortageCases.Where(c=>c.StockCheckId==countId).Select(c=>c.CaseId).SingleAsync(ct);
        await tx.CommitAsync(ct); return id;
    }
    private async Task<StockCheck> LockCountAsync(int countId,CancellationToken ct)
        => await db.StockChecks.FromSqlInterpolated($"SELECT * FROM dbo.StockChecks WITH(UPDLOCK,HOLDLOCK) WHERE StockCheckId={countId}").SingleOrDefaultAsync(ct)
            ??throw Invalid("Không tìm thấy phiên kiểm kê.");
    private async Task<(CountShortageCase Case,StockCheck Count)> LockAsync(int id,string? version,ClaimsPrincipal user,CancellationToken ct)
    {
        int? countId=await db.CountShortageCases.AsNoTracking().Where(c=>c.CaseId==id).Select(c=>(int?)c.StockCheckId).SingleOrDefaultAsync(ct);
        if(countId is null) throw Invalid("Không tìm thấy hồ sơ.");
        var count=await LockCountAsync(countId.Value,ct); Require(user,Access.WarehouseRead,count.WarehouseId);
        var item=await db.CountShortageCases.FromSqlInterpolated($"SELECT * FROM dbo.CountShortageCases WITH(UPDLOCK,HOLDLOCK) WHERE CaseId={id}").SingleAsync(ct);
        byte[] expected;
        try { expected=Convert.FromBase64String(version??""); } catch(FormatException) {throw Invalid("Phiên bản hồ sơ không hợp lệ. Hãy tải lại trang.");}
        if(!item.Version.AsSpan().SequenceEqual(expected)) throw Invalid("Hồ sơ đã được cập nhật ở phiên khác. Hãy tải lại trang trước khi tiếp tục.");
        if(count.Status!="COUNTING") throw Invalid("Phiên đã duyệt hoặc đóng; không sửa hồ sơ xử lý nữa.");
        return(item,count);
    }
    private async Task<string?> SourceErrorAsync(StockCheck count,Source[] sources,CancellationToken ct)
    {
        if(sources.Length==0||sources.Any(s=>s.Actual is null)) return "Cần nhập đủ số đếm của tất cả các dòng trước khi gửi duyệt.";
        if(sources.Any(s=>!s.Current)) return "Tồn đã thay đổi từ lúc kiểm kê. Cần hủy hồ sơ cũ và lập phiên kiểm kê mới.";
        var gaps=await db.Database.SqlQuery<CountStockGap>($"SELECT g.ProductId,p.ProductCode,g.AfterFirstCount,g.AfterRecount FROM dbo.WarehouseCountShortages g JOIN dbo.Products p ON p.ProductId=g.ProductId WHERE g.StockCheckId={count.StockCheckId}").ToListAsync(ct);
        if(count.EnforceRecount)
        {
            var required=CountRecountRules.Required(sources.Select(s=>s.Line),sources.Where(s=>s.Recount is not null).Select(s=>s.Line.StockCheckDetailId),gaps.Where(g=>g.AfterFirstCount<0).Select(g=>g.ProductId).ToHashSet());
            if(sources.Any(s=>required.Contains(s.Line.StockCheckDetailId)&&s.Recount is null)) return "Cần hoàn tất lần đếm thứ hai trước khi gửi phương án.";
        }
        if(gaps.Any(g=>g.AfterRecount<0)) return "Số thực đếm chưa đáp ứng lượng đang giữ. Quản lý cần xử lý các cam kết ở phiên kiểm kê trước.";
        var eligible=await db.WarehouseLocations.Where(l=>l.WarehouseId==count.WarehouseId&&l.IsActive&&!l.IsQuarantine).Select(l=>l.LocationId).ToArrayAsync(ct);
        int[] productIds=sources.Select(s=>s.Line.ProductId).Distinct().ToArray();
        var available=await db.Database.SqlQuery<Availability>($"SELECT ProductId,Available FROM dbo.SalesAvailability WHERE WarehouseId={count.WarehouseId}").Where(a=>productIds.Contains(a.ProductId)).ToDictionaryAsync(a=>a.ProductId,a=>a.Available,ct);
        if(sources.Where(s=>eligible.Contains(s.Line.LocationId)).GroupBy(s=>s.Line.ProductId)
            .Any(group=>available.GetValueOrDefault(group.Key)+group.Sum(s=>s.Actual!.Value-s.Line.SystemQuantity)<0))
            return "Số thực đếm chưa đáp ứng lượng đang giữ. Quản lý cần xử lý các cam kết bán trước khi duyệt phương án.";
        return null;
    }
    private async Task<bool> MatchesAsync(CountShortageCase item,Source[] sources,CancellationToken ct)
    {
        var approved=await db.CountShortageLines.AsNoTracking().Where(l=>l.CaseId==item.CaseId).ToDictionaryAsync(l=>l.StockCheckDetailId,ct);
        return sources.Length==approved.Count && sources.All(s=>approved.TryGetValue(s.Line.StockCheckDetailId,out var l)
            && l.SystemQuantity==s.Line.SystemQuantity && l.ConfirmedQuantity==s.Actual);
    }
    public async Task SaveAsync(ClaimsPrincipal user,int id,CountShortageForm form,bool submit,CancellationToken ct)
    {
        Enabled(); int actor=Employee(user);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var(item,count)=await LockAsync(id,form.Version,user,ct); Require(user,Access.Count,count.WarehouseId);
        if(item.Status!="INVESTIGATING"||item.AssignedTo!=actor) throw new UnauthorizedAccessException();
        string? cause=form.CauseCode?.Trim(),resolution=form.ResolutionCode?.Trim();
        if(!string.IsNullOrEmpty(cause)&&!CountShortageLabels.Causes.ContainsKey(cause) || !string.IsNullOrEmpty(resolution)&&!CountShortageLabels.Resolutions.ContainsKey(resolution))
            throw Invalid("Chọn nguyên nhân và phương án hợp lệ.");
        if(form.Findings?.Length>2000||form.Evidence?.Length>1000) throw Invalid("Nội dung xác minh hoặc chứng từ quá dài.");
        item.CauseCode=string.IsNullOrEmpty(cause)?null:cause; item.ResolutionCode=string.IsNullOrEmpty(resolution)?null:resolution;
        item.Findings=form.Findings?.Trim(); item.Evidence=form.Evidence?.Trim();
        await SyncAsync(count,actor,ct);
        var sources=await SourcesAsync(count,ct);
        if(submit)
        {
            if(item.CauseCode is null||item.ResolutionCode is null||string.IsNullOrWhiteSpace(item.Findings)||string.IsNullOrWhiteSpace(item.Evidence))
                throw Invalid("Nhập nguyên nhân, kết quả xác minh, mã biên bản/chứng từ đối chiếu và phương án trước khi gửi.");
            if(item.CauseCode=="UNPOSTED_DOCUMENT")
                throw Invalid("Cần xử lý chứng từ chưa ghi sổ rồi kiểm kê lại. Chưa đề nghị điều chỉnh để tránh ghi tồn hai lần.");
            string? error=await SourceErrorAsync(count,sources,ct); if(error is not null) throw Invalid(error);
            bool shortage=sources.Any(s=>s.Actual<s.Line.SystemQuantity);
            if((item.ResolutionCode=="COUNT_CORRECTED")==shortage) throw Invalid("Phương án không khớp số đếm: chỉ chọn đã khớp khi không còn dòng thiếu.");
            item.Status="SUBMITTED"; item.ProposedBy=actor; item.SubmittedAt=DateTime.UtcNow;
        }
        item.UpdatedAt=DateTime.UtcNow;
        Event(item,actor,submit?"SUBMITTED":"DRAFT_SAVED",submit?"Đã gửi kết quả xác minh và phương án cho quản lý duyệt.":"Đã lưu nội dung xác minh.",sources);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task TransitionAsync(ClaimsPrincipal user,int id,string? version,string action,string? note,CancellationToken ct)
    {
        Enabled(); int actor=Employee(user);
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var(item,count)=await LockAsync(id,version,user,ct);
        var sources=await SourcesAsync(count,ct);
        string text;
        if(action=="claim" && item.Status=="OPEN")
        { Require(user,Access.Count,count.WarehouseId); item.AssignedTo=actor; item.Status="INVESTIGATING"; text="Đã nhận trách nhiệm xác minh."; }
        else if(action=="recall" && item.Status=="SUBMITTED" && item.AssignedTo==actor)
        { Require(user,Access.Count,count.WarehouseId); item.Status="INVESTIGATING"; item.ProposedBy=null; item.SubmittedAt=null; text="Đã rút phương án để tiếp tục xác minh."; }
        else if(action is "approve" or "return" or "reopen" or "cancel")
        {
            Require(user,Access.ApproveCount,count.WarehouseId);
            note=note?.Trim(); if(string.IsNullOrWhiteSpace(note)||note.Length>1000) throw Invalid("Nhập ý kiến quản lý từ 1 đến 1000 ký tự.");
            if(action=="approve" && item.Status=="SUBMITTED")
            {
                if(actor==item.ProposedBy||sources.Any(s=>s.Line.CountedByEmployeeId==actor||s.Recount?.EmployeeId==actor)) throw Invalid("Người duyệt phải khác người đề xuất và người đếm kiểm kê.");
                string? error=await SourceErrorAsync(count,sources,ct); if(error is not null) throw Invalid(error);
                if(!await MatchesAsync(item,sources,ct)) throw Invalid("Số kiểm kê đã khác phương án gửi duyệt. Cần trả về xác minh.");
                item.Status="APPROVED"; item.ApprovedBy=actor; item.ApprovedAt=DateTime.UtcNow; text="Đã duyệt phương án. Chỉ ghi tồn khi chốt kiểm kê.";
            }
            else if(action=="return" && item.Status=="SUBMITTED" || action=="reopen" && item.Status=="APPROVED")
            { item.Status="INVESTIGATING"; item.ProposedBy=null; item.SubmittedAt=null; item.ApprovedBy=null; item.ApprovedAt=null; text="Đã trả về xác minh; phương án trước không còn hiệu lực."; }
            else if(action=="cancel" && item.Status is "OPEN" or "INVESTIGATING" or "SUBMITTED" or "APPROVED")
            {
                item.Status="CANCELLED"; item.ClosedAt=DateTime.UtcNow;
                count.Status="CANCELLED"; count.ReviewedAt=DateTime.UtcNow;
                text="Đã hủy hồ sơ và phiên để kiểm kê lại; chưa thay đổi tồn.";
            }
            else throw Invalid("Bước xử lý không còn phù hợp với trạng thái hiện tại.");
            item.ReviewNote=note; text+=" "+note;
        }
        else throw new UnauthorizedAccessException();
        item.UpdatedAt=DateTime.UtcNow; Event(item,actor,action.ToUpperInvariant(),text,sources);
        await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
    }
    public async Task<string?> ReadyErrorAsync(StockCheck count,int actor,CancellationToken ct)
    {
        if(!IsEnabled) return null;
        var item=await db.CountShortageCases.AsNoTracking().SingleOrDefaultAsync(c=>c.StockCheckId==count.StockCheckId,ct);
        var sources=await SourcesAsync(count,ct);
        if(item is null && !sources.Any(s=>s.Actual<s.Line.SystemQuantity)) return null;
        if(item?.Status!="APPROVED") return "Cần hoàn tất xác minh và duyệt hồ sơ thiếu trước khi duyệt kiểm kê.";
        if(actor==item.ProposedBy||sources.Any(s=>s.Line.CountedByEmployeeId==actor||s.Recount?.EmployeeId==actor)) return "Người duyệt phải khác người đề xuất và người đếm.";
        if(!await MatchesAsync(item,sources,ct)) return "Số kiểm kê không còn khớp phương án đã duyệt.";
        return await SourceErrorAsync(count,sources,ct);
    }
    public async Task<CountShortageSummary?> SummaryAsync(StockCheck count,CancellationToken ct)
    {
        if(!IsEnabled) return null;
        var item=await db.CountShortageCases.AsNoTracking().SingleOrDefaultAsync(c=>c.StockCheckId==count.StockCheckId,ct);
        var sources=await SourcesAsync(count,ct);
        return new(item?.CaseId,item?.CaseCode,item?.Status,sources.Count(s=>s.Actual<s.Line.SystemQuantity),
            item is null||item.Status is "OPEN" or "INVESTIGATING");
    }
    public async Task<CountShortageDetails?> DetailsAsync(ClaimsPrincipal user,int id,CancellationToken ct)
    {
        if(!IsEnabled) return null;
        var item=await db.CountShortageCases.AsNoTracking().SingleOrDefaultAsync(c=>c.CaseId==id,ct);
        if(item is null) return null;
        var count=await db.StockChecks.AsNoTracking().SingleAsync(c=>c.StockCheckId==item.StockCheckId,ct);
        if(!Access.CanAccess(user,count.WarehouseId)) throw new UnauthorizedAccessException();
        var sources=await SourcesAsync(count,ct);
        var originals=await db.CountShortageLines.AsNoTracking().Where(l=>l.CaseId==id).ToDictionaryAsync(l=>l.StockCheckDetailId,ct);
        var products=await db.Products.Where(p=>sources.Select(s=>s.Line.ProductId).Contains(p.ProductId)).ToDictionaryAsync(p=>p.ProductId,p=>p.ProductCode+" · "+p.ProductName,ct);
        var locations=await db.WarehouseLocations.Where(l=>l.WarehouseId==count.WarehouseId).ToDictionaryAsync(l=>l.LocationId,l=>l.LocationCode,ct);
        var history=await (from e in db.CountShortageEvents.AsNoTracking() join actor in db.Employees on e.EmployeeId equals actor.EmployeeId
            where e.CaseId==id orderby e.EventId select new CountShortageHistory(actor.FullName,e.Action,e.Note,e.CreatedAt)).ToArrayAsync(ct);
        int employee=Employee(user); bool counting=count.Status=="COUNTING",manager=Access.Can(user,Access.ApproveCount),writer=Access.Can(user,Access.Count);
        bool current=sources.All(s=>s.Current);
        string warehouse=await db.Warehouses.Where(w=>w.WarehouseId==count.WarehouseId).Select(w=>w.WarehouseName).SingleAsync(ct);
        string? owner=await db.Employees.Where(e=>e.EmployeeId==item.AssignedTo).Select(e=>e.FullName).SingleOrDefaultAsync(ct);
        string? approver=await db.Employees.Where(e=>e.EmployeeId==item.ApprovedBy).Select(e=>e.FullName).SingleOrDefaultAsync(ct);
        return new(item,count,warehouse,owner,approver,sources.Select(s=>new CountShortageDisplayLine(s.Line.StockCheckDetailId,
            products[s.Line.ProductId],locations[s.Line.LocationId],s.Line.SystemQuantity,originals.GetValueOrDefault(s.Line.StockCheckDetailId)?.ReportedQuantity,s.Actual)).ToArray(),
            history,current,counting&&writer&&item.Status=="OPEN",counting&&writer&&item.Status=="INVESTIGATING"&&item.AssignedTo==employee,
            counting&&manager&&item.Status=="SUBMITTED"&&item.ProposedBy!=employee&&!sources.Any(s=>s.Line.CountedByEmployeeId==employee||s.Recount?.EmployeeId==employee),
            counting&&writer&&item.Status=="SUBMITTED"&&item.AssignedTo==employee,counting&&manager&&item.Status=="APPROVED",
            counting&&manager&&item.Status is not ("CLOSED" or "CANCELLED"),new CountShortageForm {Version=Convert.ToBase64String(item.Version),CauseCode=item.CauseCode,
                Findings=item.Findings,Evidence=item.Evidence,ResolutionCode=item.ResolutionCode});
    }
}
