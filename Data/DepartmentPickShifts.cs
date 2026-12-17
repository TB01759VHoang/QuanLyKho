using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;
using System.Security.Claims;
using System.Text.Json;

namespace QuanLyKho.Data;

public sealed partial class DepartmentRequestService
{
    private IQueryable<PickReceiver> Pickers(int warehouse)=>db.Database.SqlQuery<PickReceiver>($"""
        SELECT DISTINCT u.UserId,u.UserName FROM dbo.Users u JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
        JOIN dbo.WarehouseEmployees w ON w.EmployeeId=e.EmployeeId
        JOIN dbo.UserRoles ur ON ur.UserId=u.UserId JOIN dbo.RolePermissions rp ON ur.RoleId=rp.RoleId
        JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId WHERE w.WarehouseId={warehouse}
        AND p.PermissionCode='DEPARTMENT_ISSUE_POST' AND u.IsActive=1 AND e.IsActive=1
        """);
    private IQueryable<PickProgress> PickNotes(Guid batch)=>db.Database.SqlQuery<PickProgress>($"""
        SELECT n.NoteId,n.Tray,n.ProgressJson,u.UserName Sender,n.CreatedAt FROM dbo.DepartmentPickNotes n
        JOIN dbo.Users u ON u.UserId=n.Actor WHERE n.BatchId={batch}
        """).OrderByDescending(n=>n.NoteId);
    public async Task HandOverAsync(ClaimsPrincipal user,int warehouse,Guid batch,int receiver,int last,string? tray,decimal[]? taken,CancellationToken ct)
    {
        var actor=await IssuerAsync(user,warehouse,ct);
        if(!await OptionsAsync(ct)||string.IsNullOrWhiteSpace(tray)||tray.Trim().Length>80)throw Invalid("Nhập mã hoặc vị trí khay tạm.");
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        await LockStockAsync(ct);
        var work=await BatchAsync(warehouse,batch,ct);
        if(work==null||work.ActorId!=actor.UserId||receiver!=actor.UserId&&!await Pickers(warehouse).AnyAsync(u=>u.UserId==receiver,ct))
            throw new UnauthorizedAccessException();
        if(work.State!="PICKING"||last!=((await PickNotes(batch).FirstOrDefaultAsync(ct))?.NoteId??0))
            throw Invalid("Đợt soạn đã thay đổi. Kiểm tra lại trước khi bàn giao.");
        var picks=JsonSerializer.Deserialize<DepartmentPlan>(work.PlanJson)!.Picks;
        if(taken==null||picks.Length!=taken.Length||taken.Where((v,i)=>v<0||v>picks[i].Quantity||!InputNumbers.IsWhole(v)).Any())
            throw Invalid("Kiểm tra lượng đã lấy cho từng ô và phiếu.");
        var json=JsonSerializer.Serialize(taken);
        if(await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.DepartmentBatches SET ActorId={receiver},ExpiresAt=DATEADD(hour,12,SYSUTCDATETIME())
            WHERE BatchId={batch} AND ActorId={actor.UserId} AND State='PICKING' AND ExpiresAt>SYSUTCDATETIME()
            """,ct)!=1)throw Invalid("Đợt đã hết thời gian giữ.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DepartmentPickNotes(BatchId,Actor,Receiver,Tray,ProgressJson)
            VALUES({batch},{actor.UserId},{receiver},{tray.Trim()},{json})
            """,ct);
        await tx.CommitAsync(ct);
    }
}
