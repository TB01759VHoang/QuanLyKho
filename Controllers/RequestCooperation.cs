using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;

namespace QuanLyKho.Controllers;
public sealed record RequestReader(int UserId,string UserName,bool Shared);
public sealed record SharedLine(string RequestCode,string Status,string ProductCode,string UnitName,decimal Quantity);
public sealed partial class DepartmentRequestsController
{
    [HttpGet,ResponseCache(NoStore=true,Location=ResponseCacheLocation.None)]
    public async Task<IActionResult> Photo(int id,int caseId,CancellationToken ct)
    {
        var model=await service.DetailsAsync(User,id,Guid.NewGuid(),ct);
        if(model==null||!(model.CanReceive||model.CanInvestigate)||!await service.HasDecisions(ct))return NotFound();
        var photo=await db.Database.SqlQuery<ReceiptPhoto>($"""
            SELECT f.Bytes,f.FileType FROM dbo.ReceiptPhotos f JOIN dbo.DepartmentReceiptCases c ON f.CaseId=c.CaseId
            JOIN dbo.DepartmentIssues i ON i.IssueId=c.IssueId WHERE f.CaseId={caseId} AND i.DepartmentRequestId={id}
            """).SingleOrDefaultAsync(ct);
        if(photo==null)return NotFound();
        Response.Headers.XContentTypeOptions="nosniff";
        return File(photo.Bytes,"application/octet-stream",$"bien-ban-{caseId}.{photo.FileType}");
    }

    [HttpPost,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Replacement(int caseId,CancellationToken ct)
    {
        try{return RedirectToAction(nameof(Details),new{id=await service.ReplaceAsync(User,caseId,ct)});}
        catch(UnauthorizedAccessException){return Forbid();}
        catch(DepartmentRequestException e){return Conflict(e.Message);}
    }

    private IQueryable<RequestReader> Readers(int id)=>db.Database.SqlQuery<RequestReader>($"""
        SELECT DISTINCT u.UserId,u.UserName,CONVERT(bit,CASE WHEN d.ReaderId IS NULL THEN 0 ELSE 1 END) Shared
        FROM dbo.DepartmentOwners o JOIN dbo.Employees e ON e.DepartmentId=o.DepartmentId JOIN dbo.Users u ON e.EmployeeId=u.EmployeeId
        JOIN dbo.UserRoles l ON l.UserId=u.UserId JOIN dbo.RolePermissions p ON p.RoleId=l.RoleId JOIN dbo.Permissions k ON k.PermissionId=p.PermissionId
        LEFT JOIN dbo.DepartmentReaders d ON d.ReaderId=u.UserId AND d.OwnerId=o.OwnerId AND d.RequestId=o.RequestId
        WHERE o.RequestId={id} AND o.OwnerId={ActorId} AND u.UserId<>o.OwnerId AND e.IsActive=1 AND u.IsActive=1
          AND k.PermissionCode='DEPARTMENT_REQUEST_CREATE'
        """);
    private IQueryable<SharedLine> SharedLines()=>db.Database.SqlQuery<SharedLine>($"""
        SELECT r.RequestCode,r.Status,p.ProductCode,ISNULL(s.UnitName,u.UnitName) UnitName,l.Quantity
        FROM dbo.DepartmentReaders d JOIN dbo.DepartmentOwners o ON d.RequestId=o.RequestId AND d.OwnerId=o.OwnerId
        JOIN dbo.DepartmentRequests r ON r.RequestId=d.RequestId JOIN dbo.Users a ON a.UserId=d.ReaderId
        JOIN dbo.Employees e ON e.EmployeeId=a.EmployeeId AND e.DepartmentId=o.DepartmentId
        JOIN dbo.DepartmentRequestLines l ON l.RequestId=r.RequestId JOIN dbo.Products p ON p.ProductId=l.ProductId
        JOIN dbo.Units u ON u.UnitId=p.UnitId LEFT JOIN dbo.DepartmentLineUnits s ON s.LineId=l.LineId
        WHERE d.ReaderId={ActorId} AND r.Status<>'DRAFT' AND e.IsActive=1 AND a.IsActive=1
        """);

    [HttpPost,Authorize(Policy=Access.DepartmentCreate)]
    public async Task<IActionResult> Share(int id,int reader,bool revoke,CancellationToken ct)
    {
        if(!ModelState.IsValid||!await service.HasDecisions(ct))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        int actor=ActorId;
        var model=await service.DetailsAsync(User,id,Guid.NewGuid(),ct);
        if(model?.CanCopy!=true)return Forbid();
        var member=await Readers(id).SingleOrDefaultAsync(r=>r.UserId==reader,ct);
        if(member==null||member.Shared!=revoke)return Conflict("Kiểm tra lại người phối hợp và tình trạng chia sẻ.");
        if(revoke)await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.DepartmentReaders WHERE RequestId={id} AND ReaderId={reader}",ct);
        else await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE dbo.DepartmentReaders WHERE RequestId={id} AND ReaderId={reader};
            INSERT dbo.DepartmentReaders(RequestId,OwnerId,ReaderId) VALUES({id},{actor},{reader})
            """,ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
            VALUES({actor},{(revoke?"UNSHARE_LINES":"SHARE_LINES")},'DepartmentRequests',{id.ToString()},{member.UserName},SYSUTCDATETIME())
            """,ct);
        await tx.CommitAsync(ct);
        return RedirectToAction(nameof(Details),new{id});
    }
}
