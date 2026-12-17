using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class CustomerReturnLotValidationException(string code,string message):ArgumentException(message)
{
    public string Code{get;}=code;
}

/// <summary>Proposal only. Origin/previous usage must be loaded from posted ledgers and rechecked under the posting lock.</summary>
public static class CustomerReturnLotPlanner
{
    public static IReadOnlyList<CustomerReturnLotAllocation> Plan(int warehouseId,IReadOnlyList<CustomerReturnLotSource> sources,
        IReadOnlyList<CustomerReturnLotOrigin> origins,IReadOnlyList<CustomerReturnLotInput> inputs,IReadOnlyList<LotReceiptLocation> locations)
    {
        ArgumentNullException.ThrowIfNull(sources);ArgumentNullException.ThrowIfNull(origins);
        ArgumentNullException.ThrowIfNull(inputs);ArgumentNullException.ThrowIfNull(locations);
        if(warehouseId<=0||sources.Count is <1 or >50||inputs.Count is <1 or >500)
            throw Invalid("SCOPE","Cần kho và từ 1 đến 50 dòng trả, tối đa 500 phân bổ lô.");
        var byLine=new Dictionary<int,CustomerReturnLotSource>();
        var byOrigin=new Dictionary<(long Posting,int Detail,int Lot),CustomerReturnLotOrigin>();
        var byLocation=new Dictionary<int,LotReceiptLocation>();
        foreach(var loc in locations)
            if(loc is null||loc.LocationId<=0||!byLocation.TryAdd(loc.LocationId,loc))throw Invalid("DESTINATION","Danh sách ô không hợp lệ hoặc bị trùng.");
        foreach(var row in sources)
        {
            if(row is null||row.ReturnDetailId<=0||row.WarehouseId!=warehouseId||row.ExportId<=0||row.ExportDetailId<=0||row.ProductId<=0
                ||!Amount(row.Quantity)||row.Quantity==0||row.Condition is not("GOOD" or "DAMAGED")||!byLine.TryAdd(row.ReturnDetailId,row))
                throw Invalid("SOURCE","Dòng trả phải thuộc đúng kho, chứng từ xuất và số lượng cơ sở hợp lệ.");
            if(!byLocation.TryGetValue(row.LocationId,out var loc)||!loc.IsActive||loc.WarehouseId!=warehouseId
                ||(row.Condition=="DAMAGED"&&!loc.IsQuarantine))throw Invalid("DESTINATION","Hàng hỏng cần ô cách ly hoạt động, cùng kho trả.");
        }
        foreach(var origin in origins)
            if(origin is null||origin.PostingId<=0||origin.ExportId<=0||origin.ExportDetailId<=0||origin.WarehouseId<=0||origin.ProductId<=0||origin.LotId<=0
                ||!Amount(origin.ExportedQuantity)||origin.ExportedQuantity==0||!Amount(origin.ReturnedQuantity)||origin.ReturnedQuantity>origin.ExportedQuantity
                ||!byOrigin.TryAdd((origin.PostingId,origin.ExportDetailId,origin.LotId),origin))
                throw Invalid("SOURCE_SNAPSHOT","Sổ xuất lô hoặc lượng đã trả không hợp lệ; cần đối soát nguồn.");
        var seen=new HashSet<(int Detail,long Posting,int Lot)>();
        var used=new Dictionary<(long Posting,int Detail,int Lot),decimal>();
        var totals=new Dictionary<int,decimal>();
        var result=new List<CustomerReturnLotAllocation>();
        foreach(var input in inputs)
        {
            if(input is null||!byLine.TryGetValue(input.ReturnDetailId,out var source))throw Invalid("SOURCE","Phân bổ không thuộc dòng trả hiện tại.");
            if(!Amount(input.Quantity)||input.Quantity==0)throw Invalid("QUANTITY","Lượng trả lô phải dương, tối đa hai chữ số thập phân.");
            if(!seen.Add((input.ReturnDetailId,input.SourcePostingId,input.LotId)))throw Invalid("DUPLICATE","Gộp phân bổ lặp của cùng dòng và lô xuất gốc.");
            var key=(input.SourcePostingId,source.ExportDetailId,input.LotId);
            if(!byOrigin.TryGetValue(key,out var origin)||origin.ExportId!=source.ExportId||origin.WarehouseId!=warehouseId||origin.ProductId!=source.ProductId)
                throw Invalid("ORIGIN","Chỉ trả đúng lô, dòng và bút toán xuất gốc của cùng kho/SKU.");
            decimal quantity=used.GetValueOrDefault(key)+input.Quantity;
            if(quantity>origin.ExportedQuantity-origin.ReturnedQuantity)throw Invalid("OVER_RETURN","Tổng trả vượt phần còn được trả của lô nguồn.");
            used[key]=quantity;totals[source.ReturnDetailId]=totals.GetValueOrDefault(source.ReturnDetailId)+input.Quantity;
            result.Add(new(source.ReturnDetailId,origin.PostingId,origin.ExportId,origin.ExportDetailId,warehouseId,source.ProductId,
                origin.LotId,source.LocationId,input.Quantity,source.Condition));
        }
        if(sources.Any(row=>totals.GetValueOrDefault(row.ReturnDetailId)!=row.Quantity))throw Invalid("TOTAL","Tổng lô phải khớp từng dòng trả, không bù giữa các dòng.");
        return Array.AsReadOnly(result.OrderBy(row=>row.ReturnDetailId).ThenBy(row=>row.SourcePostingId).ThenBy(row=>row.LotId).ToArray());
    }
    private static bool Amount(decimal value)=>DocumentRules.IsAmount(value);
    private static CustomerReturnLotValidationException Invalid(string code,string message)=>new(code,message);
}
