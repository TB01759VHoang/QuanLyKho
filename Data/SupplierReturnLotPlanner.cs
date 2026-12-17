using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class SupplierReturnLotValidationException(string code,string message):ArgumentException(message)
{
    public string Code{get;}=code;
}

/// <summary>
/// Uses complete server-owned source/balance snapshots. The posting transaction must reload
/// provenance, prior usage, rowversions, holds and the warehouse date before decrementing either stock ledger.
/// </summary>
public static class SupplierReturnLotPlanner
{
    private const decimal AggregateMax=99999999999999999999999999.99m;

    public static SupplierReturnLotPlan Plan(WarehouseLotPolicy policy,DateTimeOffset now,
        IReadOnlyList<SupplierReturnLotSource> sources,IReadOnlyList<SupplierReturnLotReceipt> receipts,
        IReadOnlyList<SupplierReturnLotOrigin> origins,IReadOnlyList<SupplierReturnLotInput> inputs,
        IReadOnlyList<SupplierReturnLotBalance> balances,IReadOnlyDictionary<int,bool> expiryRequired,IReadOnlyDictionary<int,decimal> protectedHeld)
    {
        ArgumentNullException.ThrowIfNull(sources);ArgumentNullException.ThrowIfNull(receipts);
        ArgumentNullException.ThrowIfNull(origins);ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(balances);ArgumentNullException.ThrowIfNull(expiryRequired);ArgumentNullException.ThrowIfNull(protectedHeld);
        DateOnly day;
        try{day=WarehouseLotClock.LocalDate(now,policy);}
        catch(Exception error)when(error is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException)
        {throw Invalid("POLICY","Cần chính sách hạn và múi giờ kho đã được xác nhận.");}
        int warehouse=policy.WarehouseId;
        if(sources.Count is <1 or >50||inputs.Count is <1 or >500)
            throw Invalid("SCOPE","Cần từ 1 đến 50 dòng trả, tối đa 500 phân bổ lô.");
        var sourceById=new Dictionary<int,SupplierReturnLotSource>();
        foreach(var source in sources)
            if(source is null||source.PurchaseReturnDetailId<=0||source.ImportId<=0||source.ImportDetailId<=0||source.ProductId<=0
                ||source.WarehouseId!=warehouse||source.LocationId<=0||!Positive(source.Quantity)||!sourceById.TryAdd(source.PurchaseReturnDetailId,source))
                throw Invalid("SOURCE","Dòng trả hoặc số lượng cơ sở không hợp lệ, bị trùng hoặc khác kho.");
        if(sources.Select(row=>row.ImportId).Distinct().Count()!=1)
            throw Invalid("SOURCE","Một phiếu trả chỉ được tham chiếu một phiếu nhập gốc.");
        var receiptById=new Dictionary<int,SupplierReturnLotReceipt>();
        foreach(var receipt in receipts)
            if(receipt is null||receipt.PostingId<=0||receipt.ImportId!=sources[0].ImportId||receipt.ImportDetailId<=0||receipt.WarehouseId!=warehouse
                ||receipt.ProductId<=0||receipt.GoodLocationId<=0||receipt.QuarantineLocationId is <=0||!Positive(receipt.BaseQuantity)
                ||!DocumentRules.IsAmount(receipt.GoodQuantity)||!DocumentRules.IsAmount(receipt.BadQuantity)
                ||receipt.GoodQuantity+receipt.BadQuantity!=receipt.BaseQuantity||(receipt.BadQuantity>0&&receipt.QuarantineLocationId is null)
                ||!receiptById.TryAdd(receipt.ImportDetailId,receipt))
                throw Invalid("RECEIPT_SNAPSHOT","Cần ảnh chụp nhập/kiểm hàng gốc đầy đủ, nhất quán và không trùng.");
        foreach(var source in sources)
        {
            if(!receiptById.TryGetValue(source.ImportDetailId,out var receipt)||receipt.ProductId!=source.ProductId)
                throw Invalid("SOURCE","Không tìm thấy đúng dòng nhập gốc của SKU đang trả.");
            if(receipt.BadQuantity>0&&source.LocationId!=receipt.QuarantineLocationId)
                throw Invalid("SOURCE_LOCATION","Hàng lỗi phải trả từ đúng ô cách ly của dòng nhập gốc.");
        }
        var originById=new Dictionary<(long Posting,int Detail,int Lot),SupplierReturnLotOrigin>();
        foreach(var origin in origins)
        {
            if(origin is null||!receiptById.TryGetValue(origin.ImportDetailId,out var receipt)||origin.PostingId!=receipt.PostingId
                ||origin.ImportId!=receipt.ImportId||origin.WarehouseId!=warehouse||origin.ProductId!=receipt.ProductId||origin.LotId<=0
                ||origin.GoodLocationId!=receipt.GoodLocationId||origin.QuarantineLocationId is <=0||!DocumentRules.IsAmount(origin.GoodQuantity)||!DocumentRules.IsAmount(origin.BadQuantity)
                ||origin.GoodQuantity+origin.BadQuantity<=0||origin.GoodQuantity+origin.BadQuantity>receipt.BaseQuantity
                ||(origin.BadQuantity>0&&origin.QuarantineLocationId!=receipt.QuarantineLocationId)
                ||!DocumentRules.IsAmount(origin.ReturnedQuantity)
                ||origin.ReturnedQuantity>(receipt.BadQuantity>0?origin.BadQuantity:origin.GoodQuantity)
                ||!originById.TryAdd((origin.PostingId,origin.ImportDetailId,origin.LotId),origin))
                throw Invalid("ORIGIN_SNAPSHOT","Sổ nhập lô hoặc lượng đã trả không khớp biên bản nhập gốc; cần đối soát.");
        }
        foreach(var receipt in receiptById.Values)
        {
            var rows=origins.Where(row=>row.PostingId==receipt.PostingId&&row.ImportDetailId==receipt.ImportDetailId).ToArray();
            if(rows.Sum(row=>row.GoodQuantity)!=receipt.GoodQuantity||rows.Sum(row=>row.BadQuantity)!=receipt.BadQuantity)
                throw Invalid("ORIGIN_SNAPSHOT","Sổ lô phải phủ đủ lượng đạt/lỗi của dòng nhập gốc, không được bỏ qua lô.");
        }
        var products=sources.Select(row=>row.ProductId).ToHashSet();
        var balanceById=new Dictionary<(int Product,int Location,int Lot),SupplierReturnLotBalance>();
        foreach(var row in balances)
        {
            if(row is null||row.Lot is null)throw Invalid("BALANCE_SNAPSHOT","Ảnh chụp số dư lô không hợp lệ.");
            if(row.Lot.WarehouseId!=warehouse||!products.Contains(row.Lot.ProductId))continue;
            if(row.Lot.LotId<=0||row.Lot.LocationId<=0||!DocumentRules.IsAmount(row.Lot.Available)||!Version(row.BalanceVersion)
                ||!balanceById.TryAdd((row.Lot.ProductId,row.Lot.LocationId,row.Lot.LotId),row))
                throw Invalid("BALANCE_SNAPSHOT","Số dư hoặc phiên bản lô/ô không hợp lệ, bị trùng; cần tải lại.");
        }
        foreach(int product in products)
            if(!expiryRequired.ContainsKey(product)||!protectedHeld.TryGetValue(product,out decimal held)||!AggregateAmount(held))
                throw Invalid("POLICY","Máy chủ phải nạp đủ cấu hình SKU và toàn bộ lượng giữ cần bảo vệ.");
        var seen=new HashSet<(int Detail,long Posting,int Lot)>();
        var originUsed=new Dictionary<(long Posting,int Detail,int Lot),decimal>();
        var balanceUsed=new Dictionary<(int Product,int Location,int Lot),decimal>();
        var totals=new Dictionary<int,decimal>();
        var allocations=new List<SupplierReturnLotAllocation>();
        foreach(var input in inputs)
        {
            if(input is null||!sourceById.TryGetValue(input.PurchaseReturnDetailId,out var source))
                throw Invalid("SOURCE","Phân bổ không thuộc dòng trả hiện tại.");
            if(!Positive(input.Quantity))throw Invalid("QUANTITY","Lượng trả lô phải dương, tối đa hai chữ số thập phân.");
            if(!seen.Add((input.PurchaseReturnDetailId,input.SourcePostingId,input.LotId)))
                throw Invalid("DUPLICATE","Gộp phân bổ trùng cùng dòng và lô nhập gốc.");
            var receipt=receiptById[source.ImportDetailId];var originKey=(input.SourcePostingId,source.ImportDetailId,input.LotId);
            if(!originById.TryGetValue(originKey,out var origin))
                throw Invalid("ORIGIN","Chỉ được trả đúng bút toán, dòng và lô nhập gốc.");
            bool rejected=receipt.BadQuantity>0;
            decimal used=originUsed.GetValueOrDefault(originKey)+input.Quantity;
            if(used>(rejected?origin.BadQuantity:origin.GoodQuantity)-origin.ReturnedQuantity)
                throw Invalid("OVER_RETURN","Tổng trả vượt lượng còn được trả của đúng lô đạt/lỗi nguồn.");
            var balanceKey=(source.ProductId,source.LocationId,input.LotId);
            if(!balanceById.TryGetValue(balanceKey,out var balance)||!balance.Lot.IsActive||!balance.Lot.IsVerified
                ||(rejected&&!balance.Lot.IsQuarantine))
                throw Invalid("BALANCE","Cần số dư lô đã xác minh ở ô nguồn hoạt động, đúng trạng thái cách ly.");
            if(!Version(input.ExpectedBalanceVersion)||!string.Equals(input.ExpectedBalanceVersion,balance.BalanceVersion,StringComparison.OrdinalIgnoreCase))
                throw Invalid("STALE_BALANCE","Phiên bản số dư đã đổi; tải lại trước khi phân bổ trả.");
            decimal physical=balanceUsed.GetValueOrDefault(balanceKey)+input.Quantity;
            if(physical>balance.Lot.Available)throw Invalid("INSUFFICIENT_BALANCE","Tổng trả vượt số dư lô thực tế ở ô nguồn.");
            originUsed[originKey]=used;balanceUsed[balanceKey]=physical;
            totals[source.PurchaseReturnDetailId]=totals.GetValueOrDefault(source.PurchaseReturnDetailId)+input.Quantity;
            allocations.Add(new(source.PurchaseReturnDetailId,origin.PostingId,receipt.ImportId,receipt.ImportDetailId,warehouse,source.ProductId,
                origin.LotId,source.LocationId,input.Quantity,rejected,balance.BalanceVersion.ToUpperInvariant()));
        }
        if(sources.Any(row=>totals.GetValueOrDefault(row.PurchaseReturnDetailId)!=row.Quantity))
            throw Invalid("TOTAL","Tổng lô phải khớp riêng từng dòng trả; không bù giữa các dòng.");
        bool Eligible(SupplierReturnLotBalance row)=>row.HasKnownAge&&row.Lot.IsActive&&row.Lot.IsVerified&&!row.Lot.IsQuarantine
            &&(!row.IsOpeningCohort||policy.OpeningCohortFifoAllowed)
            &&WarehouseLotClock.IsEligible(row.Lot.ExpiryDate,day,expiryRequired[row.Lot.ProductId],policy.ExpiryDayInclusive);
        var impacts=new List<SupplierReturnLotHoldImpact>();
        foreach(int product in products.Order())
        {
            decimal before=0,returned=0;
            foreach(var item in balanceById.Where(row=>row.Key.Product==product&&Eligible(row.Value)))
            {
                if(item.Value.Lot.Available>AggregateMax-before)throw Invalid("BALANCE_SNAPSHOT","Tổng khả dụng vượt miền decimal(28,2).");
                before+=item.Value.Lot.Available;returned+=balanceUsed.GetValueOrDefault(item.Key);
            }
            // Quarantine/expired returns do not reduce saleable stock, even if pre-existing holds
            // already exceed eligibility after an overnight expiry. They must not consume holds.
            if(returned>0&&before-returned<protectedHeld[product])
                throw Invalid("HOLDS","Trả nhà cung cấp sẽ làm thiếu hàng đủ điều kiện đang giữ cho đơn bán.");
            impacts.Add(new(product,before,returned,protectedHeld[product]));
        }
        return new(day,Array.AsReadOnly(allocations.OrderBy(row=>row.PurchaseReturnDetailId).ThenBy(row=>row.SourcePostingId).ThenBy(row=>row.LotId).ToArray()),
            impacts.AsReadOnly());
    }

    private static bool Positive(decimal value)=>value>0&&DocumentRules.IsAmount(value);
    private static bool AggregateAmount(decimal value)=>value>=0&&value<=AggregateMax&&decimal.Round(value,2)==value;
    private static bool Version(string? value)=>value is not null&&value.Length==16&&value.All(Uri.IsHexDigit);
    private static SupplierReturnLotValidationException Invalid(string code,string message)=>new(code,message);
}
