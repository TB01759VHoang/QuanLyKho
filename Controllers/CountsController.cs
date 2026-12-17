using System.Data;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy = Access.WarehouseRead)]
public sealed partial class CountsController(WarehouseDbContext db, StockPostingService posting, IDataProtectionProvider protection, CodeGenerator codes, CountShortageWorkflow? shortage = null) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(ListFilter filter, CancellationToken ct)
    {
        if (filter.WarehouseId.HasValue && !Access.CanAccess(User, filter.WarehouseId.Value)) return Forbid();
        await ListQuery.PrepareAsync(db, User, filter, ["NEW", "COUNTING", "APPROVED", "CLOSED", "CANCELLED"], ct);
        var counts = db.StockChecks.AsNoTracking();
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            counts = counts.Where(row => assigned.Contains(row.WarehouseId));
        }
        if (filter.WarehouseId.HasValue) counts = counts.Where(row => row.WarehouseId == filter.WarehouseId);
        if (!string.IsNullOrWhiteSpace(filter.Status)) counts = counts.Where(row => row.Status == filter.Status);
        if (!string.IsNullOrWhiteSpace(filter.Search)) counts = counts.Where(row => row.CheckCode.Contains(filter.Search));
        if (filter.From.HasValue) counts = counts.Where(row => row.CheckDate >= filter.From.Value);
        if (filter.To.HasValue) counts = counts.Where(row => row.CheckDate <= filter.To.Value);
        var rows = from count in counts
                   join warehouse in db.Warehouses on count.WarehouseId equals warehouse.WarehouseId
                   orderby count.StockCheckId descending
                   select new CountSummary(count.StockCheckId, count.CheckCode, warehouse.WarehouseCode, count.CheckDate, count.Status);
        return View(await ListQuery.PageAsync(rows, filter, ct));
    }

    [HttpGet, Authorize(Policy = Access.Count)]
    public async Task<IActionResult> Create(int warehouseId, CancellationToken ct,bool blind=false)
    {
        if (warehouseId > 0 && !Access.CanAccess(User, warehouseId)) return Forbid();
        var form = new CountForm { WarehouseId = warehouseId, Warehouses = await ChoicesAsync(ct) };
        if (warehouseId > 0)
        {
            if (!await db.Warehouses.AnyAsync(row => row.WarehouseId == warehouseId && row.IsActive, ct)) return NotFound();
            var rows = await (from stock in db.Stock
                              join product in db.Products on stock.ProductId equals product.ProductId
                              join location in db.WarehouseLocations on stock.LocationId equals location.LocationId
                              where stock.WarehouseId == warehouseId
                              orderby product.ProductCode, location.LocationCode
                              select new CountSource(stock.StockId, stock.ProductId, stock.LocationId,
                                  product.ProductCode + " · " + product.ProductName, location.LocationCode, stock.Quantity, stock.UpdatedAt)).ToListAsync(ct);
            form.Sources = rows;
            form.Lines = rows.Select(row => new CountLineInput { StockId = row.StockId }).ToList();
            form.Blind=blind;
            await CountTeamAsync(form,ct);
            form.Snapshot = Protector().Protect(JsonSerializer.Serialize(new CountSnapshot(warehouseId,rows,blind)));
        }
        return View(form);
    }

    [HttpPost, Authorize(Policy = Access.Count)]
    public async Task<IActionResult> Create(CountForm form, CancellationToken ct)
    {
        if (!Access.CanAccess(User, form.WarehouseId) ||
            !int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId)) return Forbid();
        CountSnapshot? snapshot;
        try { snapshot = JsonSerializer.Deserialize<CountSnapshot>(Protector().Unprotect(form.Snapshot)); }
        catch (Exception error) when (error is CryptographicException or JsonException or ArgumentNullException)
        {
            return BadRequest("Ảnh chụp kiểm kê không hợp lệ. Hãy mở lại biểu mẫu.");
        }
        if (snapshot is null || snapshot.WarehouseId != form.WarehouseId || snapshot.Sources.Count == 0) return BadRequest();
        form.Sources = snapshot.Sources;
        form.Blind=snapshot.Blind;
        await CountTeamAsync(form,ct);
        if(form.Blind&&form.Lines.Any(l=>!l.ActualQuantity.HasValue))
            ModelState.AddModelError("","Cần nộp đủ kết quả khi đếm độc lập. Ô không có hàng nhập 0.");
        form.Warehouses = await ChoicesAsync(ct);
        var sources = snapshot.Sources.ToDictionary(row => row.StockId);
        if (!form.Warehouses.Any(row => row.Value == form.WarehouseId.ToString()))
            ModelState.AddModelError(nameof(form.WarehouseId), "Chọn kho đang hoạt động.");
        if (form.Lines.Count != sources.Count || form.Lines.Select(line => line.StockId).Distinct().Count() != sources.Count ||
            form.Lines.Any(line => !sources.ContainsKey(line.StockId) ||
                line.ActualQuantity.HasValue && !DocumentRules.IsAmount(line.ActualQuantity.Value)))
            ModelState.AddModelError("", "Mỗi ô và SKU cần một dòng kiểm kê, số thực tế không âm và tối đa hai chữ số thập phân.");

        if (!ModelState.IsValid)
        {
            Normalize(form);
            return View(form);
        }

        var count = new StockCheck
        {
            CheckCode = form.Code.Trim(), WarehouseId = form.WarehouseId, CreatedBy = employeeId,
            CheckDate = WarehouseTime.Today,
            EnforceRecount = await db.Database.SqlQuery<bool>($"""
                SELECT RecountEnabled AS Value FROM dbo.WarehouseOperations WHERE WarehouseId={form.WarehouseId}
                """).SingleOrDefaultAsync(ct)
        };
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock",ct);
        var live=await db.Stock.AsNoTracking().Where(s=>s.WarehouseId==form.WarehouseId).ToDictionaryAsync(s=>s.StockId,ct);
        if(live.Count!=sources.Count||sources.Values.Any(s=>!live.TryGetValue(s.StockId,out var row)||row.Quantity!=s.Quantity||row.UpdatedAt!=s.StockVersion))
        {
            TempData["Error"]="Kho vừa có biến động. Chụp lại số liệu và kiểm lại trước khi lưu.";
            return RedirectToAction(nameof(Create),new{warehouseId=form.WarehouseId,blind=form.Blind});
        }
        try
        {
            db.StockChecks.Add(count);
            await db.SaveChangesAsync(ct);
            if(form.Blind)
            {
                int actor=int.Parse(User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value);
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details,CreatedAt)
                    VALUES({actor},'BLIND_COUNT','StockChecks',{count.StockCheckId.ToString()},N'Đếm độc lập',SYSUTCDATETIME())
                    """,ct);
            }
            db.StockCheckDetails.AddRange(form.Lines.Select(line => new StockCheckDetail
            {
                StockCheckId = count.StockCheckId, WarehouseId = form.WarehouseId,
                ProductId = sources[line.StockId].ProductId, LocationId = sources[line.StockId].LocationId,
                SystemQuantity = sources[line.StockId].Quantity, ActualQuantity = line.ActualQuantity,
                CountedByEmployeeId = line.ActualQuantity.HasValue ? employeeId : null,
                CountedAt = line.ActualQuantity.HasValue ? DateTime.UtcNow : null,
                SnapshotStockVersion = sources[line.StockId].StockVersion
            }));
            await db.SaveChangesAsync(ct);
            if (shortage is not null) await shortage.SyncAsync(count,employeeId,ct);
            await transaction.CommitAsync(ct);
        }
        catch (DbUpdateException error) when (DocumentRules.IsConflict(error))
        {
            await transaction.RollbackAsync(ct);
            ModelState.AddModelError(nameof(form.Code), "Mã kiểm kê đã tồn tại hoặc vị trí đã thay đổi.");
            Normalize(form);
            return View(form);
        }
        return RedirectToAction(nameof(Details), new { id = count.StockCheckId });
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id, CancellationToken ct)
    {
        var count = await db.StockChecks.AsNoTracking().SingleOrDefaultAsync(row => row.StockCheckId == id, ct);
        if (count is null) return NotFound();
        if (!Access.CanAccess(User, count.WarehouseId)) return Forbid();
        var detail=await ReadAsync(count, Guid.NewGuid(), ct);
        if(detail.Review?.Lines.Any(l=>l.CanRecount)==true&&await db.Database.SqlQuery<int>($"""
            SELECT 1 AS Value FROM dbo.ActivityLogs WHERE TableName='StockChecks' AND ActionName='BLIND_COUNT' AND RecordId={id.ToString()}
            """).AnyAsync(ct))
            return View("Independent",detail);
        return View(detail);
    }

    [HttpPost, Authorize(Policy = Access.Count)]
    public async Task<IActionResult> Record(int id, List<CountedInput> lines, CancellationToken ct)
    {
        if (!TryCounter(out int counterId)) return Forbid();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock", ct);
        var count = await db.StockChecks.FromSqlInterpolated($"SELECT * FROM dbo.StockChecks WITH (UPDLOCK,HOLDLOCK) WHERE StockCheckId={id}").SingleOrDefaultAsync(ct);
        if (count is null) return NotFound();
        if (!Access.CanAccess(User, count.WarehouseId)) return Forbid();
        if (count.Status != "COUNTING") return Conflict();
        if (shortage is not null && await shortage.EditErrorAsync(id,ct) is string editError)
            return CountError(id,editError);
        var original = await db.StockCheckDetails.Where(row => row.StockCheckId == id).ToListAsync(ct);
        var values = lines.GroupBy(line => line.Id).ToDictionary(group => group.Key, group => group.First());
        if (original.Count != lines.Count || values.Count != lines.Count ||
            original.Any(row => !values.TryGetValue(row.StockCheckDetailId, out var value) ||
                value.ActualQuantity.HasValue && !DocumentRules.IsAmount(value.ActualQuantity.Value)))
        {
            TempData["Error"] = "Các dòng đếm không hợp lệ.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (await RecountsFor(id).AnyAsync(ct))
            return CountError(id, "Lần đếm thứ nhất đã khóa sau khi có kết quả đếm lại.");
        foreach (var row in original)
        {
            decimal? quantity = values[row.StockCheckDetailId].ActualQuantity;
            if (row.ActualQuantity == quantity) continue;
            if (count.EnforceRecount && row.CountedByEmployeeId is int firstCounter && firstCounter != counterId)
                return CountError(id, "Người đã nhập số đếm lần đầu cần sửa dòng này.");
            row.ActualQuantity = quantity;
            row.CountedByEmployeeId = quantity.HasValue ? counterId : null;
            row.CountedAt = quantity.HasValue ? DateTime.UtcNow : null;
        }
        await db.SaveChangesAsync(ct);
        if (shortage is not null) await shortage.SyncAsync(count,counterId,ct);
        await transaction.CommitAsync(ct);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.ApproveCount)]
    public async Task<IActionResult> Approve(int id, string? reason, string? approvalVersion, CancellationToken ct)
    {
        if (!TryCounter(out int employeeId)) return Forbid();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        await db.Database.ExecuteSqlRawAsync("EXEC dbo.LockSalesStock", ct);
        var count = await db.StockChecks.FromSqlInterpolated($"SELECT * FROM dbo.StockChecks WITH (UPDLOCK,HOLDLOCK) WHERE StockCheckId={id}").SingleOrDefaultAsync(ct);
        if (count is null) return NotFound();
        if (!Access.CanAccess(User, count.WarehouseId)) return Forbid();
        if (count.Status != "COUNTING") return RedirectToAction(nameof(Details), new { id });
        var lines = await db.StockCheckDetails.Where(row => row.StockCheckId == id).ToListAsync(ct);
        if (lines.Count == 0 || lines.Any(row => !row.ActualQuantity.HasValue) || string.IsNullOrWhiteSpace(reason) || reason.Length > 250)
        {
            TempData["Error"] = "Đếm đủ các dòng và nhập lý do tối đa 250 ký tự trước khi duyệt.";
            return RedirectToAction(nameof(Details), new { id });
        }
        if (!await SnapshotMatchesAsync(count.WarehouseId, lines, ct))
        {
            TempData["Error"] = "Tồn đã thay đổi từ lúc chụp. Hãy lập phiên kiểm kê mới.";
            return RedirectToAction(nameof(Details), new { id });
        }
        var recounts = await ReadRecountsAsync(count, ct);
        if (ApprovalVersion(count, lines, recounts) != approvalVersion)
            return CountError(id, "Số đếm đã thay đổi hoặc chưa được đối chiếu. Hãy kiểm tra lại trước khi duyệt.");
        if (count.EnforceRecount)
        {
            var (required, gaps) = await ReadRecountPolicyAsync(count, lines, recounts, ct);
            if (required.Any(lineId => !recounts.ContainsKey(lineId)))
                return CountError(id, "Cần hoàn tất lần đếm thứ hai cho các dòng chênh lệch.");
            if (required.Count > 0 && (employeeId == count.CreatedBy || lines.Any(line => line.CountedByEmployeeId == employeeId)
                || recounts.Values.Any(reading => reading.EmployeeId == employeeId)))
                return CountError(id, "Người duyệt phải khác người đã đếm kiểm kê.");
            if (gaps.Any(gap => gap.AfterRecount < 0))
                return CountError(id, "Tồn xác nhận thấp hơn lượng đã giữ. Xử lý cam kết trước khi duyệt.");
            foreach (var line in lines)
                if (recounts.TryGetValue(line.StockCheckDetailId, out var recount))
                    line.ActualQuantity = recount.Quantity;
        }

        if (shortage is not null && await shortage.ReadyErrorAsync(count,employeeId,ct) is string shortageError)
            return CountError(id,shortageError);
        count.ApprovedByEmployeeId = employeeId;
        count.ReviewedAt = DateTime.UtcNow;
        var changed = lines.Where(line => line.ActualQuantity != line.SystemQuantity).ToList();
        if (changed.Count == 0)
        {
            count.Status = "CLOSED";
        }
        else
        {
            count.Status = "APPROVED";
            var adjustment = new StockAdjustment
            {
                AdjustmentCode = await codes.NextAsync("ADJ",ct), StockCheckId = id,
                WarehouseId = count.WarehouseId, Reason = reason.Trim(), CreatedBy = employeeId, CreatedAt = DateTime.UtcNow
            };
            db.StockAdjustments.Add(adjustment);
            await db.SaveChangesAsync(ct);
            db.StockAdjustmentDetails.AddRange(changed.Select(line => new StockAdjustmentDetail
            {
                AdjustmentId = adjustment.AdjustmentId, StockCheckId = id, StockCheckDetailId = line.StockCheckDetailId,
                WarehouseId = count.WarehouseId, LocationId = line.LocationId, ProductId = line.ProductId,
                QuantityChange = line.ActualQuantity!.Value - line.SystemQuantity
            }));
        }
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return RedirectToAction(nameof(Details), new { id });
    }

    [HttpPost, Authorize(Policy = Access.PostCount)]
    public async Task<IActionResult> Post(int id, Guid requestId, CancellationToken ct)
    {
        var count = await db.StockChecks.AsNoTracking().SingleOrDefaultAsync(row => row.StockCheckId == id, ct);
        if (count is null) return NotFound();
        if (!Access.CanAccess(User, count.WarehouseId) ||
            !int.TryParse(User.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId)) return Forbid();
        if (requestId == Guid.Empty) return BadRequest();
        var adjustment = await db.StockAdjustments.AsNoTracking()
            .SingleOrDefaultAsync(row => row.StockCheckId == id && row.Status != "REJECTED", ct);
        if (adjustment is null) return Conflict();
        try
        {
            // Recover a completed posting if an earlier request stopped before closing the count.
            if (adjustment.Status != "COMPLETED")
                await posting.PostAsync("ADJUST", adjustment.AdjustmentId, employeeId, requestId, ct);
        }
        catch (SqlException error) when (StockPostingService.IsUserConflict(error.Number))
        {
            ModelState.AddModelError("", StockPostingService.MessageFor(error));
            return View(nameof(Details), await ReadAsync(count, requestId, ct));
        }
        await db.StockChecks.Where(row => row.StockCheckId == id && row.Status == "APPROVED")
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, "CLOSED"), ct);
        TempData["Success"] = "Đã ghi sổ chênh lệch và đóng kiểm kê.";
        return RedirectToAction(nameof(Details), new { id });
    }

    private IDataProtector Protector() =>
        protection.CreateProtector("QuanLyKho.CountSnapshot.v1", User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "");

    private async Task<List<SelectListItem>> ChoicesAsync(CancellationToken ct)
    {
        var warehouses = db.Warehouses.Where(row => row.IsActive);
        if (!User.IsInRole(Access.Admin))
        {
            int[] assigned = Access.AssignedWarehouses(User);
            warehouses = warehouses.Where(row => assigned.Contains(row.WarehouseId));
        }
        return await warehouses.OrderBy(row => row.WarehouseCode)
            .Select(row => new SelectListItem(row.WarehouseCode + " · " + row.WarehouseName, row.WarehouseId.ToString())).ToListAsync(ct);
    }

    private void Normalize(CountForm form)
    {
        var attempted = form.Lines.ToLookup(row => row.StockId);
        form.Lines = form.Sources.Select(row => attempted[row.StockId].FirstOrDefault() ?? new CountLineInput { StockId = row.StockId }).ToList();
        foreach (string key in ModelState.Keys.Where(key => key.StartsWith("Lines[", StringComparison.Ordinal)).ToArray()) ModelState.Remove(key);
    }

    private async Task CountTeamAsync(CountForm form,CancellationToken ct)
    {
        form.Staff=await db.Database.SqlQuery<CountStaff>($"""
            SELECT e.EmployeeId,e.FullName Name,
                CONVERT(bit,MAX(CASE WHEN p.PermissionCode='COUNT_WRITE' THEN 1 ELSE 0 END)) Counter,
                CONVERT(bit,MAX(CASE WHEN p.PermissionCode='COUNT_APPROVE' THEN 1 ELSE 0 END)) Reviewer
            FROM dbo.WarehouseEmployees w JOIN dbo.Employees e ON e.EmployeeId=w.EmployeeId
            JOIN dbo.Users u ON u.EmployeeId=e.EmployeeId JOIN dbo.UserRoles ur ON ur.UserId=u.UserId
            JOIN dbo.RolePermissions rp ON rp.RoleId=ur.RoleId JOIN dbo.Permissions p ON rp.PermissionId=p.PermissionId
            WHERE w.WarehouseId={form.WarehouseId} AND e.IsActive=1 AND u.IsActive=1 AND p.PermissionCode IN('COUNT_WRITE','COUNT_APPROVE')
            GROUP BY e.EmployeeId,e.FullName
            """).ToArrayAsync(ct);
        form.HasIndependentTeam=form.Staff.Where(p=>p.Reviewer).Any(r=>form.Staff.Count(c=>c.Counter&&c.EmployeeId!=r.EmployeeId)>=2);
    }

    private async Task<CountDetails> ReadAsync(StockCheck count, Guid requestId, CancellationToken ct)
    {
        string warehouse = await db.Warehouses.Where(row => row.WarehouseId == count.WarehouseId).Select(row => row.WarehouseName).SingleAsync(ct);
        var rows = await (from line in db.StockCheckDetails.AsNoTracking()
                           join product in db.Products on line.ProductId equals product.ProductId
                           join location in db.WarehouseLocations on line.LocationId equals location.LocationId
                           where line.StockCheckId == count.StockCheckId
                           orderby line.StockCheckDetailId
                           select new { Line = line, Product = product.ProductCode + " · " + product.ProductName,
                               Location = location.LocationCode }).ToListAsync(ct);
        var readings = rows.Select(row => row.Line).ToArray();
        var lines = rows.Select(row => new CountedLine(row.Line.StockCheckDetailId, row.Product, row.Location,
            row.Line.SystemQuantity, row.Line.ActualQuantity)).ToArray();
        var recounts = await ReadRecountsAsync(count, ct);
        var adjustment = await db.StockAdjustments.AsNoTracking().Where(row => row.StockCheckId == count.StockCheckId && row.Status != "REJECTED").SingleOrDefaultAsync(ct);
        long? postingId = adjustment is null ? null : await db.StockPostings.Where(row => row.AdjustmentId == adjustment.AdjustmentId).Select(row => (long?)row.PostingId).SingleOrDefaultAsync(ct);
        var changes=count.Status=="COUNTING"?await db.Database.SqlQuery<CountMovement>($"""
            SELECT p.ProductCode Code,l.LocationCode Location,c.SystemQuantity [Before],s.Quantity [Current],s.UpdatedAt ChangedAt
            FROM dbo.StockCheckDetails c JOIN dbo.Products p ON p.ProductId=c.ProductId JOIN dbo.WarehouseLocations l ON l.LocationId=c.LocationId
            LEFT JOIN dbo.Stock s ON s.WarehouseId=c.WarehouseId AND s.LocationId=c.LocationId AND s.ProductId=c.ProductId
            WHERE c.StockCheckId={count.StockCheckId} AND (s.StockId IS NULL OR s.Quantity<>c.SystemQuantity OR s.UpdatedAt<>c.SnapshotStockVersion)
            UNION ALL
            SELECT p.ProductCode,l.LocationCode,CAST(0 AS decimal(18,2)),s.Quantity,s.UpdatedAt
            FROM dbo.Stock s JOIN dbo.Products p ON p.ProductId=s.ProductId JOIN dbo.WarehouseLocations l ON l.LocationId=s.LocationId
            WHERE s.WarehouseId={count.WarehouseId}
              AND EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId={count.StockCheckId} AND d.SnapshotStockVersion IS NOT NULL)
              AND NOT EXISTS(SELECT 1 FROM dbo.StockCheckDetails d WHERE d.StockCheckId={count.StockCheckId}
                             AND d.LocationId=s.LocationId AND d.ProductId=s.ProductId)
            """).ToArrayAsync(ct):[];
        return new CountDetails(count, warehouse, lines, adjustment, postingId, requestId,
            await ReadReviewSummaryAsync(count, readings, lines, recounts, ct),
            shortage is null ? null : await shortage.SummaryAsync(count,ct))
            { Changes = changes, ApprovalVersion = ApprovalVersion(count, readings, recounts) };
    }

    private static string ApprovalVersion(StockCheck count, IReadOnlyList<StockCheckDetail> lines,
        IReadOnlyDictionary<int, StockCheckRecount> recounts) =>
        DraftVersion.For(count.StockCheckId, count.Status, count.EnforceRecount,
            lines.OrderBy(line => line.StockCheckDetailId).Select(line => new
            {
                line.StockCheckDetailId, line.SystemQuantity, line.ActualQuantity, line.CountedByEmployeeId, line.CountedAt,
                Recount = recounts.GetValueOrDefault(line.StockCheckDetailId)
            }).ToArray());
}




