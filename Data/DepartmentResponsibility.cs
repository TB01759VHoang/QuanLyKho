using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class DepartmentRequestService
{
    private async Task<int[]> AssistsAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentIssue)||!int.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier),out var actor)||
            !await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.IssueAssistance') IS NOT NULL").AnyAsync(ct))return [];
        return await db.Database.SqlQuery<int>($"""
            SELECT DISTINCT WarehouseId AS Value FROM dbo.IssueAssistance WHERE Helper={actor}
             AND StartsAt<=SYSUTCDATETIME() AND EndsAt>SYSUTCDATETIME() AND RevokedAt IS NULL
            """).ToArrayAsync(ct);
    }
    private async Task<bool> CanPickAsync(ClaimsPrincipal user,int warehouse,CancellationToken ct)=>
        Access.Can(user,Access.DepartmentIssue)&&(Access.CanAccess(user,warehouse)||(await AssistsAsync(user,ct)).Contains(warehouse));
    public async Task<string[]> ShiftWarningsAsync(ClaimsPrincipal user,CancellationToken ct)
    {
        if(!await HasOwnersAsync(ct)||!Access.Can(user,Access.DepartmentWarehouseApprove))return [];
        int reviewer=(await ActorAsync(user,ct)).UserId;
        return await db.Database.SqlQuery<string>($"""
            SELECT DISTINCT w.WarehouseName AS Value FROM dbo.WarehouseReviewShifts s JOIN dbo.Warehouses w ON w.WarehouseId=s.WarehouseId
            WHERE ReviewerId={reviewer} AND s.RevokedAt IS NULL AND SYSUTCDATETIME()>=StartsAt AND EndsAt>SYSUTCDATETIME()
            AND EndsAt<=DATEADD(hour,1,SYSUTCDATETIME()) AND EXISTS(SELECT 1 FROM dbo.DepartmentRequests r
            WHERE r.WarehouseId=s.WarehouseId AND r.Status='DEPARTMENT_APPROVED')
            """).ToArrayAsync(ct);
    }
    private bool? successors;
    private async Task<bool> HasOwnersAsync(CancellationToken ct)=>successors??=await Responsibility.ReadyAsync(db,ct);
    private async Task<int> OwnerAsync(DepartmentRequest r,CancellationToken ct)=>await HasOwnersAsync(ct)
        ?await db.Database.SqlQuery<int>($"SELECT OwnerId AS Value FROM dbo.DepartmentOwners WHERE RequestId={r.RequestId}").SingleAsync(ct)
        :r.CreatedByUserId;
    private async Task<IQueryable<int>> OwnedAsync(int actor,CancellationToken ct)=>await HasOwnersAsync(ct)
        ?db.Database.SqlQuery<int>($"SELECT RequestId AS Value FROM dbo.DepartmentOwners WHERE OwnerId={actor}")
        :db.DepartmentRequests.Where(r=>r.CreatedByUserId==actor).Select(r=>r.RequestId);
    private async Task<int[]> ShiftsAsync(ClaimsPrincipal user,Actor actor,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentWarehouseApprove)||!await HasOwnersAsync(ct))return [];
        return await db.Database.SqlQuery<int>($"""
            SELECT DISTINCT WarehouseId AS Value FROM dbo.WarehouseReviewShifts
            WHERE ReviewerId={actor.UserId} AND RevokedAt IS NULL AND SYSUTCDATETIME()>=StartsAt AND SYSUTCDATETIME()<EndsAt
            """).ToArrayAsync(ct);
    }
}
public static class Responsibility
{
    public static Task<bool> ReadyAsync(WarehouseDbContext db,CancellationToken ct)=>
        db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.DepartmentOutstanding') IS NOT NULL").AnyAsync(ct);
    public static IQueryable<int> Pending(WarehouseDbContext db,int user)=>db.Database.SqlQuery<int>(
        $"SELECT RequestId AS Value FROM dbo.DepartmentOutstanding WHERE OwnerId={user}");
    public static IQueryable<ReviewerOption> Candidates(WarehouseDbContext db,int user,int? department)=>db.Database.SqlQuery<ReviewerOption>($"""
        SELECT DISTINCT u.UserId,u.UserName,d.DepartmentName FROM dbo.Users u JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
        JOIN dbo.Departments d ON d.DepartmentId=e.DepartmentId JOIN dbo.UserRoles ur ON ur.UserId=u.UserId
        JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
        WHERE e.DepartmentId={department} AND u.UserId<>{user} AND p.PermissionCode='DEPARTMENT_REQUEST_CREATE'
           AND e.IsActive=1 AND u.IsActive=1 AND NOT EXISTS(
              SELECT 1 FROM dbo.DepartmentOutstanding o JOIN dbo.DepartmentRequests r ON r.RequestId=o.RequestId
              WHERE o.OwnerId={user} AND (r.DepartmentApprovedByUserId=u.UserId OR r.WarehouseApprovedByUserId=u.UserId))
        """);
    public static async Task<bool> TransferAsync(WarehouseDbContext db,int actor,int user,int? department,int? next,CancellationToken ct)
    {
        if(!await Pending(db,user).AnyAsync(ct))return true;
        if(next==null||!await Candidates(db,user,department).AnyAsync(r=>r.UserId==next,ct))return false;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DECLARE @todo TABLE(RequestId int PRIMARY KEY);
            INSERT @todo SELECT RequestId FROM dbo.DepartmentOutstanding WHERE OwnerId={user} AND DepartmentId={department};
            IF EXISTS(SELECT 1 FROM @todo t JOIN dbo.DepartmentBatchPicks p ON t.RequestId=p.RequestId
                JOIN dbo.DepartmentProtectedBatches b ON b.BatchId=p.BatchId)
            THROW 53511,'Finish picking first.',1;
            INSERT dbo.DepartmentSuccessions(RequestId,PreviousUserId,OwnerId,AssignedBy)
            SELECT RequestId,{user},{next},{actor} FROM @todo;
            INSERT dbo.DepartmentRequestEvents(RequestId,ActorUserId,Action,Note)
            SELECT t.RequestId,{actor},'REASSIGNED',CONCAT(N'Bàn giao trách nhiệm từ ',a.UserName,N' cho ',b.UserName)
            FROM @todo t JOIN dbo.Users a ON a.UserId={user} JOIN dbo.Users b ON b.UserId={next};
            UPDATE r SET Purpose=r.Purpose FROM dbo.DepartmentRequests r JOIN @todo t ON t.RequestId=r.RequestId;
            """,ct);
        return true;
    }
}
