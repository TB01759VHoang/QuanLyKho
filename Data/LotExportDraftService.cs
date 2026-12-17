using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotExportDraftPreview(string SourceVersion,string PolicyVersion,int Revision,LotExportPlan Plan);

/// <summary>Isolated export preparation. Never consumes holds or changes either stock balance.</summary>
public sealed class LotExportDraftService(WarehouseDbContext db)
{
    private sealed record Saved(int ExportId,int EmployeeId,int Revision,string RequestHash);
    private sealed record PolicyRow(int WarehouseId,string WindowsTimeZoneId,bool ExpiryDayInclusive,
        bool OpeningCohortFifoAllowed,bool PolicyApproved,string? PolicyEvidence,byte[] Version);
    private sealed record BalanceRow(int WarehouseId,int LocationId,int ProductId,int LotId,decimal EligibleQuantity,
        string BalanceVersion,DateOnly? ExpiryDate,DateTime ReceivedAt,bool HasOpeningCohort,DateOnly WarehouseDate);
    private sealed record HoldRow(int ProductId,decimal ProtectedHeld);
    private sealed record Snapshot(string SourceVersion,byte[] PolicyVersion,int Revision,int SalesOrderId,
        LotExportPlan Plan,IReadOnlyDictionary<int,SalesOrderDetail> OrderedByExportDetail);

    public async Task<LotExportDraftPreview> PreviewAsync(ClaimsPrincipal user,int exportId,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(exportId<=0)throw Invalid("REQUEST","Phiếu xuất không hợp lệ.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);
        var receipt=await ReceiptAsync(user,exportId,employee,ct);
        var snapshot=await ReadAsync(receipt,ct);
        await tr.CommitAsync(ct);
        return new(snapshot.SourceVersion,Convert.ToHexString(snapshot.PolicyVersion),snapshot.Revision,snapshot.Plan);
    }

    public async Task<LotExportDraftResult> SaveAsync(ClaimsPrincipal user,Guid requestId,int exportId,int expectedRevision,
        string expectedSourceVersion,string expectedPolicyVersion,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu lưu phân bổ xuất.");
        string hash=LotExportDraftRequest.Hash(exportId,expectedRevision,expectedSourceVersion,expectedPolicyVersion);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);
        var receipt=await ReceiptAsync(user,exportId,employee,ct);
        var saved=await db.Database.SqlQuery<Saved>($"SELECT ExportId,EmployeeId,Revision,RequestHash FROM dbo.LotExportDrafts WHERE RequestId={requestId}").SingleOrDefaultAsync(ct);
        if(saved is not null)
        {
            if(saved.ExportId!=exportId||saved.EmployeeId!=employee||saved.RequestHash!=hash)
                throw Invalid("REQUEST_REUSE","Mã yêu cầu đã được dùng với nguồn, chính sách hoặc nhân viên khác.");
            await tr.CommitAsync(ct);return new(requestId,saved.Revision,true);
        }
        var snapshot=await ReadAsync(receipt,ct);
        if(snapshot.Revision!=expectedRevision)throw Invalid("STALE_REVISION","Phân bổ xuất đã thay đổi; tải lại.");
        if(!string.Equals(snapshot.SourceVersion,expectedSourceVersion,StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_SOURCE","Phiếu hoặc dòng xuất đã thay đổi; tải lại.");
        if(!string.Equals(Convert.ToHexString(snapshot.PolicyVersion),expectedPolicyVersion,StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_POLICY","Chính sách hạn hoặc múi giờ đã thay đổi; tải lại.");
        if(snapshot.Plan.RequiresSourceReallocation)throw new LotSourceReallocationException(snapshot.Plan);
        int next=checked(expectedRevision+1);
        int count=snapshot.Plan.Allocations.Count;
        if(count is <1 or >500)throw Invalid("LINE_COUNT","Chia phiếu để phân bổ tối đa 500 dòng lô.");
        string json=JsonSerializer.Serialize(snapshot.Plan.Allocations.Select(row=>new
        {
            row.ExportDetailId,row.ProductId,row.LotId,row.LocationId,Quantity=row.BaseQuantity,
            ExpectedBalanceVersion="0x"+row.BalanceVersion,
            SalesOrderDetailId=snapshot.OrderedByExportDetail[row.ExportDetailId].SalesOrderDetailId,
            UnitFactor=snapshot.OrderedByExportDetail[row.ExportDetailId].UnitFactor??1m,
            ApprovedUnitPrice=snapshot.OrderedByExportDetail[row.ExportDetailId].UnitPrice
        }));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.LotExportDrafts(RequestId,ExportId,WarehouseId,SalesOrderId,Revision,ExpectedRevision,EmployeeId,
                SourceVersion,PolicyVersion,PlannedWarehouseDate,RequestHash,LineCount)
            VALUES({requestId},{exportId},{receipt.WarehouseId},{snapshot.SalesOrderId},{next},{expectedRevision},{employee},
                {snapshot.SourceVersion},{snapshot.PolicyVersion},{snapshot.Plan.WarehouseDate},{hash},{count});
            INSERT dbo.LotExportDraftLines(RequestId,ExportId,WarehouseId,ExportDetailId,SalesOrderDetailId,ProductId,LotId,
                LocationId,Quantity,ExpectedBalanceVersion,UnitFactor,ApprovedUnitPrice)
            SELECT {requestId},{exportId},{receipt.WarehouseId},ExportDetailId,SalesOrderDetailId,ProductId,LotId,
                LocationId,Quantity,CONVERT(binary(8),ExpectedBalanceVersion,1),UnitFactor,ApprovedUnitPrice
            FROM OPENJSON({json}) WITH(ExportDetailId int,SalesOrderDetailId int,ProductId int,LotId int,LocationId int,
                Quantity decimal(18,2),ExpectedBalanceVersion varchar(18),UnitFactor decimal(12,4),ApprovedUnitPrice decimal(18,2));
            """,ct);
        await tr.CommitAsync(ct);return new(requestId,next,false);
    }

    private int ValidateAccess(ClaimsPrincipal user)
    {
        if(!Access.Can(user,Access.SalesRead)||!Access.Can(user,Access.Export)
            ||!int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,out int employee)||employee<=0)
            throw new UnauthorizedAccessException("Cần quyền lập phiếu xuất và nhân viên được cấp kho.");
        if(!db.Database.GetDbConnection().Database.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))
            throw new InvalidOperationException("Phân bổ xuất lô hiện chỉ mở trên database diễn tập riêng.");
        if(db.Database.CurrentTransaction is not null)throw new InvalidOperationException("Phân bổ xuất cần transaction riêng.");
        return employee;
    }
    private Task LockAsync(CancellationToken ct)=>db.Database.ExecuteSqlRawAsync("""
        DECLARE @lock int;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 51702,'Cannot lock export lot preparation.',1;
        """,ct);
    private async Task<ExportReceipt> ReceiptAsync(ClaimsPrincipal user,int id,int employee,CancellationToken ct)
    {
        var receipt=await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row=>row.ExportId==id,ct)
            ??throw Invalid("DOCUMENT","Không tìm thấy phiếu xuất.");
        if(!Access.CanAccess(user,receipt.WarehouseId)||!await db.Employees.AnyAsync(row=>row.EmployeeId==employee&&row.IsActive,ct))
            throw new UnauthorizedAccessException("Kho ngoài phạm vi hoặc nhân viên ngừng hoạt động.");
        return receipt;
    }
    private async Task<Snapshot> ReadAsync(ExportReceipt receipt,CancellationToken ct)
    {
        int id=receipt.ExportId,warehouse=receipt.WarehouseId;
        var order=await db.SalesOrders.AsNoTracking().SingleOrDefaultAsync(row=>row.SalesOrderId==receipt.SalesOrderId,ct);
        if(receipt.Status!="APPROVED"||order is null||order.Status is not("APPROVED" or "PREPARING")
            ||order.WarehouseId!=warehouse||order.CustomerId!=receipt.CustomerId
            ||!await db.Warehouses.AnyAsync(row=>row.WarehouseId==warehouse&&row.IsActive,ct))
            throw Invalid("DOCUMENT","Cần phiếu xuất còn mở, đúng đơn bán và kho hoạt động.");
        var details=await db.ExportDetails.AsNoTracking().Where(row=>row.ExportId==id).OrderBy(row=>row.ExportDetailId).ToListAsync(ct);
        var ordered=await db.SalesOrderDetails.AsNoTracking().Where(row=>row.SalesOrderId==order.SalesOrderId).ToDictionaryAsync(row=>row.SalesOrderDetailId,ct);
        var sourceOrders=new Dictionary<int,SalesOrderDetail>();
        foreach(var row in details)
        {
            if(row.WarehouseId!=warehouse||row.SalesOrderId!=order.SalesOrderId||row.SalesOrderDetailId is not int source
                ||!ordered.TryGetValue(source,out var line)||line.ProductId!=row.ProductId
                ||!DocumentRules.IsAmount(row.Quantity)||row.Quantity<=0||!DocumentRules.IsAmount(line.UnitPrice))
                throw Invalid("SOURCE","Dòng xuất không khớp đơn bán và số lượng cơ sở.");
            sourceOrders.Add(row.ExportDetailId,line);
        }
        var policy=await db.Database.SqlQuery<PolicyRow>($"SELECT WarehouseId,WindowsTimeZoneId,ExpiryDayInclusive,OpeningCohortFifoAllowed,PolicyApproved,PolicyEvidence,Version FROM dbo.WarehouseLotPolicies WHERE WarehouseId={warehouse}").SingleOrDefaultAsync(ct)
            ??throw Invalid("POLICY","Cần chính sách hạn và múi giờ kho đã xác nhận.");
        var rule=new WarehouseLotPolicy(warehouse,policy.WindowsTimeZoneId,policy.ExpiryDayInclusive,policy.OpeningCohortFifoAllowed,policy.PolicyApproved,policy.PolicyEvidence);
        var utc=await db.Database.SqlQuery<DateTime>($"SELECT SYSUTCDATETIME() AS Value").SingleAsync(ct);
        var instant=new DateTimeOffset(DateTime.SpecifyKind(utc,DateTimeKind.Utc));
        DateOnly day;
        try{day=WarehouseLotClock.LocalDate(instant,rule);}
        catch(Exception error)when(error is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {throw Invalid("POLICY","Chính sách kho chưa được xác nhận đầy đủ hoặc múi giờ không hợp lệ.");}
        var productPolicies=await db.Database.SqlQuery<LotReceiptPolicy>($"""
            SELECT p.ProductId,p.ExpiryRequired FROM dbo.ProductLotSettings p WHERE p.TrackingEnabled=1
                AND EXISTS(SELECT 1 FROM dbo.ExportDetails d WHERE d.ExportId={id} AND d.ProductId=p.ProductId)
            """).ToDictionaryAsync(row=>row.ProductId,row=>row.ExpiryRequired,ct);
        var sources=details.Where(row=>productPolicies.ContainsKey(row.ProductId))
            .Select(row=>new LotExportSource(row.ExportDetailId,warehouse,row.LocationId,row.ProductId,row.Quantity)).ToArray();
        if(await db.Database.SqlQuery<bool>($"""
            SELECT CAST(CASE WHEN EXISTS(SELECT e.SalesOrderDetailId FROM dbo.ExportDetails e
                JOIN dbo.SalesReservations r ON r.SalesOrderDetailId=e.SalesOrderDetailId WHERE e.ExportId={id}
                GROUP BY e.SalesOrderDetailId,r.Held HAVING SUM(e.Quantity)>r.Held) THEN 1 ELSE 0 END AS bit) AS Value
            """).SingleAsync(ct))throw Invalid("RESERVATION","Lượng xuất vượt phần giữ của dòng đơn.");
        var heldRows=await db.Database.SqlQuery<HoldRow>($"""
            SELECT d.ProductId,CONVERT(decimal(28,2),SUM(r.Held))-CONVERT(decimal(28,2),ISNULL((
                SELECT SUM(e.Quantity) FROM dbo.ExportDetails e JOIN dbo.SalesReservations own ON own.SalesOrderDetailId=e.SalesOrderDetailId
                WHERE e.ExportId={id} AND e.ProductId=d.ProductId),0)) AS ProtectedHeld
            FROM dbo.SalesReservations r JOIN dbo.SalesOrderDetails d ON d.SalesOrderDetailId=r.SalesOrderDetailId
            JOIN dbo.SalesOrders o ON o.SalesOrderId=d.SalesOrderId WHERE o.WarehouseId={warehouse} GROUP BY d.ProductId
            """).ToListAsync(ct);
        var held=productPolicies.Keys.ToDictionary(product=>product,product=>heldRows.FirstOrDefault(row=>row.ProductId==product)?.ProtectedHeld??0m);
        var rows=await db.Database.SqlQuery<BalanceRow>($"""
            SELECT WarehouseId,LocationId,ProductId,LotId,EligibleQuantity,CONVERT(varchar(16),CONVERT(binary(8),BalanceVersion),2) AS BalanceVersion,
                ExpiryDate,ReceivedAt,HasOpeningCohort,WarehouseDate FROM dbo.LotEligibleBalances b WHERE b.WarehouseId={warehouse}
                AND EXISTS(SELECT 1 FROM dbo.ExportDetails d WHERE d.ExportId={id} AND d.ProductId=b.ProductId)
            """).ToListAsync(ct);
        if(rows.Any(row=>row.WarehouseDate!=day))throw Invalid("CLOCK_MOVED","Ngày kho đã thay đổi hoặc hai hệ thống giờ không khớp; tải lại.");
        var candidates=rows.Select(row=>new LotExportCandidate(new(row.LotId,warehouse,row.LocationId,row.ProductId,
            row.EligibleQuantity,row.ExpiryDate,new DateTimeOffset(DateTime.SpecifyKind(row.ReceivedAt,DateTimeKind.Utc))),row.BalanceVersion,row.HasOpeningCohort)).ToArray();
        if(sources.Length==0)throw Invalid("SCOPE","Phiếu không có SKU lô đã bật trong phạm vi thử.");
        LotExportPlan plan;
        try{plan=LotExportPlanner.Plan(rule,instant,sources,candidates,productPolicies,held);}
        catch(InvalidOperationException){throw Invalid("INSUFFICIENT_LOTS","Không đủ lô đủ điều kiện sau phần giữ cần bảo vệ; tải lại và kiểm tra tồn.");}
        int revision=await db.Database.SqlQuery<int>($"SELECT ISNULL(MAX(Revision),0) AS Value FROM dbo.LotExportDrafts WHERE ExportId={id}").SingleAsync(ct);
        return new(DraftVersion.For(receipt,details),policy.Version,revision,order.SalesOrderId,plan,sourceOrders);
    }
    private static LotExportValidationException Invalid(string code,string message)=>new(code,message);
}
