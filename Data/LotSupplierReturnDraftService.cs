using System.Collections.ObjectModel;
using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotSupplierReturnDraftPreview(string SourceVersion,string PolicyVersion,int Revision,DateOnly WarehouseDate,
    DateTimeOffset SnapshotAtUtc,WarehouseLotPolicy Policy,IReadOnlyList<SupplierReturnLotSource> Sources,
    IReadOnlyList<SupplierReturnLotReceipt> Receipts,IReadOnlyList<SupplierReturnLotOrigin> Origins,
    IReadOnlyList<SupplierReturnLotBalance> Balances,IReadOnlyDictionary<int,bool> ExpiryRequired,IReadOnlyDictionary<int,decimal> ProtectedHeld)
{
    public string? SavedSourceVersion { get; init; }
    public string? SavedPolicyVersion { get; init; }
    public DateOnly? SavedWarehouseDate { get; init; }
    public IReadOnlyList<SupplierReturnLotInput> CurrentAllocations { get; init; } = [];
}

/// <summary>Isolated preparation only. Never changes stock or reservations; never implicitly retries a write.</summary>
public sealed class LotSupplierReturnDraftService(WarehouseDbContext db)
{
    private sealed record Saved(int PurchaseReturnId,int EmployeeId,int Revision,string RequestHash);
    private sealed record SavedPreview(Guid RequestId,int Revision,string SourceVersion,string PolicyVersion,DateOnly PlannedWarehouseDate);
    private sealed record PolicyRow(int WarehouseId,string WindowsTimeZoneId,bool ExpiryDayInclusive,bool OpeningCohortFifoAllowed,
        bool PolicyApproved,string? PolicyEvidence,byte[] Version);
    private sealed record BalanceRow(int WarehouseId,int LocationId,int ProductId,int LotId,decimal Quantity,string BalanceVersion,
        DateOnly? ExpiryDate,string LotCode,DateOnly? ManufactureDate,DateTime? ReceivedAt,bool? HasOpeningCohort,
        bool IsVerified,bool IsQuarantine,bool IsActive);
    private sealed record HoldRow(int ProductId,decimal Quantity);

    public async Task<LotSupplierReturnDraftPreview> PreviewAsync(ClaimsPrincipal user,int returnId,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(returnId<=0)throw Invalid("REQUEST","Phiếu trả NCC không hợp lệ.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);
        var receipt=await ReceiptAsync(user,returnId,employee,ct);
        var snapshot=await ReadAsync(receipt,ct);
        await tr.CommitAsync(ct);
        return snapshot;
    }

    public async Task<LotSupplierReturnDraftResult> SaveAsync(ClaimsPrincipal user,Guid requestId,int returnId,int expectedRevision,
        string expectedSourceVersion,string expectedPolicyVersion,DateOnly expectedWarehouseDate,IReadOnlyList<SupplierReturnLotInput> inputs,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu lưu phân bổ trả NCC.");
        ArgumentNullException.ThrowIfNull(inputs);
        var ownedInputs=inputs.ToArray();
        string hash=LotSupplierReturnDraftRequest.Hash(returnId,expectedRevision,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate,ownedInputs);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);
        var receipt=await ReceiptAsync(user,returnId,employee,ct);
        var saved=await db.Database.SqlQuery<Saved>($"SELECT PurchaseReturnId,EmployeeId,Revision,RequestHash FROM dbo.PurchaseReturnLotDrafts WHERE RequestId={requestId}").SingleOrDefaultAsync(ct);
        if(saved is not null)
        {
            if(saved.PurchaseReturnId!=returnId||saved.EmployeeId!=employee||saved.RequestHash!=hash)
                throw Invalid("REQUEST_REUSE","Mã yêu cầu đã dùng cho nguồn, chính sách, phân bổ hoặc nhân viên khác.");
            await tr.CommitAsync(ct);return new(requestId,saved.Revision,true);
        }
        var snapshot=await ReadAsync(receipt,ct);
        if(snapshot.Revision!=expectedRevision)throw Invalid("STALE_REVISION","Phân bổ trả NCC đã đổi; tải lại trước khi lưu.");
        if(!string.Equals(snapshot.SourceVersion,expectedSourceVersion,StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_SOURCE","Phiếu, nguồn nhập hoặc lượng đã trả thay đổi; tải lại trước khi phân bổ.");
        if(!string.Equals(snapshot.PolicyVersion,expectedPolicyVersion,StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_POLICY","Chính sách kho đã thay đổi; tải lại trước khi lưu.");
        if(snapshot.WarehouseDate!=expectedWarehouseDate)throw Invalid("STALE_DAY","Đã qua ngày kho; tải lại và lập phân bổ mới.");
        var plan=SupplierReturnLotPlanner.Plan(snapshot.Policy,snapshot.SnapshotAtUtc,snapshot.Sources,snapshot.Receipts,
            snapshot.Origins,ownedInputs,snapshot.Balances,snapshot.ExpiryRequired,snapshot.ProtectedHeld);
        string json=JsonSerializer.Serialize(plan.Allocations.Select(row=>new
        {
            row.PurchaseReturnDetailId,row.ProductId,row.LotId,row.LocationId,row.SourcePostingId,row.ImportDetailId,row.Quantity,
            row.FromRejected,ExpectedBalanceVersion="0x"+row.BalanceVersion
        }));
        int next=checked(expectedRevision+1);
        byte[] policyVersion=Convert.FromHexString(snapshot.PolicyVersion);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.PurchaseReturnLotDrafts(RequestId,PurchaseReturnId,WarehouseId,SourceImportId,Revision,ExpectedRevision,EmployeeId,
                SourceVersion,RequestHash,PolicyVersion,PlannedWarehouseDate,LineCount)
            VALUES({requestId},{returnId},{receipt.WarehouseId},{receipt.ImportId},{next},{expectedRevision},{employee},
                {snapshot.SourceVersion},{hash},{policyVersion},{plan.WarehouseDate},{plan.Allocations.Count});
            INSERT dbo.PurchaseReturnLotDraftLines(RequestId,PurchaseReturnId,WarehouseId,SourceImportId,PurchaseReturnDetailId,ProductId,LotId,
                LocationId,SourcePostingId,SourceImportDetailId,Quantity,FromRejected,ExpectedBalanceVersion)
            SELECT {requestId},{returnId},{receipt.WarehouseId},{receipt.ImportId},PurchaseReturnDetailId,ProductId,LotId,
                LocationId,SourcePostingId,ImportDetailId,Quantity,FromRejected,CONVERT(binary(8),ExpectedBalanceVersion,1)
            FROM OPENJSON({json}) WITH(PurchaseReturnDetailId int,ProductId int,LotId int,LocationId int,SourcePostingId bigint,ImportDetailId int,
                Quantity decimal(18,2),FromRejected bit,ExpectedBalanceVersion varchar(18));
            """,ct);
        await tr.CommitAsync(ct);
        return new(requestId,next,false);
    }

    private int ValidateAccess(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if(user.Identity?.IsAuthenticated!=true||!Access.Can(user,Access.WarehouseRead)||!Access.Can(user,Access.ReturnWrite)
            ||!int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,out int employee)||employee<=0)
            throw new UnauthorizedAccessException("Cần quyền lập phiếu trả, xem kho và nhân viên được cấp kho.");
        if(!db.Database.GetDbConnection().Database.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))
            throw new InvalidOperationException("Phân bổ trả NCC hiện chỉ mở trên database diễn tập lô riêng.");
        if(db.Database.CurrentTransaction is not null)throw new InvalidOperationException("Phân bổ trả NCC cần transaction riêng.");
        return employee;
    }

    private Task LockAsync(CancellationToken ct)=>db.Database.ExecuteSqlRawAsync("""
        DECLARE @lock int;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52002,'Cannot lock supplier lot return preparation.',1;
        """,ct);

    private async Task<PurchaseReturn> ReceiptAsync(ClaimsPrincipal user,int id,int employee,CancellationToken ct)
    {
        var receipt=await db.PurchaseReturns.AsNoTracking().SingleOrDefaultAsync(row=>row.PurchaseReturnId==id,ct)
            ??throw Invalid("DOCUMENT","Không tìm thấy phiếu trả NCC.");
        if(!Access.CanAccess(user,receipt.WarehouseId)||!await db.Employees.AnyAsync(row=>row.EmployeeId==employee&&row.IsActive,ct))
            throw new UnauthorizedAccessException("Kho ngoài phạm vi hoặc nhân viên đã ngừng hoạt động.");
        return receipt;
    }

    private async Task<LotSupplierReturnDraftPreview> ReadAsync(PurchaseReturn receipt,CancellationToken ct)
    {
        int id=receipt.PurchaseReturnId,importId=receipt.ImportId,warehouse=receipt.WarehouseId;
        var import=await db.ImportReceipts.AsNoTracking().SingleOrDefaultAsync(row=>row.ImportId==importId,ct);
        long? posting=await db.StockPostings.Where(row=>row.ImportId==importId).Select(row=>(long?)row.PostingId).SingleOrDefaultAsync(ct);
        if(receipt.Status!="APPROVED"||import is null||import.Status!="COMPLETED"||import.SupplierId!=receipt.SupplierId||import.WarehouseId!=warehouse
            ||posting is null||!await db.Warehouses.AnyAsync(row=>row.WarehouseId==warehouse&&row.IsActive,ct)
            ||await db.StockPostings.AnyAsync(row=>row.PurchaseReturnId==id,ct))
            throw Invalid("DOCUMENT","Cần phiếu trả chưa ghi sổ, đúng NCC/kho và phiếu nhập nguồn đã hoàn tất.");
        var details=await db.PurchaseReturnDetails.AsNoTracking().Where(row=>row.PurchaseReturnId==id).OrderBy(row=>row.PurchaseReturnDetailId).ToArrayAsync(ct);
        var policies=await db.Database.SqlQuery<LotReceiptPolicy>($"""
            SELECT cfg.ProductId,cfg.ExpiryRequired FROM dbo.ProductLotSettings cfg WHERE cfg.TrackingEnabled=1
                AND EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails d WHERE d.PurchaseReturnId={id} AND d.ProductId=cfg.ProductId)
            """).OrderBy(row=>row.ProductId).ToArrayAsync(ct);
        var ids=policies.Select(row=>row.ProductId).ToArray();
        var selected=details.Where(row=>ids.Contains(row.ProductId)).ToArray();
        if(selected.Length is <1 or >50)throw Invalid("SCOPE","Cần từ 1 đến 50 dòng SKU đã cấu hình lô trong database thử.");
        if(selected.Any(row=>row.WarehouseId!=warehouse||row.ImportId!=importId))
            throw Invalid("SOURCE","Dòng trả đã đổi kho hoặc phiếu nhập nguồn.");
        if(await db.Products.CountAsync(row=>ids.Contains(row.ProductId)&&row.IsActive,ct)!=ids.Length)
            throw Invalid("SOURCE","Sản phẩm trả đã ngừng hoạt động.");
        var sources=selected.Select(row=>new SupplierReturnLotSource(row.PurchaseReturnDetailId,warehouse,importId,row.ImportDetailId,
            row.ProductId,row.LocationId,row.Quantity)).ToArray();
        var nativeIds=selected.Select(row=>row.ImportDetailId).Distinct().ToArray();
        var native=await db.ImportDetails.AsNoTracking().Where(row=>row.ImportId==importId&&nativeIds.Contains(row.ImportDetailId))
            .OrderBy(row=>row.ImportDetailId).ToArrayAsync(ct);
        var receipts=await db.Database.SqlQuery<SupplierReturnLotReceipt>($"""
            SELECT p.PostingId,d.ImportId,d.ImportDetailId,d.WarehouseId,d.ProductId,d.LocationId AS GoodLocationId,quality.QuarantineLocationId,
                d.Quantity AS BaseQuantity,quality.GoodQuantity,quality.BadQuantity
            FROM dbo.StockPostings p JOIN dbo.ImportDetails d ON d.ImportId=p.ImportId
            JOIN dbo.ReceiptAllocations quality ON quality.ImportDetailId=d.ImportDetailId
            WHERE p.PostingId={posting.Value} AND d.ImportId={importId} AND p.ImportCheckId IS NOT NULL
                AND EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails r JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=r.ProductId AND cfg.TrackingEnabled=1
                    WHERE r.PurchaseReturnId={id} AND r.ImportDetailId=d.ImportDetailId AND r.ProductId=d.ProductId)
            """).OrderBy(row=>row.ImportDetailId).ToArrayAsync(ct);
        if(receipts.Length!=nativeIds.Length)throw Invalid("SOURCE","Thiếu nguồn nhập/biên bản đã ghi sổ đúng SKU; cần đối soát.");
        int unresolved=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM dbo.PurchaseReturnDetails old JOIN dbo.StockPostings p ON p.PurchaseReturnId=old.PurchaseReturnId
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.PurchaseReturnLotPostingLines frozen
                WHERE frozen.PostingId=p.PostingId AND frozen.PurchaseReturnDetailId=old.PurchaseReturnDetailId
                    AND frozen.PurchaseReturnId=old.PurchaseReturnId AND frozen.WarehouseId=old.WarehouseId AND frozen.ProductId=old.ProductId
                    AND frozen.SourceImportId=old.ImportId AND frozen.SourceImportDetailId=old.ImportDetailId AND frozen.LocationId=old.LocationId)q
            WHERE ISNULL(q.Quantity,0)<>old.Quantity
                AND (EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                        WHERE d.PurchaseReturnId={id} AND d.ImportDetailId=old.ImportDetailId)
                    OR EXISTS(SELECT 1 FROM dbo.PurchaseReturnLotPostingLines frozen JOIN dbo.PurchaseReturnDetails d ON d.ImportDetailId=frozen.SourceImportDetailId
                        JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                        WHERE d.PurchaseReturnId={id} AND frozen.PostingId=p.PostingId AND frozen.PurchaseReturnDetailId=old.PurchaseReturnDetailId))
            """).SingleAsync(ct);
        if(unresolved!=0)throw Invalid("LEGACY_ORIGIN","Hàng trả NCC cũ thiếu hoặc lệch nguồn lô; cần quản lý đối soát trước.");
        var origins=await db.Database.SqlQuery<SupplierReturnLotOrigin>($"""
            SELECT l.PostingId,l.ImportId,l.ImportDetailId,l.WarehouseId,l.ProductId,l.LotId,l.GoodLocationId,l.QuarantineLocationId,
                l.GoodQuantity,l.BadQuantity,CONVERT(decimal(18,2),ISNULL(q.Quantity,0)) AS ReturnedQuantity,
                lot.LotCode,lot.ManufactureDate,lot.ExpiryDate
            FROM dbo.ImportLotPostingLines l
            JOIN dbo.InventoryLots lot ON lot.LotId=l.LotId AND lot.ProductId=l.ProductId
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.PurchaseReturnLotPostingLines prior
                WHERE prior.SourcePostingId=l.PostingId AND prior.SourceImportDetailId=l.ImportDetailId AND prior.LotId=l.LotId)q
            WHERE l.PostingId={posting.Value} AND l.ImportId={importId}
                AND EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                    WHERE d.PurchaseReturnId={id} AND d.ImportDetailId=l.ImportDetailId AND d.ProductId=l.ProductId)
            """).OrderBy(row=>row.ImportDetailId).ThenBy(row=>row.LotId).ToArrayAsync(ct);
        int drift=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM dbo.Stock s
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.StockLotBalances b WHERE b.WarehouseId=s.WarehouseId AND b.LocationId=s.LocationId AND b.ProductId=s.ProductId)q
            WHERE s.WarehouseId={warehouse} AND EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                WHERE d.PurchaseReturnId={id} AND d.ProductId=s.ProductId)
                AND (s.Quantity<>ISNULL(q.Quantity,0) OR NOT EXISTS(SELECT 1 FROM dbo.LotMigrationRuns r WHERE r.WarehouseId=s.WarehouseId AND r.ProductId=s.ProductId))
            """).SingleAsync(ct);
        if(drift!=0)throw Invalid("RECONCILIATION","Tồn lô và tồn tổng chưa khớp; dừng phân bổ trả NCC để đối soát.");
        var policy=await db.Database.SqlQuery<PolicyRow>($"SELECT WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,Version FROM dbo.WarehouseLotPolicies WHERE WarehouseId={warehouse}").SingleOrDefaultAsync(ct)
            ??throw Invalid("POLICY","Cần chính sách hạn và múi giờ kho đã xác nhận.");
        var rule=new WarehouseLotPolicy(warehouse,policy.WindowsTimeZoneId,policy.ExpiryDayInclusive,policy.OpeningCohortFifoAllowed,policy.PolicyApproved,policy.PolicyEvidence);
        var utc=await db.Database.SqlQuery<DateTime>($"SELECT SYSUTCDATETIME() AS Value").SingleAsync(ct);
        var instant=new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc));
        DateOnly day;
        try{day=WarehouseLotClock.LocalDate(instant,rule);}
        catch(Exception error)when(error is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {throw Invalid("POLICY","Chính sách kho hoặc múi giờ chưa được xác nhận đầy đủ.");}
        DateOnly? sqlDay=await db.Database.SqlQuery<DateOnly?>($"""
            SELECT CONVERT(date,{utc} AT TIME ZONE 'UTC' AT TIME ZONE z.name) AS Value
            FROM sys.time_zone_info z WHERE z.name={policy.WindowsTimeZoneId}
            """).SingleOrDefaultAsync(ct);
        if(sqlDay!=day)throw Invalid("POLICY","Ngày kho hoặc múi giờ SQL không khớp chính sách; dừng để kiểm tra.");
        var physical=await db.Database.SqlQuery<BalanceRow>($"""
            SELECT b.WarehouseId,b.LocationId,b.ProductId,b.LotId,b.Quantity,CONVERT(varchar(16),CONVERT(binary(8),b.Version),2) AS BalanceVersion,
                lot.ExpiryDate,lot.LotCode,lot.ManufactureDate,age.ReceivedAt,age.HasOpeningCohort,lot.IsVerified,loc.IsQuarantine,
                CONVERT(bit,CASE WHEN product.IsActive=1 AND warehouse.IsActive=1 AND loc.IsActive=1 THEN 1 ELSE 0 END) AS IsActive
            FROM dbo.StockLotBalances b JOIN dbo.InventoryLots lot ON lot.LotId=b.LotId AND lot.ProductId=b.ProductId
            JOIN dbo.WarehouseLocations loc ON loc.LocationId=b.LocationId AND loc.WarehouseId=b.WarehouseId
            JOIN dbo.Products product ON product.ProductId=b.ProductId JOIN dbo.Warehouses warehouse ON warehouse.WarehouseId=b.WarehouseId
            LEFT JOIN dbo.LotWarehouseAges age ON age.WarehouseId=b.WarehouseId AND age.ProductId=b.ProductId AND age.LotId=b.LotId
            WHERE b.WarehouseId={warehouse} AND EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                WHERE d.PurchaseReturnId={id} AND d.ProductId=b.ProductId)
            """).ToArrayAsync(ct);
        var balances=physical.OrderBy(row=>row.ProductId).ThenBy(row=>row.LocationId).ThenBy(row=>row.LotId).Select(row=>new SupplierReturnLotBalance(
            new(row.LotId,row.WarehouseId,row.LocationId,row.ProductId,row.Quantity,row.ExpiryDate,row.IsVerified,row.IsQuarantine,row.IsActive,
                row.LotCode,row.ManufactureDate),
            row.BalanceVersion,row.ReceivedAt is DateTime at?new DateTimeOffset(DateTime.SpecifyKind(at,DateTimeKind.Utc)):null,row.HasOpeningCohort??false)).ToArray();
        var holds=await db.Database.SqlQuery<HoldRow>($"""
            SELECT line.ProductId,CONVERT(decimal(28,2),SUM(r.Held)) AS Quantity FROM dbo.SalesReservations r
            JOIN dbo.SalesOrderDetails line ON line.SalesOrderDetailId=r.SalesOrderDetailId JOIN dbo.SalesOrders ord ON ord.SalesOrderId=line.SalesOrderId
            WHERE ord.WarehouseId={warehouse} AND EXISTS(SELECT 1 FROM dbo.PurchaseReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                WHERE d.PurchaseReturnId={id} AND d.ProductId=line.ProductId) GROUP BY line.ProductId
            """).ToArrayAsync(ct);
        var held=ids.ToDictionary(product=>product,product=>holds.SingleOrDefault(row=>row.ProductId==product)?.Quantity??0m);
        var required=policies.ToDictionary(row=>row.ProductId,row=>row.ExpiryRequired);
        var saved=await db.Database.SqlQuery<SavedPreview>($"""
            SELECT TOP(1) RequestId,Revision,SourceVersion,CONVERT(varchar(64),PolicyVersion,2) AS PolicyVersion,PlannedWarehouseDate
            FROM dbo.PurchaseReturnLotDrafts WHERE PurchaseReturnId={id} ORDER BY Revision DESC
            """).SingleOrDefaultAsync(ct);
        int revision=saved?.Revision??0;
        SupplierReturnLotInput[] currentAllocations=saved is null?[]:await db.Database.SqlQuery<SupplierReturnLotInput>($"""
            SELECT PurchaseReturnDetailId,SourcePostingId,LotId,Quantity,
                CONVERT(varchar(16),ExpectedBalanceVersion,2) AS ExpectedBalanceVersion
            FROM dbo.PurchaseReturnLotDraftLines WHERE RequestId={saved.RequestId}
            """).ToArrayAsync(ct);
        return new(DraftVersion.For(receipt,details,import,native,receipts,origins,policies),Convert.ToHexString(policy.Version),revision,day,instant,rule,
            Array.AsReadOnly(sources),Array.AsReadOnly(receipts),Array.AsReadOnly(origins),Array.AsReadOnly(balances),
            new ReadOnlyDictionary<int,bool>(required),new ReadOnlyDictionary<int,decimal>(held))
        {
            SavedSourceVersion=saved?.SourceVersion,
            SavedPolicyVersion=saved?.PolicyVersion,
            SavedWarehouseDate=saved?.PlannedWarehouseDate,
            CurrentAllocations=Array.AsReadOnly(currentAllocations)
        };
    }

    private static SupplierReturnLotValidationException Invalid(string code,string message)=>new(code,message);
}
