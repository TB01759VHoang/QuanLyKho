using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class DepartmentRequestService
{
    private bool? reviewsReady;
    private async Task<bool> ReviewsAsync(CancellationToken ct)=>reviewsReady??=
        await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.DepartmentEligibleReviewers') IS NOT NULL").AnyAsync(ct);
    private async Task<int[]> DepartmentsAsync(ClaimsPrincipal user,Actor actor,CancellationToken ct)
    {
        if(!Access.Can(user,Access.DepartmentRead))return [];
        if(!Access.Can(user,Access.DepartmentApprove)&&!await ReviewsAsync(ct))return [];
        if(!await ReviewsAsync(ct)||user.IsInRole(Access.Admin))return actor.DepartmentId is int id?[id]:[];
        return await db.Database.SqlQuery<int>($"SELECT DepartmentId AS Value FROM dbo.DepartmentEligibleReviewers WHERE UserId={actor.UserId}").ToArrayAsync(ct);
    }

    private async Task<bool> HasReviewerAsync(DepartmentRequest r,CancellationToken ct)
    {
        if(!await ReviewsAsync(ct))return true;
        var owner=await OwnerAsync(r,ct);
        if(await HasOwnersAsync(ct))
            return await db.Database.SqlQuery<int>($"""
                SELECT h.UserId AS Value FROM dbo.DepartmentEligibleReviewers h
                WHERE h.DepartmentId={r.DepartmentId} AND h.UserId NOT IN({r.CreatedByUserId},{owner})
                AND EXISTS(SELECT 1 FROM dbo.DepartmentWarehouseReviewers w JOIN dbo.Users u ON u.UserId=w.UserId
                 JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId JOIN dbo.UserRoles ur ON ur.UserId=u.UserId
                 JOIN dbo.RolePermissions rp ON ur.RoleId=rp.RoleId JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
                 WHERE p.PermissionCode='DEPARTMENT_WAREHOUSE_APPROVE' AND w.WarehouseId={r.WarehouseId}
                 AND e.IsActive=1 AND u.IsActive=1 AND u.UserId NOT IN(h.UserId,{r.CreatedByUserId},{owner}))
                """).AnyAsync(ct);
        return await db.Database.SqlQuery<int>($"""
            SELECT h.UserId AS Value FROM dbo.DepartmentEligibleReviewers h
            WHERE h.DepartmentId={r.DepartmentId} AND h.UserId<>{r.CreatedByUserId} AND h.UserId<>{owner}
            AND EXISTS(SELECT 1 FROM dbo.Users u JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
            JOIN dbo.WarehouseEmployees w ON w.EmployeeId=e.EmployeeId
            JOIN dbo.UserRoles ur ON ur.UserId=u.UserId JOIN dbo.RolePermissions rp ON ur.RoleId=rp.RoleId
            JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId WHERE u.IsActive=1 AND e.IsActive=1
              AND p.PermissionCode='DEPARTMENT_WAREHOUSE_APPROVE' AND w.WarehouseId={r.WarehouseId}
              AND u.UserId<>h.UserId AND u.UserId<>{r.CreatedByUserId} AND u.UserId<>{owner})
            """).AnyAsync(ct);
    }
    private async Task<bool> CanReviewAsync(ClaimsPrincipal user,Actor actor,DepartmentRequest request,CancellationToken ct)
    {
        if(!(await DepartmentsAsync(user,actor,ct)).Contains(request.DepartmentId))return false;
        return request.Status=="SUBMITTED"||(request.DepartmentId==actor.DepartmentId&&Access.Can(user,Access.DepartmentApprove));
    }
    private const string NoApprover="Chưa có hai người duyệt độc lập cho phòng và kho này. Phiếu được giữ ở nháp. Quản trị viên cần phân công người duyệt.";
    public async Task<ReviewRoster> RosterAsync(CancellationToken ct)
    {
        var departments=await db.Departments.AsNoTracking().OrderBy(d=>d.DepartmentName).ToArrayAsync(ct);
        if(!await ReviewsAsync(ct))return new(departments,[],[]);
        var people=await db.Database.SqlQueryRaw<ReviewerOption>("""
            SELECT r.UserId,u.UserName,d.DepartmentName FROM dbo.DepartmentReviewers r JOIN dbo.Users u ON r.UserId=u.UserId
            JOIN dbo.Departments d ON d.DepartmentId=r.DepartmentId ORDER BY d.DepartmentName,u.UserName
            """).ToArrayAsync(ct);
        var delegates=await db.Database.SqlQueryRaw<DelegateEntry>("""
            SELECT a.DelegationId,d.DepartmentName,u.UserName,a.Reason,a.ExpiresAt FROM dbo.DepartmentDelegations a
            JOIN dbo.Departments d ON d.DepartmentId=a.DepartmentId JOIN dbo.Users u ON a.Reviewer=u.UserId
            WHERE a.RevokedAt IS NULL AND a.ExpiresAt>SYSUTCDATETIME() ORDER BY a.ExpiresAt
            """).ToArrayAsync(ct);
        return new(departments,people,delegates);
    }
    public async Task DelegateAsync(ClaimsPrincipal user,int department,int reviewer,int days,string? reason,long? revoke,CancellationToken ct,DateOnly? starts=null)
    {
        if(!await ReviewsAsync(ct))throw new UnauthorizedAccessException();
        var actor=await ActorAsync(user,ct);
        bool admin=user.IsInRole(Access.Admin);
        if(!admin&&(!Access.Can(user,Access.DepartmentApprove)||actor.DepartmentId!=department))throw new UnauthorizedAccessException();
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var upgraded=await WorkDesk.Ready(db,ct);
        if(revoke.HasValue){
            var changed=await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DepartmentDelegations SET RevokedAt=SYSUTCDATETIME(),RevokedBy={actor.UserId}
                WHERE DelegationId={revoke.Value} AND RevokedAt IS NULL AND ExpiresAt>SYSUTCDATETIME()
                  AND ({admin}=1 OR (AssignedBy={actor.UserId} AND DepartmentId={department}))
                """,ct);
            if(changed!=1)throw Invalid("Phân công đã hết hạn hoặc không thuộc quyền của bạn.");
        }else{
            if(days is <1 or >30||string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>300||reviewer==actor.UserId
               ||starts<WarehouseTime.Today||starts>WarehouseTime.Today.AddYears(1)
               ||!await db.Departments.AnyAsync(d=>d.DepartmentId==department,ct))
                throw Invalid("Chọn phòng, người khác, ngày bắt đầu trong một năm tới, thời hạn 1 đến 30 ngày và nhập lý do.");
            var eligible=await db.Database.SqlQuery<int>($"""
                SELECT u.UserId AS Value FROM dbo.Users u JOIN dbo.Employees e ON e.EmployeeId=u.EmployeeId
                WHERE u.UserId={reviewer} AND e.IsActive=1 AND u.IsActive=1
                AND (EXISTS(SELECT 1 FROM dbo.DepartmentReviewers h WHERE h.UserId=u.UserId)
                 OR ({upgraded}=1 AND e.DepartmentId={department} AND EXISTS(
                   SELECT 1 FROM dbo.UserRoles ur JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId
                   JOIN dbo.Permissions p ON p.PermissionId=rp.PermissionId
                   WHERE ur.UserId=u.UserId AND p.PermissionCode='DEPARTMENT_REQUEST_READ')))
                """).AnyAsync(ct);
            if(!eligible)throw Invalid("Chọn người có quyền yêu cầu cùng phòng hoặc một trưởng phòng đang hoạt động.");
            var start=starts.HasValue&&starts>WarehouseTime.Today?WarehouseTime.StartUtc(starts.Value):DateTime.UtcNow;
            var end=start.AddDays(days);
            if(await db.Database.SqlQuery<int>($"""
                SELECT 1 AS Value FROM dbo.DepartmentDelegations WITH(UPDLOCK,HOLDLOCK)
                WHERE DepartmentId={department} AND Reviewer={reviewer} AND RevokedAt IS NULL AND ExpiresAt>{start}
                """).AnyAsync(ct))throw Invalid("Người này đã có phân công. Kiểm tra lại thời hạn hoặc thu hồi trước khi cấp mới.");
            if(upgraded)await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DepartmentDelegations(DepartmentId,Reviewer,AssignedBy,StartsAt,ExpiresAt,Reason)
                VALUES({department},{reviewer},{actor.UserId},{start},{end},{reason.Trim()})
                """,ct);
            else if(starts==null&&admin)await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DepartmentDelegations(DepartmentId,Reviewer,AssignedBy,ExpiresAt,Reason)
                VALUES({department},{reviewer},{actor.UserId},{end},{reason.Trim()})
                """,ct);
            else throw Invalid("Cần nâng cấp cơ sở dữ liệu 056.");
        }
        await tx.CommitAsync(ct);
    }

    private async Task<ReviewDetail[]> ReviewAsync(int id,CancellationToken ct)
    {
        if(!await ReviewsAsync(ct))return [];
        return await db.Database.SqlQuery<ReviewDetail>($"""
           SELECT c.EventId,c.Kind,e.Note,c.WarehouseId,w.WarehouseName,c.Purpose,c.Explanation,l.ProductId,
             CONCAT(p.ProductCode,N' · ',p.ProductName) Product,u.UnitName Unit,l.Quantity,l.Targeted,l.Suggested,l.Instruction
           FROM dbo.DepartmentReviewContext c JOIN dbo.DepartmentRequestEvents e ON e.EventId=c.EventId
           JOIN dbo.Warehouses w ON w.WarehouseId=c.WarehouseId JOIN dbo.DepartmentRevisionLines l ON l.EventId=c.EventId
           JOIN dbo.Products p ON p.ProductId=l.ProductId JOIN dbo.Units u ON u.UnitId=p.UnitId
           WHERE c.EventId=(SELECT MAX(EventId) FROM dbo.DepartmentRequestEvents WHERE RequestId={id} AND Action='REVISION')
           ORDER BY l.ProductId
           """).ToArrayAsync(ct);
    }
    private async Task SaveReviewAsync(DepartmentRequest r,long eventId,string? kind,ReviewInput[]? rows,int targetProduct,CancellationToken ct)
    {
        if(!await ReviewsAsync(ct))return;
        kind??="quantity";
        if(kind is not ("quantity" or "warehouse" or "purpose" or "product")) throw Invalid("Chọn nội dung cần sửa.");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.DepartmentReviewContext(EventId,Kind,WarehouseId,Purpose) VALUES({eventId},{kind},{r.WarehouseId},{r.Purpose})",ct);
        var selected=(rows??[]).Where(i=>i.Selected||i.Suggested.HasValue||!string.IsNullOrWhiteSpace(i.Instruction)).ToArray();
        if(selected.GroupBy(i=>i.ProductId).Any(g=>g.Count()>1))throw Invalid("Không được lặp dòng cần chỉnh.");
        foreach(var target in selected)
        {
            if(target.Suggested<=0||target.Instruction?.Length>200||kind!="quantity"&&target.Suggested.HasValue)
                throw Invalid("Số đề nghị phải dương và chỉ áp dụng khi sửa số lượng.");
        }
        var ids=selected.Select(x=>x.ProductId).ToArray();
        if(await db.DepartmentRequestLines.CountAsync(l=>l.RequestId==r.RequestId&&ids.Contains(l.ProductId),ct)!=ids.Length)
            throw Invalid("Sản phẩm cần sửa phải thuộc yêu cầu.");
        var json=System.Text.Json.JsonSerializer.Serialize(selected);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DepartmentRevisionLines(EventId,ProductId,Quantity,Targeted,Suggested,Instruction)
            SELECT {eventId},l.ProductId,l.Quantity,CASE WHEN l.ProductId={targetProduct} OR i.ProductId IS NOT NULL THEN 1 ELSE 0 END,i.Suggested,i.Instruction
            FROM dbo.DepartmentRequestLines l
            LEFT JOIN OPENJSON({json}) WITH(ProductId int,Suggested int,Instruction nvarchar(200)) i ON i.ProductId=l.ProductId
            WHERE l.RequestId={r.RequestId}
            """,ct);
    }

    private async Task<ReceiptCase[]> CasesAsync(int id,CancellationToken ct)=>await db.Database.SqlQuery<ReceiptCase>($"""
        SELECT c.CaseId,c.IssueId,c.LineId,c.Expected,c.Actual,c.Reason,a.UserName Reporter,c.ReportedAt,b.UserName Reviewer,c.Resolution
        FROM dbo.DepartmentReceiptCases c JOIN dbo.DepartmentIssues i ON i.IssueId=c.IssueId
        JOIN dbo.Users a ON a.UserId=c.Reporter LEFT JOIN dbo.Users b ON b.UserId=c.ResolvedBy
        WHERE i.DepartmentRequestId={id} ORDER BY c.CaseId
        """).ToArrayAsync(ct);
    private async Task<LegacyReceipt[]> LegacyAsync(int id,CancellationToken ct)=>await db.Database.SqlQuery<LegacyReceipt>($"""
        SELECT l.IssueId,l.Evidence,u.UserName Reviewer FROM dbo.DepartmentLegacyReceipts l
        JOIN dbo.DepartmentIssues i ON i.IssueId=l.IssueId LEFT JOIN dbo.Users u ON u.UserId=l.CheckedBy WHERE i.DepartmentRequestId={id}
        """).ToArrayAsync(ct);

    public async Task InvestigateAsync(ClaimsPrincipal user,int id,int issue,int line,decimal? actual,string? reason,string action,int? caseId,CancellationToken ct,string decision="VERIFIED",ReceiptPhoto? photo=null)
    {
        if(!await ReviewsAsync(ct)||string.IsNullOrWhiteSpace(reason)||reason.Trim().Length>450)
            throw Invalid("Nhập lý do hoặc căn cứ đối chiếu, tối đa 450 ký tự.");
        var actor=await ActorAsync(user,ct);
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var r=await db.DepartmentRequests.FromSqlInterpolated($"SELECT * FROM dbo.DepartmentRequests WITH(UPDLOCK,HOLDLOCK) WHERE RequestId={id}").SingleOrDefaultAsync(ct);
        if(r==null||!await db.Database.SqlQuery<int>($"""
            SELECT i.IssueId AS Value FROM dbo.DepartmentIssues i JOIN dbo.StockPostings s ON s.DepartmentIssueId=i.IssueId
            WHERE i.IssueId={issue} AND i.DepartmentRequestId={id} AND NOT EXISTS(SELECT 1 FROM dbo.DepartmentHandoffs h WHERE h.IssueId=i.IssueId)
            """).AnyAsync(ct))throw Invalid("Đợt cấp không hợp lệ hoặc đã xác nhận đủ.");
        if(action=="report")
        {
            if(await OwnerAsync(r,ct)!=actor.UserId||r.DepartmentId!=actor.DepartmentId)throw new UnauthorizedAccessException();
            var qty=await db.Database.SqlQuery<decimal>($"SELECT SUM(Quantity) AS Value FROM dbo.DepartmentIssueLines WHERE IssueId={issue} AND RequestLineId={line} GROUP BY RequestLineId").SingleOrDefaultAsync(ct);
            if(qty<=0||!actual.HasValue||actual<0||actual>9999999999999999m||actual!=decimal.Truncate(actual.Value))
                throw Invalid("Chọn đúng dòng đã cấp và nhập số thực nhận nguyên từ 0 trở lên.");
            if((await CasesAsync(id,ct)).Any(c=>c.IssueId==issue&&c.LineId==line&&c.Resolution==null))
                throw Invalid("Dòng này đang chờ đối soát.");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DepartmentReceiptCases(IssueId,LineId,Expected,Actual,Reason,Reporter)
                VALUES({issue},{line},{qty},{actual},{reason.Trim()},{actor.UserId})
                """,ct);
            if(photo!=null)
            {
                if(!await HasDecisions(ct))throw Invalid("Cần cập nhật dữ liệu 052 trước khi đính kèm.");
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.ReceiptPhotos(CaseId,FileType,Bytes)
                    SELECT CaseId,{photo.FileType},{photo.Bytes} FROM dbo.DepartmentReceiptCases
                    WHERE IssueId={issue} AND LineId={line} AND ResolvedAt IS NULL
                    """,ct);
            }
            Event(id,actor.UserId,"DISCREPANCY",$"Báo lệch đợt #{issue}, dòng {line}. Thực nhận {actual:0} trên {qty:0}. Xem biên bản sai lệch.");
        }
        else
        {
            if(!Access.Can(user,Access.DepartmentWarehouseApprove)||!Access.CanAccess(user,r.WarehouseId)||r.CreatedByUserId==actor.UserId||await OwnerAsync(r,ct)==actor.UserId)
                throw new UnauthorizedAccessException();
            int changed=action switch
            {
                "verify"=>await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentLegacyReceipts SET CheckedAt=SYSUTCDATETIME(),CheckedBy={actor.UserId},Evidence={reason.Trim()} WHERE IssueId={issue} AND CheckedAt IS NULL",ct),
                "resolve"=>await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentReceiptCases SET ResolvedAt=SYSUTCDATETIME(),ResolvedBy={actor.UserId},Resolution={reason.Trim()} WHERE IssueId={issue} AND CaseId={caseId} AND ResolvedAt IS NULL",ct),
                _=>0
            };
            if(changed!=1)throw Invalid("Biên bản đã đổi hoặc không thuộc đợt này.");
            if(action=="resolve"&&await HasDecisions(ct))
            {
                if(decision is not ("VERIFIED" or "COUNT" or "REPLACE"))throw Invalid("Chọn hướng giải quyết sai lệch.");
                int linked=await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.ReceiptActions(CaseId,IssueId,LineId,Decision)
                    SELECT c.CaseId,c.IssueId,c.LineId,{decision} FROM dbo.DepartmentReceiptCases c
                    WHERE c.CaseId={caseId} AND ({decision}<>'REPLACE' OR (c.Actual<c.Expected AND NOT EXISTS(
                        SELECT 1 FROM dbo.ReceiptActions a WHERE a.IssueId=c.IssueId AND a.LineId=c.LineId AND a.Decision='REPLACE')))
                    """,ct);
                if(linked!=1)throw Invalid("Chỉ cấp bù một lần cho số lượng thiếu đã xác minh trong cùng đợt.");
            }
            Event(id,actor.UserId,"RECONCILED",$"Đã đối soát đợt #{issue}. {reason.Trim()}");
        }
        await db.SaveChangesAsync(ct);await tx.CommitAsync(ct);
    }
}
