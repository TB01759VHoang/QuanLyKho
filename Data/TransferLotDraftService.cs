using System.Data;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record TransferLotDraftPreview(TransferLotDraftMode Mode,string SourceVersion,string PolicyVersion,int Revision,DateOnly WarehouseDate,
    DateTimeOffset SnapshotAtUtc,WarehouseLotPolicy Policy,TransferLotDocument Document,IReadOnlyList<TransferLotLine> Lines,
    IReadOnlyList<TransferLotLocation> Locations,IReadOnlyList<TransferLotBalance> Balances,IReadOnlyDictionary<int,bool> ExpiryRequired,
    IReadOnlyDictionary<int,decimal> ProtectedHeld,TransferLotDispatchPlan? DispatchPlan);

/// <summary>Isolated preparation for native TRANSFER/TRANSFER_SHIP only. Does not post, alter native documents or enable tracking.</summary>
public sealed partial class TransferLotDraftService(WarehouseDbContext db)
{
    private sealed record Saved(int TransferId,string Mode,int FromWarehouseId,int ToWarehouseId,int Revision,int ExpectedRevision,int EmployeeId,
        string SourceVersion,string RequestHash,byte[] PolicyVersion,DateOnly WarehouseDate,DateTime SnapshotAtUtc,int NativeCount,int TrackedCount,
        int ProductCount,int AllocationCount,string FrozenHash);

    public async Task<TransferLotDraftPreview> PreviewAsync(ClaimsPrincipal user,int transferId,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(transferId<=0)throw Invalid("REQUEST","Phiếu chuyển không hợp lệ.");
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);await LockAsync(ct);
        var transfer=await DocumentAsync(transferId,ct);var mode=Mode(transfer.FromWarehouseId,transfer.ToWarehouseId);
        await AuthorizeAsync(user,employee,transfer.FromWarehouseId,transfer.ToWarehouseId,mode,ct);
        var preview=await ReadLiveAsync(transfer,ct);await tr.CommitAsync(ct);return preview;
    }

    public async Task<TransferLotDraftResult> SaveAsync(ClaimsPrincipal user,Guid requestId,TransferLotDraftMode mode,int transferId,int expectedRevision,
        string expectedSourceVersion,string expectedPolicyVersion,DateOnly expectedWarehouseDate,IReadOnlyList<TransferLotDraftInput> inputs,CancellationToken ct)
    {
        int employee=ValidateAccess(user);
        if(requestId==Guid.Empty)throw Invalid("REQUEST","Thiếu mã yêu cầu lưu chuyển lô.");
        ArgumentNullException.ThrowIfNull(inputs);var owned=inputs.ToArray();
        string hash=TransferLotDraftRequest.Hash(mode,transferId,expectedRevision,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate,owned);
        await using var tr=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);await LockAsync(ct);
        var saved=await SavedAsync(requestId,ct);
        if(saved is not null)
        {
            if(saved.TransferId!=transferId||saved.EmployeeId!=employee||saved.Mode!=TransferLotDraftRequest.Code(mode)||saved.RequestHash!=hash)
                throw Invalid("REQUEST_REUSE","Mã yêu cầu đã thuộc chứng từ, loại chuyển, nhân viên hoặc intent khác.");
            await AuthorizeAsync(user,employee,saved.FromWarehouseId,saved.ToWarehouseId,mode,ct);
            await VerifyReceiptAsync(requestId,saved,ct);await tr.CommitAsync(ct);return new(requestId,transferId,mode,saved.Revision,true);
        }
        var transfer=await DocumentAsync(transferId,ct);
        await AuthorizeAsync(user,employee,transfer.FromWarehouseId,transfer.ToWarehouseId,mode,ct);
        var live=await ReadLiveAsync(transfer,ct);
        if(live.Mode!=mode)throw Invalid("MODE","Phiếu đã đổi loại chuyển; tải lại và lập phân bổ mới.");
        if(live.Revision!=expectedRevision)throw Invalid("STALE_REVISION","Phân bổ chuyển đã đổi; tải lại trước khi lưu.");
        if(!string.Equals(live.SourceVersion,expectedSourceVersion,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_SOURCE","Phiếu, toàn bộ tồn/metadata/giữ hoặc cấu hình SKU đã đổi.");
        if(!string.Equals(live.PolicyVersion,expectedPolicyVersion,StringComparison.OrdinalIgnoreCase))throw Invalid("STALE_POLICY","Chính sách kho nguồn đã đổi.");
        if(live.WarehouseDate!=expectedWarehouseDate)throw Invalid("STALE_DAY","Đã qua ngày địa phương của kho; lập lại phân bổ.");
        TransferLotDraftAllocationSnapshot[] allocations;
        if(mode==TransferLotDraftMode.Ship)
        {
            var plan=live.DispatchPlan??throw Invalid("AUDIT","Thiếu đề nghị xuất nguồn đã nạp từ server.");
            if(plan.RequiresSourceReallocation)throw Invalid("REALLOCATION","Cần sửa phân bố ô native tường minh theo gợi ý FEFO/FIFO rồi lập phân bổ mới.");
            if(plan.Allocations.Count>500)throw Invalid("SCOPE","Phân bổ vượt 500 dòng lô; cần chia chứng từ theo quy trình hiện có.");
            var expected=plan.Allocations.Select(x=>new TransferLotDraftInput(x.TransferDetailId,x.Lot.LotId,x.Quantity,x.BalanceVersion)).ToArray();
            if(TransferLotDraftRequest.Hash(mode,transferId,expectedRevision,expectedSourceVersion,expectedPolicyVersion,expectedWarehouseDate,expected)!=hash)
                throw Invalid("STALE_ALLOCATION","Phân bổ xác nhận khác FEFO/FIFO hiện tại; tải lại và xác nhận nguồn mới.");
            allocations=plan.Allocations.Select(x=>new TransferLotDraftAllocationSnapshot(x.TransferDetailId,x.Lot.ProductId,x.Lot.LotId,x.FromLocationId,x.ToLocationId,
                x.Quantity,x.BalanceVersion,x.Lot.LotCode,x.Lot.ManufactureDate,x.Lot.ExpiryDate,x.Lot.IsVerified,x.SourceReceivedAt.UtcDateTime,x.IsOpeningCohort)).ToArray();
        }
        else
        {
            var plan=TransferLotPlanner.PlanMove(live.Document,live.Policy,live.SnapshotAtUtc,live.Lines,live.Locations,live.Balances,
                owned.Select(x=>new TransferLotMoveInput(x.TransferDetailId,x.LotId,x.Quantity,x.ExpectedBalanceVersion)).ToArray(),live.ExpiryRequired,live.ProtectedHeld);
            var balances=live.Balances.ToDictionary(x=>(x.Lot.ProductId,x.LocationId,x.Lot.LotId));
            allocations=plan.Allocations.Select(x=>{var b=balances[(x.Lot.ProductId,x.FromLocationId,x.Lot.LotId)];
                return new TransferLotDraftAllocationSnapshot(x.TransferDetailId,x.Lot.ProductId,x.Lot.LotId,x.FromLocationId,x.ToLocationId,x.Quantity,x.SourceBalanceVersion,
                    x.Lot.LotCode,x.Lot.ManufactureDate,x.Lot.ExpiryDate,x.Lot.IsVerified,b.ReceivedAt?.UtcDateTime,b.IsOpeningCohort);}).ToArray();
        }
        var locations=live.Locations.ToDictionary(x=>x.LocationId);
        var native=live.Lines.Select(x=>new TransferLotDraftNativeSnapshot(x.TransferDetailId,x.ProductId,x.FromLocationId,x.ToLocationId,x.Quantity,x.IsTracked,x.ProductActive,
            locations[x.FromLocationId].IsQuarantine,locations[x.ToLocationId].IsQuarantine)).ToArray();
        var products=live.ExpiryRequired.OrderBy(x=>x.Key).Select(x=>new TransferLotDraftProductSnapshot(x.Key,x.Value)).ToArray();
        int revision=checked(expectedRevision+1);string code=TransferLotDraftRequest.Code(mode);
        saved=new(transferId,code,transfer.FromWarehouseId,transfer.ToWarehouseId,revision,expectedRevision,employee,live.SourceVersion,hash,Convert.FromHexString(live.PolicyVersion),
            live.WarehouseDate,live.SnapshotAtUtc.UtcDateTime,native.Length,native.Count(x=>x.IsTracked),products.Length,allocations.Length,"");
        saved=saved with{FrozenHash=TransferLotDraftRequest.SealHash(Seal(saved),native,products,allocations)};
        string nativeJson=JsonSerializer.Serialize(native),productJson=JsonSerializer.Serialize(products);
        string allocationJson=JsonSerializer.Serialize(allocations.Select(x=>new{x.TransferDetailId,x.ProductId,x.LotId,x.FromLocationId,x.ToLocationId,x.Quantity,
            ExpectedBalanceVersion="0x"+x.BalanceVersion,x.LotCode,x.ManufactureDate,x.ExpiryDate,x.IsVerified,x.SourceReceivedAt,x.IsOpeningCohort}));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.TransferLotDrafts(RequestId,TransferId,FromWarehouseId,ToWarehouseId,Mode,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,FrozenHash,
                PolicyVersion,PlannedWarehouseDate,SnapshotAtUtc,NativeCount,TrackedCount,ProductCount,AllocationCount)
            VALUES({requestId},{transferId},{saved.FromWarehouseId},{saved.ToWarehouseId},{code},{revision},{expectedRevision},{employee},{saved.SourceVersion},{hash},{saved.FrozenHash},
                {saved.PolicyVersion},{saved.WarehouseDate},{saved.SnapshotAtUtc},{saved.NativeCount},{saved.TrackedCount},{saved.ProductCount},{saved.AllocationCount});
            INSERT dbo.TransferLotDraftNativeLines(RequestId,TransferId,FromWarehouseId,ToWarehouseId,Mode,TransferDetailId,ProductId,FromLocationId,ToLocationId,Quantity,IsTracked,ProductActive,FromQuarantine,ToQuarantine)
            SELECT {requestId},{transferId},{saved.FromWarehouseId},{saved.ToWarehouseId},{code},TransferDetailId,ProductId,FromLocationId,ToLocationId,Quantity,IsTracked,ProductActive,FromQuarantine,ToQuarantine
            FROM OPENJSON({nativeJson}) WITH(TransferDetailId int,ProductId int,FromLocationId int,ToLocationId int,Quantity decimal(18,2),IsTracked bit,ProductActive bit,FromQuarantine bit,ToQuarantine bit);
            INSERT dbo.TransferLotDraftProducts(RequestId,TransferId,ProductId,ExpiryRequired)
            SELECT {requestId},{transferId},ProductId,ExpiryRequired FROM OPENJSON({productJson}) WITH(ProductId int,ExpiryRequired bit);
            INSERT dbo.TransferLotDraftAllocations(RequestId,TransferDetailId,ProductId,LotId,FromLocationId,ToLocationId,Quantity,ExpectedBalanceVersion,
                LotCode,ManufactureDate,ExpiryDate,IsVerified,SourceReceivedAt,IsOpeningCohort)
            SELECT {requestId},TransferDetailId,ProductId,LotId,FromLocationId,ToLocationId,Quantity,CONVERT(binary(8),ExpectedBalanceVersion,1),
                LotCode,ManufactureDate,ExpiryDate,IsVerified,SourceReceivedAt,IsOpeningCohort FROM OPENJSON({allocationJson})
            WITH(TransferDetailId int,ProductId int,LotId int,FromLocationId int,ToLocationId int,Quantity decimal(18,2),ExpectedBalanceVersion varchar(18),
                LotCode nvarchar(80),ManufactureDate date,ExpiryDate date,IsVerified bit,SourceReceivedAt datetime2,IsOpeningCohort bit);
            """,ct);
        await VerifyReceiptAsync(requestId,saved,ct);await EnsureDayAsync(live,ct);await tr.CommitAsync(ct);return new(requestId,transferId,mode,revision,false);
    }

    private int ValidateAccess(ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if(user.Identity?.IsAuthenticated!=true||!Access.Can(user,Access.WarehouseRead)
            ||!(Access.Can(user,Access.Transfer)||Access.Can(user,Access.PostTransfer)||Access.Can(user,Access.Export))
            ||!int.TryParse(user.FindFirst(Access.EmployeeClaim)?.Value,NumberStyles.None,CultureInfo.InvariantCulture,out int employee)||employee<=0)
            throw new UnauthorizedAccessException("Cần quyền xem kho, thao tác chuyển/xuất và nhân viên hợp lệ.");
        if(!db.Database.GetDbConnection().Database.StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))
            throw new InvalidOperationException("Lưu chuyển lô hiện chỉ mở trên database diễn tập lô riêng.");
        if(db.Database.CurrentTransaction is not null)throw new InvalidOperationException("Adapter chuyển lô cần transaction riêng.");
        return employee;
    }
    private async Task AuthorizeAsync(ClaimsPrincipal user,int employee,int from,int to,TransferLotDraftMode mode,CancellationToken ct)
    {
        bool admin=user.IsInRole(Access.Admin);
        async Task<bool> Scope(int warehouse)=>Access.CanAccess(user,warehouse)&&(admin||await db.WarehouseEmployees.AnyAsync(x=>x.WarehouseId==warehouse&&x.EmployeeId==employee,ct));
        if(!await db.Employees.AnyAsync(x=>x.EmployeeId==employee&&x.IsActive,ct)||!await Scope(from))throw new UnauthorizedAccessException("Nhân viên/kho nguồn không còn thuộc phạm vi hiện tại.");
        bool sourcePosting=Access.Can(user,Access.PostTransfer)||mode==TransferLotDraftMode.Ship&&Access.Can(user,Access.Export);
        if(!sourcePosting&&(!Access.Can(user,Access.Transfer)||!await Scope(to)))throw new UnauthorizedAccessException("Lập chuyển cần phạm vi hai kho; xuất nguồn cần quyền xác nhận tương ứng.");
    }
    private Task LockAsync(CancellationToken ct)=>db.Database.ExecuteSqlRawAsync("""
        DECLARE @lock int;EXEC @lock=sys.sp_getapplock @Resource=N'dbo.PostStockDocument',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=15000;
        IF @lock<0 THROW 52402,'Cannot lock lot transfer preparation.',1;
        """,ct);
    private async Task<StockTransfer> DocumentAsync(int id,CancellationToken ct)=>await db.StockTransfers.FromSqlInterpolated($"SELECT * FROM dbo.StockTransfers WITH(UPDLOCK,HOLDLOCK) WHERE TransferId={id}")
        .AsNoTracking().SingleOrDefaultAsync(ct)??throw Invalid("DOCUMENT","Không tìm thấy phiếu chuyển.");
    private Task<Saved?> SavedAsync(Guid request,CancellationToken ct)=>db.Database.SqlQuery<Saved>($"""
        SELECT TransferId,Mode,FromWarehouseId,ToWarehouseId,Revision,ExpectedRevision,EmployeeId,SourceVersion,RequestHash,PolicyVersion,
            PlannedWarehouseDate AS WarehouseDate,SnapshotAtUtc,NativeCount,TrackedCount,ProductCount,AllocationCount,FrozenHash FROM dbo.TransferLotDrafts WHERE RequestId={request}
        """).SingleOrDefaultAsync(ct);
    private static TransferLotDraftSeal Seal(Saved h)=>new(h.TransferId,h.Mode,h.FromWarehouseId,h.ToWarehouseId,h.Revision,h.ExpectedRevision,h.EmployeeId,
        h.SourceVersion,h.RequestHash,Convert.ToHexString(h.PolicyVersion),h.WarehouseDate,h.SnapshotAtUtc,h.NativeCount,h.TrackedCount,h.ProductCount,h.AllocationCount);
    private static TransferLotDraftMode Mode(int from,int to)=>from==to?TransferLotDraftMode.Move:TransferLotDraftMode.Ship;
    private static TransferLotValidationException Invalid(string code,string message)=>new(code,message);
}
