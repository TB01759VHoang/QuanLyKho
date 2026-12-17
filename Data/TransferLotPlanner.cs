using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class TransferLotValidationException(string code,string message):ArgumentException(message)
{
    public string Code{get;}=code;
}

/// <summary>Pure internal/two-step transfer proposals; no inventory/reservation mutation or implicit activation.</summary>
public static partial class TransferLotPlanner
{
    private const decimal RowMax=9999999999999999.99m;
    private const decimal AggregateMax=99999999999999999999999999.99m;

    public static TransferLotDispatchPlan PlanDispatch(TransferLotDocument document,WarehouseLotPolicy policy,DateTimeOffset now,
        IReadOnlyList<TransferLotLine> lines,IReadOnlyList<TransferLotLocation> locations,IReadOnlyList<TransferLotBalance> balances,
        IReadOnlyDictionary<int,bool> expiryRequired,IReadOnlyDictionary<int,decimal> protectedHeld)
    {
        ArgumentNullException.ThrowIfNull(balances);ArgumentNullException.ThrowIfNull(expiryRequired);ArgumentNullException.ThrowIfNull(protectedHeld);
        var context=Context(document,lines,locations,"APPROVED");DateOnly day=Day(policy,now,document.FromWarehouseId);
        foreach(var line in lines)
            if(!document.FromWarehouseActive||!document.ToWarehouseActive||!line.ProductActive
                ||!context.Locations[line.FromLocationId].IsActive||!context.Locations[line.ToLocationId].IsActive
                ||context.Locations[line.FromLocationId].IsQuarantine||context.Locations[line.ToLocationId].IsQuarantine)
                throw Invalid("LOCATION","Chuyển hai kho cần ô nguồn và đích hoạt động, ngoài cách ly.");
        var tracked=lines.Where(x=>x.IsTracked).OrderBy(x=>x.TransferDetailId).ToArray();
        var products=tracked.Select(x=>x.ProductId).ToHashSet();
        var physical=Balances(balances,document.FromWarehouseId,products,context.Locations);
        foreach(int product in products)
            if(!expiryRequired.ContainsKey(product)||!protectedHeld.TryGetValue(product,out decimal held)||!Aggregate(held))
                throw Invalid("POLICY","Cần chính sách SKU và toàn bộ lượng giữ của kho nguồn do máy chủ nạp.");
        if(tracked.Length==0)return new(day,false,Array.Empty<LotPick>(),Array.Empty<TransferLotDispatchAllocation>());
        // Omit lots without known, nonfuture warehouse age. No sentinel timestamp may become a pick.
        var candidates=physical.Values.Where(x=>x.ReceivedAt is DateTimeOffset age&&age<=now)
            .Select(x=>new LotExportCandidate(new(x.Lot.LotId,x.WarehouseId,x.LocationId,x.Lot.ProductId,x.Quantity,x.Lot.ExpiryDate,
                x.ReceivedAt!.Value,x.Lot.IsVerified,context.Locations[x.LocationId].IsQuarantine,
                x.IsActive&&context.Locations[x.LocationId].IsActive&&(x.Lot.ManufactureDate is null||x.Lot.ManufactureDate<=day)),
                x.BalanceVersion,x.IsOpeningCohort)).ToArray();
        LotExportPlan picks;
        try{
            picks=LotExportPlanner.Plan(policy,now,tracked.Select(x=>new LotExportSource(x.TransferDetailId,x.FromWarehouseId,x.FromLocationId,x.ProductId,x.Quantity)).ToArray(),
                candidates,expiryRequired,protectedHeld);
        }
        catch(InvalidOperationException){throw Invalid("INSUFFICIENT_ELIGIBLE","Không đủ tồn lô đủ điều kiện sau khi bảo vệ toàn bộ hàng đang giữ của kho nguồn.");}
        if(picks.RequiresSourceReallocation)return new(day,true,picks.SuggestedPicks,Array.Empty<TransferLotDispatchAllocation>());
        var allocations=picks.Allocations.Select(x=>{
            var line=context.Lines[x.ExportDetailId];var balance=physical[(line.ProductId,line.FromLocationId,x.LotId)];
            return new TransferLotDispatchAllocation(document.TransferId,line.TransferDetailId,line.FromWarehouseId,line.FromLocationId,
                line.ToWarehouseId,line.ToLocationId,balance.Lot,x.BaseQuantity,x.BalanceVersion,balance.ReceivedAt!.Value.ToUniversalTime(),balance.IsOpeningCohort);
        }).ToArray();
        return new(day,false,picks.SuggestedPicks,Array.AsReadOnly(allocations));
    }

    private sealed record TransferContext(Dictionary<int,TransferLotLine> Lines,Dictionary<int,TransferLotLocation> Locations);
    private static TransferContext Context(TransferLotDocument document,IReadOnlyList<TransferLotLine> lines,
        IReadOnlyList<TransferLotLocation> locations,string status,bool interWarehouse=true)
    {
        ArgumentNullException.ThrowIfNull(document);ArgumentNullException.ThrowIfNull(lines);ArgumentNullException.ThrowIfNull(locations);
        if(document.TransferId<=0||document.FromWarehouseId<=0||document.ToWarehouseId<=0
            ||(interWarehouse?document.FromWarehouseId==document.ToWarehouseId:document.FromWarehouseId!=document.ToWarehouseId)
            ||document.Status!=status)throw Invalid("DOCUMENT","Cần đúng loại chuyển vị trí/chuyển hai kho và trạng thái native của phiếu.");
        if(lines.Count is <1 or >50)throw Invalid("SOURCE","Cần đầy đủ từ 1 đến 50 dòng native của phiếu chuyển.");
        var byLocation=new Dictionary<int,TransferLotLocation>();
        foreach(var loc in locations)
            if(loc is null||loc.LocationId<=0||loc.WarehouseId<=0||!byLocation.TryAdd(loc.LocationId,loc))
                throw Invalid("LOCATION","Ảnh chụp vị trí thiếu định danh hoặc trùng ô.");
        var byLine=new Dictionary<int,TransferLotLine>();
        foreach(var line in lines)
            if(line is null||line.TransferDetailId<=0||line.TransferId!=document.TransferId||line.ProductId<=0||!Positive(line.Quantity)
                ||line.FromWarehouseId!=document.FromWarehouseId||line.ToWarehouseId!=document.ToWarehouseId||line.FromLocationId==line.ToLocationId
                ||!byLocation.TryGetValue(line.FromLocationId,out var from)||from.WarehouseId!=line.FromWarehouseId
                ||!byLocation.TryGetValue(line.ToLocationId,out var to)||to.WarehouseId!=line.ToWarehouseId||!byLine.TryAdd(line.TransferDetailId,line))
                throw Invalid("SOURCE","Dòng chuyển, kho/ô nguồn–đích hoặc lượng cơ sở không khớp; không gộp/bù giữa các dòng.");
        if(lines.GroupBy(x=>x.ProductId).Any(group=>group.Select(x=>x.IsTracked).Distinct().Count()!=1||group.Select(x=>x.ProductActive).Distinct().Count()!=1))
            throw Invalid("SOURCE","Các dòng cùng SKU phải có cùng trạng thái hoạt động và cấu hình theo dõi do máy chủ nạp.");
        return new(byLine,byLocation);
    }

    private static Dictionary<(int Product,int Location,int Lot),TransferLotBalance> Balances(IReadOnlyList<TransferLotBalance> balances,
        int warehouse,HashSet<int> products,Dictionary<int,TransferLotLocation> locations)
    {
        var byKey=new Dictionary<(int Product,int Location,int Lot),TransferLotBalance>();
        var identities=new Dictionary<int,(LotReceiptIdentity Lot,DateTimeOffset? Age,bool Opening)>();
        foreach(var balance in balances)
        {
            if(balance is null||balance.Lot is null)throw Invalid("BALANCE_SNAPSHOT","Ảnh chụp số dư lô không hợp lệ.");
            if(balance.WarehouseId!=warehouse||!products.Contains(balance.Lot.ProductId))continue;
            if(!Identity(balance.Lot)||!DocumentRules.IsAmount(balance.Quantity)||!Version(balance.BalanceVersion)
                ||!locations.TryGetValue(balance.LocationId,out var loc)||loc.WarehouseId!=warehouse
                ||!byKey.TryAdd((balance.Lot.ProductId,balance.LocationId,balance.Lot.LotId),balance)
                ||(identities.TryGetValue(balance.Lot.LotId,out var existing)&&existing!=(balance.Lot,balance.ReceivedAt,balance.IsOpeningCohort)))
                throw Invalid("BALANCE_SNAPSHOT","Số dư, phiên bản, vị trí hoặc nhận diện lô không nhất quán; tải lại toàn bộ phạm vi.");
            identities[balance.Lot.LotId]=(balance.Lot,balance.ReceivedAt,balance.IsOpeningCohort);
        }
        return byKey;
    }

    private static DateOnly Day(WarehouseLotPolicy policy,DateTimeOffset now,int warehouse)
    {
        if(policy is null||policy.WarehouseId!=warehouse)throw Invalid("POLICY","Chính sách phải thuộc đúng kho thực hiện.");
        try{return WarehouseLotClock.LocalDate(now,policy);}
        catch(Exception e)when(e is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {throw Invalid("POLICY","Cần chính sách hạn và múi giờ kho được xác nhận, có bằng chứng.");}
    }
    private static bool Positive(decimal value)=>value>0&&DocumentRules.IsAmount(value);
    private static bool Aggregate(decimal value)=>value>=0&&value<=AggregateMax&&decimal.Round(value,2)==value;
    private static bool Version(string? value)=>value is not null&&value.Length==16&&value.All(Uri.IsHexDigit);
    private static bool Identity(LotReceiptIdentity? lot)=>lot is not null&&lot.LotId>0&&lot.ProductId>0&&!string.IsNullOrWhiteSpace(lot.LotCode)
        &&lot.LotCode.Length<=80&&lot.LotCode==lot.LotCode.Trim()&&!(lot.ManufactureDate>lot.ExpiryDate)
        &&(lot.IsVerified?!string.Equals(lot.LotCode,"__UNVERIFIED__",StringComparison.OrdinalIgnoreCase)
            :string.Equals(lot.LotCode,"__UNVERIFIED__",StringComparison.OrdinalIgnoreCase)&&lot.ManufactureDate is null&&lot.ExpiryDate is null);
    private static TransferLotValidationException Invalid(string code,string message)=>new(code,message);
}
