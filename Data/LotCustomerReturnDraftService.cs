using System.Data;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotCustomerReturnDraftPreview(string SourceVersion,int Revision,
    IReadOnlyList<CustomerReturnLotSource> Sources,IReadOnlyList<CustomerReturnLotOrigin> Origins,IReadOnlyList<LotReceiptLocation> Locations,
    string? SavedSourceVersion,IReadOnlyList<CustomerReturnLotInput> CurrentAllocations)
{
    public bool HasSavedDraft=>Revision>0;
    public bool SavedDraftIsStale=>SavedSourceVersion is not null&&!string.Equals(SavedSourceVersion,SourceVersion,StringComparison.OrdinalIgnoreCase);
}

/// <summary>Isolated preparation only. No stock writes, posting or implicit retry after an uncertain commit.</summary>
public sealed class LotCustomerReturnDraftService(WarehouseDbContext db)
{
    private sealed record Saved(int SalesReturnId,int EmployeeId,int Revision,string RequestHash);

    public async Task<LotCustomerReturnDraftPreview> PreviewAsync(ClaimsPrincipal user,int returnId,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(returnId<=0)throw Invalid("REQUEST","Phiếu trả không hợp lệ.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);
        var receipt=await ReceiptAsync(user,returnId,employee,ct);
        var snapshot=await ReadAsync(receipt,ct);
        await tr.CommitAsync(ct);
        return snapshot;
    }

    public async Task<LotCustomerReturnDraftResult> SaveAsync(ClaimsPrincipal user,Guid requestId,int returnId,int expectedRevision,
        string expectedSourceVersion,IReadOnlyList<CustomerReturnLotInput> inputs,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu lưu phân bổ trả khách.");
        ArgumentNullException.ThrowIfNull(inputs);
        var ownedInputs=inputs.ToArray();
        string hash=LotCustomerReturnDraftRequest.Hash(returnId,expectedRevision,expectedSourceVersion,ownedInputs);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        await LockAsync(ct);
        var receipt=await ReceiptAsync(user,returnId,employee,ct);
        var saved=await db.Database.SqlQuery<Saved>($"SELECT SalesReturnId,EmployeeId,Revision,RequestHash FROM dbo.SalesReturnLotDrafts WHERE RequestId={requestId}").SingleOrDefaultAsync(ct);
        if(saved is not null)
        {
            if(saved.SalesReturnId!=returnId||saved.EmployeeId!=employee||saved.RequestHash!=hash)
                throw Invalid("REQUEST_REUSE","Mã yêu cầu đã dùng cho phiếu, nguồn, phân bổ hoặc nhân viên khác.");
            await tr.CommitAsync(ct);return new(requestId,saved.Revision,true);
        }
        var snapshot=await ReadAsync(receipt,ct);
        if(snapshot.Revision!=expectedRevision)throw Invalid("STALE_REVISION","Phân bổ đã đổi; tải lại trước khi lưu.");
        if(!string.Equals(snapshot.SourceVersion,expectedSourceVersion,StringComparison.OrdinalIgnoreCase))
            throw Invalid("STALE_SOURCE","Phiếu hoặc dòng trả đã đổi; tải lại trước khi phân bổ.");
        var plan=CustomerReturnLotPlanner.Plan(receipt.WarehouseId,snapshot.Sources,snapshot.Origins,ownedInputs,snapshot.Locations);
        string json=JsonSerializer.Serialize(plan);
        int next=checked(expectedRevision+1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.SalesReturnLotDrafts(RequestId,SalesReturnId,WarehouseId,SourceExportId,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,LineCount)
            VALUES({requestId},{returnId},{receipt.WarehouseId},{receipt.ExportId},{next},{expectedRevision},{employee},{snapshot.SourceVersion},{hash},{plan.Count});
            INSERT dbo.SalesReturnLotDraftLines(RequestId,SalesReturnId,WarehouseId,SourceExportId,ReturnDetailId,ProductId,LotId,SourcePostingId,SourceExportDetailId,LocationId,Condition,Quantity)
            SELECT {requestId},{returnId},{receipt.WarehouseId},{receipt.ExportId},ReturnDetailId,ProductId,LotId,SourcePostingId,ExportDetailId,LocationId,Condition,Quantity
            FROM OPENJSON({json}) WITH(ReturnDetailId int,ProductId int,LotId int,SourcePostingId bigint,ExportDetailId int,LocationId int,Condition varchar(20),Quantity decimal(18,2));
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
            throw new InvalidOperationException("Phân bổ trả khách hiện chỉ mở trên database diễn tập lô riêng.");
        if(db.Database.CurrentTransaction is not null)throw new InvalidOperationException("Lưu phân bổ trả khách cần transaction riêng.");
        return employee;
    }

    private Task LockAsync(CancellationToken ct)=>db.Database.ExecuteSqlRawAsync("""
        DECLARE @lock int;
        EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 51902,'Cannot lock customer lot return preparation.',1;
        """,ct);

    private async Task<SalesReturn> ReceiptAsync(ClaimsPrincipal user,int returnId,int employee,CancellationToken ct)
    {
        var receipt=await db.SalesReturns.AsNoTracking().SingleOrDefaultAsync(row=>row.SalesReturnId==returnId,ct)
            ??throw Invalid("DOCUMENT","Không tìm thấy phiếu trả khách.");
        if(!Access.CanAccess(user,receipt.WarehouseId)||!await db.Employees.AnyAsync(row=>row.EmployeeId==employee&&row.IsActive,ct))
            throw new UnauthorizedAccessException("Kho ngoài phạm vi hoặc nhân viên ngừng hoạt động.");
        return receipt;
    }

    private async Task<LotCustomerReturnDraftPreview> ReadAsync(SalesReturn receipt,CancellationToken ct)
    {
        int id=receipt.SalesReturnId,exportId=receipt.ExportId,warehouse=receipt.WarehouseId;
        var export=await db.ExportReceipts.AsNoTracking().SingleOrDefaultAsync(row=>row.ExportId==exportId,ct);
        long? posting=await db.StockPostings.Where(row=>row.ExportId==exportId).Select(row=>(long?)row.PostingId).SingleOrDefaultAsync(ct);
        if(receipt.Status!="APPROVED"||export is null||export.Status!="COMPLETED"||export.CustomerId!=receipt.CustomerId
            ||export.WarehouseId!=warehouse||posting is null
            ||!await db.Warehouses.AnyAsync(row=>row.WarehouseId==warehouse&&row.IsActive,ct)
            ||await db.StockPostings.AnyAsync(row=>row.SalesReturnId==id,ct))
            throw Invalid("DOCUMENT","Cần phiếu trả chưa ghi sổ, đúng khách/kho và phiếu xuất gốc đã hoàn tất.");
        var details=await db.ReturnDetails.AsNoTracking().Where(row=>row.SalesReturnId==id).OrderBy(row=>row.ReturnDetailId).ToArrayAsync(ct);
        var tracked=await db.Database.SqlQuery<int>($"""
            SELECT ProductId AS Value FROM dbo.ProductLotSettings WHERE TrackingEnabled=1
                AND EXISTS(SELECT 1 FROM dbo.ReturnDetails d WHERE d.SalesReturnId={id} AND d.ProductId=ProductLotSettings.ProductId)
            """).ToArrayAsync(ct);
        var selected=details.Where(row=>tracked.Contains(row.ProductId)).ToArray();
        if(selected.Length is <1 or >50)throw Invalid("SCOPE","Cần từ 1 đến 50 dòng SKU đã cấu hình lô trong database thử.");
        var sources=new List<CustomerReturnLotSource>();
        var productLabels=await db.Products.AsNoTracking().Where(product=>tracked.Contains(product.ProductId))
            .ToDictionaryAsync(product=>product.ProductId,product=>product.ProductCode+" · "+product.ProductName,ct);
        var original=await db.ExportDetails.AsNoTracking().Where(row=>row.ExportId==exportId).ToDictionaryAsync(row=>row.ExportDetailId,ct);
        foreach(var row in selected)
        {
            if(row.WarehouseId!=warehouse||row.ExportId!=exportId||!original.TryGetValue(row.ExportDetailId,out var origin)
                ||origin.WarehouseId!=warehouse||origin.ProductId!=row.ProductId)
                throw Invalid("SOURCE","Dòng trả không khớp nguồn xuất, SKU hoặc kho hiện tại.");
            sources.Add(new(row.ReturnDetailId,warehouse,exportId,row.ExportDetailId,row.ProductId,row.LocationId,row.Quantity,row.Condition,productLabels[row.ProductId]));
        }
        if(await db.Products.CountAsync(row=>tracked.Contains(row.ProductId)&&row.IsActive,ct)!=tracked.Length)
            throw Invalid("SOURCE","Sản phẩm trả đã ngừng hoạt động.");
        int unresolved=await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS Value FROM dbo.ReturnDetails old JOIN dbo.StockPostings p ON p.SalesReturnId=old.SalesReturnId
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.SalesReturnLotPostingLines frozen
                WHERE frozen.PostingId=p.PostingId AND frozen.ReturnDetailId=old.ReturnDetailId
                    AND frozen.SalesReturnId=old.SalesReturnId AND frozen.WarehouseId=old.WarehouseId
                    AND frozen.SourceExportId=old.ExportId AND frozen.SourceExportDetailId=old.ExportDetailId
                    AND frozen.ProductId=old.ProductId AND frozen.LocationId=old.LocationId AND frozen.Condition=old.Condition)q
            WHERE ISNULL(q.Quantity,0)<>old.Quantity
                AND (EXISTS(SELECT 1 FROM dbo.ReturnDetails d JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                        WHERE d.SalesReturnId={id} AND d.ExportDetailId=old.ExportDetailId)
                    OR EXISTS(SELECT 1 FROM dbo.SalesReturnLotPostingLines frozen JOIN dbo.ReturnDetails d ON d.ExportDetailId=frozen.SourceExportDetailId
                        JOIN dbo.ProductLotSettings cfg ON cfg.ProductId=d.ProductId AND cfg.TrackingEnabled=1
                        WHERE d.SalesReturnId={id} AND frozen.PostingId=p.PostingId AND frozen.ReturnDetailId=old.ReturnDetailId))
            """).SingleAsync(ct);
        if(unresolved!=0)throw Invalid("LEGACY_ORIGIN","Hàng trả cũ chưa rõ lô nguồn; cần quản lý đối soát trước khi trả tiếp.");
        var origins=await db.Database.SqlQuery<CustomerReturnLotOrigin>($"""
            SELECT l.PostingId,l.ExportId,l.ExportDetailId,l.WarehouseId,l.ProductId,l.LotId,l.Quantity AS ExportedQuantity,
                CONVERT(decimal(18,2),ISNULL(q.Quantity,0)) AS ReturnedQuantity,lot.LotCode,lot.ManufactureDate,lot.ExpiryDate
            FROM dbo.ExportLotPostingLines l JOIN dbo.InventoryLots lot ON lot.LotId=l.LotId AND lot.ProductId=l.ProductId AND lot.IsVerified=1
            OUTER APPLY(SELECT SUM(Quantity) AS Quantity FROM dbo.SalesReturnLotPostingLines returned
                WHERE returned.SourcePostingId=l.PostingId AND returned.SourceExportDetailId=l.ExportDetailId AND returned.LotId=l.LotId)q
            WHERE l.PostingId={posting.Value} AND l.ExportId={exportId} AND l.WarehouseId={warehouse}
                AND EXISTS(SELECT 1 FROM dbo.ReturnDetails d WHERE d.SalesReturnId={id} AND d.ExportDetailId=l.ExportDetailId AND d.ProductId=l.ProductId)
            """).OrderBy(row=>row.ExportDetailId).ThenBy(row=>row.LotId).ToArrayAsync(ct);
        var locations=await db.WarehouseLocations.AsNoTracking().Where(row=>row.WarehouseId==warehouse)
            .Select(row=>new LotReceiptLocation(row.LocationId,row.WarehouseId,row.IsQuarantine,row.IsActive)).ToArrayAsync(ct);
        var current=await db.Database.SqlQuery<SavedDraft>($"""
            SELECT TOP(1) RequestId,Revision,SourceVersion FROM dbo.SalesReturnLotDrafts
            WHERE SalesReturnId={id} ORDER BY Revision DESC
            """).SingleOrDefaultAsync(ct);
        CustomerReturnLotInput[] allocations=current is null?[]:await db.Database.SqlQuery<CustomerReturnLotInput>($"""
            SELECT ReturnDetailId,SourcePostingId,LotId,Quantity FROM dbo.SalesReturnLotDraftLines WHERE RequestId={current.RequestId}
            ORDER BY ReturnDetailId,SourcePostingId,LotId
            """).ToArrayAsync(ct);
        return new(DraftVersion.For(receipt,details,export,posting),current?.Revision??0,sources.AsReadOnly(),Array.AsReadOnly(origins),
            Array.AsReadOnly(locations),current?.SourceVersion,Array.AsReadOnly(allocations));
    }

    private sealed record SavedDraft(Guid RequestId,int Revision,string SourceVersion);

    private static CustomerReturnLotValidationException Invalid(string code,string message)=>new(code,message);
}
