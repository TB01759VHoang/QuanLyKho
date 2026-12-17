using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class DepartmentRequestService
{
    private bool? optionsReady;
    private Task<bool> ProbeOptions(CancellationToken ct)=>db.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.DepartmentOptions') IS NOT NULL").AnyAsync(ct);
    private async Task<bool> OptionsAsync(CancellationToken ct)=>optionsReady??=await ProbeOptions(ct);
    private sealed record PreviousAttempt(int RequestId,string Payload);
    private async Task<RequestOptions> PreferencesAsync(int id,CancellationToken ct)
        =>await OptionsAsync(ct)?await db.Database.SqlQuery<RequestOptions>($"""
            SELECT RequestId,NeededOn,Impact,WholeOnly,AllowAlternative FROM dbo.DepartmentOptions WHERE RequestId={id}
            """).SingleOrDefaultAsync(ct)??new(id,null,null,false,false):new(id,null,null,false,false);

    private async Task SavePreferencesAsync(int id,DepartmentRequestForm f,CancellationToken ct)
    {
        if(!await OptionsAsync(ct))return;
        if(f.Impact?.Length>250||f.NeededOn<WarehouseTime.Today)throw Invalid("Chọn ngày cần từ hôm nay và mô tả ảnh hưởng tối đa 250 ký tự.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
          UPDATE dbo.DepartmentOptions SET NeededOn={f.NeededOn},Impact={f.Impact},WholeOnly={f.WholeOnly},AllowAlternative={f.AllowAlternative}
          WHERE RequestId={id};
          IF @@ROWCOUNT=0 INSERT dbo.DepartmentOptions(RequestId,NeededOn,Impact,WholeOnly,AllowAlternative)
          VALUES({id},{f.NeededOn},{f.Impact},{f.WholeOnly},{f.AllowAlternative});
          """,ct);
    }
    public async Task<DepartmentRequestForm?> CopyAsync(ClaimsPrincipal user,int id,CancellationToken ct)
    {
        var actor=await ActorAsync(user,ct);
        var source=await (await VisibleAsync(user,ct)).SingleOrDefaultAsync(r=>r.RequestId==id,ct);
        if(source==null||actor.UserId!=await OwnerAsync(source,ct)||actor.DepartmentId!=source.DepartmentId)return null;
        var form=await PopulateAsync(new(){WarehouseId=source.WarehouseId,Purpose=source.Purpose,Lines=[]},ct);
        var lines=await db.DepartmentRequestLines.AsNoTracking().Where(l=>l.RequestId==id).OrderBy(l=>l.LineId).ToArrayAsync(ct);
        var saved=await db.Database.SqlQuery<UnitAtEntry>($"""
            SELECT u.LineId,u.UnitName FROM dbo.DepartmentLineUnits u JOIN dbo.DepartmentRequestLines l ON l.LineId=u.LineId
            WHERE l.RequestId={id}
            """).ToDictionaryAsync(x=>x.LineId,x=>x.UnitName,ct);
        foreach(var line in lines)
        {
            if(!form.ProductUnits.TryGetValue(line.ProductId,out var unit)||saved.TryGetValue(line.LineId,out var old)&&unit!=old)
                form.CopyWarnings.Add($"Mã sản phẩm #{line.ProductId} đã đổi đơn vị hoặc không còn dùng được. Hãy chọn lại nếu cần.");
            else form.Lines.Add(new(){ProductId=line.ProductId,Quantity=line.Quantity});
        }
        if(form.Lines.Count==0)form.Lines.Add(new());
        return form;
    }
    private sealed record UnitAtEntry(int LineId,string UnitName);
}
