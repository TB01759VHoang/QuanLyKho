using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

/// <summary>Isolated preparation adapter. No stock writes or implicit retries after uncertainty.</summary>
public sealed class LotReceiptDraftService(WarehouseDbContext db)
{
    public sealed record Preview(int ImportId,int Revision,LotReceiptSources Sources,IReadOnlyList<LotReceiptInput> Allocations);
    public async Task<Preview> PreviewAsync(ClaimsPrincipal user,int importId,CancellationToken ct)
    {
        if(!Access.Can(user,Access.PurchaseRead)||!Access.Can(user,Access.Inspect)
            ||!int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,out int employee)||employee<=0)
            throw new UnauthorizedAccessException("Cần quyền kiểm hàng và nhân viên được cấp kho.");
        if(!db.Database.GetDbConnection().Database.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))
            throw new InvalidOperationException("Phân bổ nhập lô chỉ mở trên database diễn tập riêng.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @lock int;
            EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
            IF @lock<0 THROW 51402,'Cannot lock lot receipt preview.',1;
            """,ct);
        var receipt=await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(x=>x.ImportId==importId,ct)
            ??throw Invalid("DOCUMENT","Không tìm thấy phiếu nhập.");
        if(!Access.CanAccess(user,receipt.WarehouseId)||!await db.Employees.AnyAsync(x=>x.EmployeeId==employee&&x.IsActive,ct))
            throw new UnauthorizedAccessException("Kho ngoài phạm vi hoặc nhân viên không hoạt động.");
        var order=await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(x=>x.PurchaseOrderId==receipt.PurchaseOrderId,ct)
            ??throw Invalid("DOCUMENT","Cần đơn mua đã duyệt.");
        var details=await db.ImportDetails.AsNoTracking().Where(x=>x.ImportId==importId).ToArrayAsync(ct);
        var ordered=await db.PurchaseOrderDetails.AsNoTracking().Where(x=>x.PurchaseOrderId==order.PurchaseOrderId).ToArrayAsync(ct);
        var checks=await db.ImportChecks.AsNoTracking().Where(x=>x.ImportId==importId).ToArrayAsync(ct);
        int inspection=checks.Select(x=>x.ImportCheckId).DefaultIfEmpty().Max();
        var quality=await db.ImportCheckDetails.AsNoTracking().Where(x=>x.ImportCheckId==inspection).ToArrayAsync(ct);
        var policies=await db.Database.SqlQuery<LotReceiptPolicy>($"""
            SELECT p.ProductId,p.ExpiryRequired FROM dbo.ProductLotSettings p
            WHERE p.TrackingEnabled=0
                AND EXISTS(SELECT 1 FROM dbo.ImportDetails d WHERE d.ImportId={importId} AND d.ProductId=p.ProductId)
            """).ToArrayAsync(ct);
        var sources=LotReceiptSourceFactory.Create(receipt,order,details,ordered,checks,quality,policies);
        int revision=await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX(Revision),0) AS Value FROM dbo.LotReceiptDrafts WHERE ImportId={importId}").SingleAsync(ct);
        var allocations=await db.Database.SqlQuery<LotReceiptInput>($"""
            SELECT l.ImportDetailId,l.LotCode,l.ManufactureDate,l.ExpiryDate,l.GoodQuantity,l.BadQuantity,0 AS QuantityBasis
            FROM dbo.LotReceiptDraftLines l JOIN dbo.LotReceiptDrafts h ON h.RequestId=l.RequestId
            WHERE h.ImportId={importId} AND h.Revision={revision} ORDER BY l.ImportDetailId,l.LotCode
            """).ToArrayAsync(ct);
        await tr.CommitAsync(ct);return new(importId,revision,sources,allocations);
    }
    private sealed record Saved(Guid RequestId, int ImportId, int EmployeeId, int Revision,
        int ExpectedRevision, int ImportCheckId, string RequestHash);

    public async Task<LotReceiptDraftResult> SaveAsync(ClaimsPrincipal user, Guid requestId, int importId,
        int expectedRevision, int expectedInspectionId, IReadOnlyList<LotReceiptInput> inputs, CancellationToken ct)
    {
        if (!Access.Can(user, Access.PurchaseRead) || !Access.Can(user, Access.Inspect)
            || !int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value, out int employeeId) || employeeId<=0)
            throw new UnauthorizedAccessException("Cần quyền kiểm hàng và nhân viên được cấp kho.");
        if (requestId == Guid.Empty)
            throw new LotReceiptValidationException("REQUEST", null, "Thiếu mã yêu cầu lưu phân bổ.");
        ArgumentNullException.ThrowIfNull(inputs);
        var ownedInputs = inputs.ToArray();
        string hash = LotReceiptDraftRequest.Hash(importId, expectedRevision, expectedInspectionId, ownedInputs);
        if (!db.Database.GetDbConnection().Database.StartsWith("QuanLyKho_Integration_Lots_", StringComparison.Ordinal))
            throw new InvalidOperationException("Phân bổ lô hiện chỉ mở trên database diễn tập riêng.");
        if (db.Database.CurrentTransaction is not null)
            throw new InvalidOperationException("Lưu phân bổ cần transaction riêng.");

        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        // Same order as PostStockDocument: application lock before reading stock/document state.
        await db.Database.ExecuteSqlRawAsync("""
            DECLARE @lock int;
            EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',
                @LockOwner='Transaction',@LockTimeout=15000;
            IF @lock<0 THROW 51402,'Cannot lock lot receipt preparation.',1;
            """, ct);
        var receipt = await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(row => row.ImportId == importId, ct)
            ?? throw Invalid("DOCUMENT", "Không tìm thấy phiếu nhập.");
        if (!Access.CanAccess(user, receipt.WarehouseId)) throw new UnauthorizedAccessException("Kho ngoài phạm vi được cấp.");
        if (!await db.Employees.AnyAsync(row => row.EmployeeId == employeeId && row.IsActive, ct))
            throw new UnauthorizedAccessException("Nhân viên không còn hoạt động.");
        var saved = await db.Database.SqlQuery<Saved>($"""
            SELECT RequestId,ImportId,EmployeeId,Revision,ExpectedRevision,ImportCheckId,RequestHash
            FROM dbo.LotReceiptDrafts WHERE RequestId={requestId}
            """).SingleOrDefaultAsync(ct);
        if (saved is not null)
        {
            if (saved.ImportId != importId || saved.EmployeeId != employeeId || saved.RequestHash != hash
                || saved.ExpectedRevision != expectedRevision || saved.ImportCheckId != expectedInspectionId)
                throw Invalid("REQUEST_REUSE", "Mã yêu cầu đã dùng với dữ liệu hoặc nhân viên khác.");
            await transaction.CommitAsync(ct);
            return new(requestId, saved.Revision, true);
        }
        int revision = await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX(Revision),0) AS Value FROM dbo.LotReceiptDrafts WHERE ImportId={importId}").SingleAsync(ct);
        if (revision != expectedRevision) throw Invalid("STALE_REVISION", "Phân bổ đã được sửa; tải lại trước khi lưu.");
        if (!await db.Warehouses.AnyAsync(row => row.WarehouseId == receipt.WarehouseId && row.IsActive, ct))
            throw Invalid("DOCUMENT", "Kho nhận đã ngừng hoạt động.");
        var order = await db.PurchaseOrders.AsNoTracking().SingleOrDefaultAsync(row => row.PurchaseOrderId == receipt.PurchaseOrderId, ct)
            ?? throw Invalid("DOCUMENT", "Cần đơn mua gốc đã duyệt.");
        var details = await db.ImportDetails.AsNoTracking().Where(row => row.ImportId == importId).ToListAsync(ct);
        var ordered = await db.PurchaseOrderDetails.AsNoTracking().Where(row => row.PurchaseOrderId == order.PurchaseOrderId).ToListAsync(ct);
        var checks = await db.ImportChecks.AsNoTracking().Where(row => row.ImportId == importId).ToListAsync(ct);
        if (checks.Count == 0 || checks.Max(row => row.ImportCheckId) != expectedInspectionId)
            throw Invalid("STALE_INSPECTION", "Biên bản kiểm hàng đã thay đổi; tải lại trước khi phân bổ.");
        var quality = await db.ImportCheckDetails.AsNoTracking().Where(row => row.ImportCheckId == expectedInspectionId).ToListAsync(ct);
        var policies = await db.Database.SqlQuery<LotReceiptPolicy>($"""
            SELECT p.ProductId,p.ExpiryRequired FROM dbo.ProductLotSettings p
            WHERE p.TrackingEnabled=0
                AND EXISTS(SELECT 1 FROM dbo.ImportDetails d WHERE d.ImportId={importId} AND d.ProductId=p.ProductId)
            """).ToListAsync(ct);
        var ids = details.Select(row => row.ProductId).Distinct().ToArray();
        if (await db.Products.CountAsync(row => ids.Contains(row.ProductId) && row.IsActive, ct) != ids.Length)
            throw Invalid("DOCUMENT", "Sản phẩm trên phiếu đã ngừng hoạt động.");
        var locations = await db.WarehouseLocations.AsNoTracking().Where(row => row.WarehouseId == receipt.WarehouseId)
            .Select(row => new LotReceiptLocation(row.LocationId, row.WarehouseId, row.IsQuarantine, row.IsActive)).ToListAsync(ct);
        var lots = await db.Database.SqlQuery<LotReceiptIdentity>($"""
            SELECT l.LotId,l.ProductId,l.LotCode,l.ManufactureDate,l.ExpiryDate,l.IsVerified FROM dbo.InventoryLots l
            WHERE EXISTS(SELECT 1 FROM dbo.ImportDetails d WHERE d.ImportId={importId} AND d.ProductId=l.ProductId)
            """).ToListAsync(ct);
        var sources = LotReceiptSourceFactory.Create(receipt, order, details, ordered, checks, quality, policies);
        var plan = LotReceiptPlanner.Plan(receipt.WarehouseId, expectedInspectionId, sources.Lines, ownedInputs, locations, lots);
        string json = JsonSerializer.Serialize(plan.Lines.SelectMany(line => line.Allocations.Select(row => new
        {
            row.ImportDetailId,row.ProductId,row.ExistingLotId,row.LotCode,row.ManufactureDate,row.ExpiryDate,
            row.GoodLocationId,row.QuarantineLocationId,GoodQuantity=row.GoodBaseQuantity,BadQuantity=row.BadBaseQuantity,
            UnitFactor=line.ReceivingFactor,line.ApprovedUnitPrice
        })));
        int next = checked(revision + 1);
        int count = plan.Lines.Sum(row => row.Allocations.Count);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.LotReceiptDrafts(RequestId,ImportId,WarehouseId,ImportCheckId,Revision,ExpectedRevision,EmployeeId,RequestHash,LineCount)
            VALUES({requestId},{importId},{receipt.WarehouseId},{expectedInspectionId},{next},{expectedRevision},{employeeId},{hash},{count});
            INSERT dbo.LotReceiptDraftLines(RequestId,ImportId,WarehouseId,ImportDetailId,ProductId,ExistingLotId,LotCode,
                ManufactureDate,ExpiryDate,GoodLocationId,QuarantineLocationId,GoodQuantity,BadQuantity,UnitFactor,ApprovedUnitPrice)
            SELECT {requestId},{importId},{receipt.WarehouseId},ImportDetailId,ProductId,ExistingLotId,LotCode,
                ManufactureDate,ExpiryDate,GoodLocationId,QuarantineLocationId,GoodQuantity,BadQuantity,UnitFactor,ApprovedUnitPrice
            FROM OPENJSON({json}) WITH(ImportDetailId int,ProductId int,ExistingLotId int,LotCode nvarchar(80),
                ManufactureDate date,ExpiryDate date,GoodLocationId int,QuarantineLocationId int,
                GoodQuantity decimal(18,2),BadQuantity decimal(18,2),UnitFactor decimal(12,4),ApprovedUnitPrice decimal(18,2));
            """, ct);
        await transaction.CommitAsync(ct);
        return new(requestId, next, false);
    }

    private static LotReceiptValidationException Invalid(string code, string message) => new(code, null, message);
}
