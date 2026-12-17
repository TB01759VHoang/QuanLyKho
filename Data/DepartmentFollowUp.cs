using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed partial class DepartmentRequestService
{
    private bool? followUp;
    private async Task<bool> HasFollowUpAsync(CancellationToken ct) => followUp ??=
        await db.Database.SqlQueryRaw<int>("SELECT CASE WHEN OBJECT_ID('dbo.DepartmentHandoffs','U') IS NULL THEN 0 ELSE 1 END AS Value")
            .SingleAsync(ct) == 1;

    private sealed record RevisionLine(int ProductId, decimal Quantity, bool Targeted);
    private sealed record LineUnit(int LineId, string UnitName);
    private sealed record Handoff(int IssueId, string Receiver, DateTime ReceivedAt);

    private async Task CheckRevisionAsync(int id, int actor, string? explanation, CancellationToken ct)
    {
        var revision = await db.DepartmentRequestEvents.Where(e => e.RequestId == id && e.Action == "REVISION")
            .OrderByDescending(e => e.EventId).Select(e => e.EventId).FirstOrDefaultAsync(ct);
        if (revision == 0) return;
        RevisionLine[] before = await HasFollowUpAsync(ct)
            ? await db.Database.SqlQuery<RevisionLine>($"SELECT ProductId,Quantity,Targeted FROM dbo.DepartmentRevisionLines WHERE EventId={revision}").ToArrayAsync(ct)
            : [];
        var current = await db.DepartmentRequestLines.Where(l => l.RequestId == id).ToDictionaryAsync(l => l.ProductId,l => l.Quantity,ct);
        // For a targeted request, changing another product cannot satisfy the review.
        bool changed = before.Any(l => l.Targeted)
            ? before.Any(l => l.Targeted && current.GetValueOrDefault(l.ProductId) != l.Quantity)
            : before.Length > 0 && (current.Count != before.Length || before.Any(l => current.GetValueOrDefault(l.ProductId) != l.Quantity));
        if (before.Length == 0)
            changed = await db.DepartmentRequestEvents.AnyAsync(e => e.RequestId == id && e.EventId > revision
                && e.Action == "EDITED" && e.Note.Contains("số lượng"),ct);
        var review=await ReviewAsync(id,ct);
        if(review.Length>0)
        {
            var original=review[0];
            var targets=review.Where(l=>l.Targeted).ToArray();
            var request=await db.DepartmentRequests.AsNoTracking().SingleAsync(r=>r.RequestId==id,ct);
            changed=original.Kind switch
            {
                "warehouse"=>request.WarehouseId!=original.WarehouseId,
                "purpose"=>request.Purpose!=original.Purpose,
                "product"=>targets.Length>0?targets.All(l=>!current.ContainsKey(l.ProductId)):
                    !current.Keys.ToHashSet().SetEquals(review.Select(l=>l.ProductId)),
                _=>targets.Length==0?changed:targets.All(l=>current.GetValueOrDefault(l.ProductId)!=l.Quantity&&
                    (l.Suggested==null||current.GetValueOrDefault(l.ProductId)<=l.Suggested))
            };
            if(!changed&&string.IsNullOrWhiteSpace(explanation))
                throw Invalid("Cần sửa đúng từng nội dung được đánh dấu hoặc giải trình khi giữ nguyên hay vượt mức đề nghị.");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DepartmentReviewContext SET Explanation={explanation} WHERE EventId={revision}",ct);
        }
        if (!changed && string.IsNullOrWhiteSpace(explanation))
            throw Invalid("Trưởng phòng đã yêu cầu sửa. Hãy điều chỉnh số lượng hoặc giải trình khi giữ nguyên.");
        if (explanation?.Trim().Length > 450) throw Invalid("Giải trình tối đa 450 ký tự.");
        if (!string.IsNullOrWhiteSpace(explanation)) Event(id,actor,"EXPLAIN","Giải trình của người lập. "+explanation.Trim());
    }

    public async Task AcknowledgeAsync(ClaimsPrincipal user, int id, int issueId, CancellationToken ct)
    {
        var actor = await ActorAsync(user,ct);
        if (actor.DepartmentId is null || !await HasFollowUpAsync(ct)) throw new UnauthorizedAccessException();
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        var request = await db.DepartmentRequests.FromSqlInterpolated($"SELECT * FROM dbo.DepartmentRequests WITH(UPDLOCK,HOLDLOCK) WHERE RequestId={id}")
            .SingleOrDefaultAsync(ct);
        if (request is null || await OwnerAsync(request,ct) != actor.UserId || request.DepartmentId != actor.DepartmentId)
            throw new UnauthorizedAccessException();
        if (!await db.Database.SqlQuery<int>($"""
                SELECT i.IssueId AS Value FROM dbo.DepartmentIssues i JOIN dbo.StockPostings p ON p.DepartmentIssueId=i.IssueId
                WHERE i.DepartmentRequestId={id} AND i.IssueId={issueId}
                """).AnyAsync(ct)) throw Invalid("Không tìm thấy đợt cấp đã ghi sổ.");
        if(await ReviewsAsync(ct)&&await db.Database.SqlQuery<int>($"SELECT IssueId AS Value FROM dbo.DepartmentLegacyReceipts WHERE IssueId={issueId}").AnyAsync(ct))
            throw Invalid("Chứng từ lịch sử do quản lý đối chiếu theo biên bản cũ.");
        if(await ReviewsAsync(ct)&&(await CasesAsync(id,ct)).Any(c=>c.IssueId==issueId&&c.Resolution==null))
            throw Invalid("Đợt cấp đang có sai lệch. Cần đối soát trước khi xác nhận đủ.");
        if (!await db.Database.SqlQuery<int>($"SELECT IssueId AS Value FROM dbo.DepartmentHandoffs WHERE IssueId={issueId}").AnyAsync(ct))
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.DepartmentHandoffs(IssueId,ReceiverUserId) VALUES({issueId},{actor.UserId})",ct);
            Event(id,actor.UserId,"RECEIVED",$"Xác nhận thực nhận đợt cấp #{issueId}.");
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);
    }

    public async Task<IQueryable<DepartmentRequest>> WorkAsync(ClaimsPrincipal user, CancellationToken ct)
    {
        var actor = await ActorAsync(user,ct);
        var visible = await VisibleAsync(user,ct);
        int department = actor.DepartmentId ?? -1;
        int[] assigned = Access.AssignedWarehouses(user);
        var review=await DepartmentsAsync(user,actor,ct);
        bool manager = Access.Can(user,Access.DepartmentWarehouseApprove);
        bool issuer = Access.Can(user,Access.DepartmentIssue);
        bool admin = user.IsInRole(Access.Admin);
        var mine=await OwnedAsync(actor.UserId,ct);
        var shifts=await ShiftsAsync(user,actor,ct);
        var helpers=await AssistsAsync(user,ct);
        var work = visible.Where(r =>
            (helpers.Contains(r.WarehouseId)&&(r.Status=="APPROVED"||r.Status=="PARTIALLY_ISSUED")) ||
            (r.DepartmentId == department && mine.Contains(r.RequestId) && r.Status == "DRAFT"
                && db.DepartmentRequestEvents.Any(e => e.RequestId == r.RequestId && e.Action == "REVISION"))
            || (r.Status == "SUBMITTED" && review.Contains(r.DepartmentId) && r.CreatedByUserId != actor.UserId && !mine.Contains(r.RequestId))
            || ((admin || assigned.Contains(r.WarehouseId) || shifts.Contains(r.WarehouseId)) &&
                ((r.Status == "DEPARTMENT_APPROVED" && manager && r.CreatedByUserId != actor.UserId && !mine.Contains(r.RequestId) && r.DepartmentApprovedByUserId != actor.UserId)
                || (issuer && (r.Status == "APPROVED" || r.Status == "PARTIALLY_ISSUED")))));
        if (!await HasFollowUpAsync(ct)) return work;
        if(await ReviewsAsync(ct))
        {
            var open=db.Database.SqlQueryRaw<int>("""
                SELECT i.DepartmentRequestId AS Value FROM dbo.DepartmentIssues i
                WHERE NOT EXISTS(SELECT 1 FROM dbo.DepartmentHandoffs h WHERE h.IssueId=i.IssueId)
                AND NOT EXISTS(SELECT 1 FROM dbo.DepartmentLegacyReceipts a WHERE a.IssueId=i.IssueId)
                AND NOT EXISTS(SELECT 1 FROM dbo.DepartmentReceiptCases c WHERE c.IssueId=i.IssueId AND c.ResolvedAt IS NULL)
                """);
            var reviewCases=db.Database.SqlQueryRaw<int>("""
                SELECT i.DepartmentRequestId AS Value FROM dbo.DepartmentIssues i
                WHERE NOT EXISTS(SELECT 1 FROM dbo.DepartmentHandoffs h WHERE h.IssueId=i.IssueId)
                AND (EXISTS(SELECT 1 FROM dbo.DepartmentLegacyReceipts a WHERE a.IssueId=i.IssueId AND a.CheckedAt IS NULL)
                    OR EXISTS(SELECT 1 FROM dbo.DepartmentReceiptCases c WHERE c.IssueId=i.IssueId AND c.ResolvedAt IS NULL))
                """);
            return visible.Where(r=>work.Select(w=>w.RequestId).Contains(r.RequestId)
                ||(r.DepartmentId==department&&mine.Contains(r.RequestId)&&open.Contains(r.RequestId))
                ||(manager&&(admin||assigned.Contains(r.WarehouseId))&&reviewCases.Contains(r.RequestId)));
        }
        var pending = db.Database.SqlQueryRaw<int>("""
            SELECT d.DepartmentRequestId AS Value FROM dbo.DepartmentIssues d
            JOIN dbo.StockPostings p ON p.DepartmentIssueId=d.IssueId
            WHERE NOT EXISTS(SELECT 1 FROM dbo.DepartmentHandoffs h WHERE h.IssueId=d.IssueId)
            """);
        return visible.Where(r => work.Select(w=>w.RequestId).Contains(r.RequestId) ||
            (r.DepartmentId == department && mine.Contains(r.RequestId) && pending.Contains(r.RequestId)));
    }
}
