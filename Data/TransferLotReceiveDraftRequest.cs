using System.Globalization;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record TransferLotReceiveDraftResult(Guid RequestId,int TransferId,int Revision,bool AlreadySaved);
public sealed record TransferLotReceiveDraftSeal(Guid RequestId,int TransferId,long ShipmentPostingId,int FromWarehouseId,int ToWarehouseId,
    int Revision,int ExpectedRevision,int EmployeeId,string SourceVersion,string RequestHash,string PolicyVersion,DateOnly WarehouseDate,DateTime SnapshotAtUtc,
    string? Note,int? LossAuthorizedByEmployeeId,int NativeCount,int ProductCount,int OriginCount,int NativeInputCount,int LotInputCount);
public sealed record TransferLotReceiveNativeSnapshot(int TransferDetailId,int ProductId,int FromLocationId,int ToLocationId,decimal ShippedQuantity,bool IsTracked,
    decimal PriorReceived,decimal PriorLost,decimal PriorPending,bool IsSelected,decimal Quantity,decimal LostQuantity);
public sealed record TransferLotReceiveOriginSnapshot(long ShipmentItemId,int TransferDetailId,int ProductId,int LotId,decimal ShippedQuantity,
    decimal PriorReceived,decimal PriorLost,decimal Quantity,decimal LostQuantity,string? DestinationBalanceVersion);

/// <summary>Intent and complete stored receipt protocol. Actor/snapshots always come from the server.</summary>
public static class TransferLotReceiveDraftRequest
{
    public static string Hash(int transfer,int revision,string source,string policy,DateOnly day,
        IReadOnlyList<TransferLotNativeReceiveInput> native,IReadOnlyList<TransferLotReceiveInput> lots,string? note)
    {
        ArgumentNullException.ThrowIfNull(native);ArgumentNullException.ThrowIfNull(lots);
        if(transfer<=0||revision<0||revision==int.MaxValue||!Hex(source,64)||!Hex(policy,16)||day==DateOnly.MinValue||note?.Length>250
            ||native.Count is <1 or >50||lots.Count>500||native.Any(x=>x is null||x.TransferDetailId<=0||!Pair(x.Quantity,x.LostQuantity))
            ||lots.Any(x=>x is null||x.ShipmentItemId<=0||!Pair(x.Quantity,x.LostQuantity))
            ||native.Select(x=>x.TransferDetailId).Distinct().Count()!=native.Count||lots.Select(x=>x.ShipmentItemId).Distinct().Count()!=lots.Count)
            throw Invalid("REQUEST","Yêu cầu nhận lô, phiên bản hoặc số lượng cơ sở không hợp lệ.");
        return DraftVersion.For("TRANSFER_LOT_RECEIVE_DRAFT_V1",transfer,revision,source.ToUpperInvariant(),policy.ToUpperInvariant(),day,Note(note),
            native.OrderBy(x=>x.TransferDetailId).Select(x=>new{x.TransferDetailId,Quantity=Amount(x.Quantity),Lost=Amount(x.LostQuantity)}).ToArray(),
            lots.OrderBy(x=>x.ShipmentItemId).Select(x=>new{x.ShipmentItemId,Quantity=Amount(x.Quantity),Lost=Amount(x.LostQuantity)}).ToArray());
    }
    public static string SealHash(TransferLotReceiveDraftSeal h,IReadOnlyList<TransferLotReceiveNativeSnapshot> native,
        IReadOnlyList<TransferLotDraftProductSnapshot> products,IReadOnlyList<TransferLotReceiveOriginSnapshot> origins)
    {
        ArgumentNullException.ThrowIfNull(h);ArgumentNullException.ThrowIfNull(native);ArgumentNullException.ThrowIfNull(products);ArgumentNullException.ThrowIfNull(origins);
        return DraftVersion.For("TRANSFER_LOT_RECEIVE_FROZEN_V1",h.RequestId,h.TransferId,h.ShipmentPostingId,h.FromWarehouseId,h.ToWarehouseId,h.Revision,h.ExpectedRevision,h.EmployeeId,
            h.SourceVersion.ToUpperInvariant(),h.RequestHash.ToUpperInvariant(),h.PolicyVersion.ToUpperInvariant(),h.WarehouseDate,
            DateTime.SpecifyKind(h.SnapshotAtUtc,DateTimeKind.Utc).ToString("O",CultureInfo.InvariantCulture),h.Note,h.LossAuthorizedByEmployeeId,
            h.NativeCount,h.ProductCount,h.OriginCount,h.NativeInputCount,h.LotInputCount,
            native.OrderBy(x=>x.TransferDetailId).Select(x=>new{x.TransferDetailId,x.ProductId,x.FromLocationId,x.ToLocationId,Shipped=Amount(x.ShippedQuantity),x.IsTracked,
                Received=Amount(x.PriorReceived),Lost=Amount(x.PriorLost),Pending=Amount(x.PriorPending),x.IsSelected,Input=Amount(x.Quantity),InputLost=Amount(x.LostQuantity)}).ToArray(),
            products.OrderBy(x=>x.ProductId).ToArray(),
            origins.OrderBy(x=>x.ShipmentItemId).Select(x=>new{x.ShipmentItemId,x.TransferDetailId,x.ProductId,x.LotId,Shipped=Amount(x.ShippedQuantity),
                Received=Amount(x.PriorReceived),Lost=Amount(x.PriorLost),Input=Amount(x.Quantity),InputLost=Amount(x.LostQuantity),Version=x.DestinationBalanceVersion?.ToUpperInvariant()}).ToArray());
    }
    public static void Verify(TransferLotReceiveDraftSeal h,IReadOnlyList<TransferLotReceiveNativeSnapshot> native,
        IReadOnlyList<TransferLotDraftProductSnapshot> products,IReadOnlyList<TransferLotReceiveOriginSnapshot> origins,string frozenHash)
    {
        ArgumentNullException.ThrowIfNull(h);ArgumentNullException.ThrowIfNull(native);ArgumentNullException.ThrowIfNull(products);ArgumentNullException.ThrowIfNull(origins);
        bool bad=h.RequestId==Guid.Empty||h.TransferId<=0||h.ShipmentPostingId<=0||h.FromWarehouseId<=0||h.ToWarehouseId<=0||h.FromWarehouseId==h.ToWarehouseId
            ||h.EmployeeId<=0||h.ExpectedRevision<0||h.ExpectedRevision==int.MaxValue||h.Revision!=h.ExpectedRevision+1
            ||!Hex(h.SourceVersion,64)||!Hex(h.RequestHash,64)||!Hex(h.PolicyVersion,16)||!Hex(frozenHash,64)||h.WarehouseDate==DateOnly.MinValue
            ||h.Note!=Note(h.Note)||h.Note?.Length>250||h.NativeCount is <1 or >50||h.ProductCount is <1 or >50||h.OriginCount is <1 or >500
            ||native.Count!=h.NativeCount||products.Count!=h.ProductCount||origins.Count!=h.OriginCount
            ||h.NativeInputCount is <1 or >50||h.LotInputCount is <0 or >500
            ||native.Any(x=>x is null)||products.Any(x=>x is null)||origins.Any(x=>x is null);
        if(bad)throw Invalid("AUDIT","Receipt nháp nhận thiếu header hoặc không đủ phạm vi đã đóng băng.");
        var byLine=native.ToDictionaryChecked(x=>x.TransferDetailId);var byProduct=products.ToDictionaryChecked(x=>x.ProductId);
        if(byLine is null||byProduct is null||origins.Select(x=>x.ShipmentItemId).Distinct().Count()!=origins.Count
            ||origins.Select(x=>(x.TransferDetailId,x.LotId)).Distinct().Count()!=origins.Count
            ||!native.Where(x=>x.IsTracked).Select(x=>x.ProductId).Distinct().Order().SequenceEqual(products.Select(x=>x.ProductId).Order())
            ||native.Count(x=>x.IsSelected)!=h.NativeInputCount||origins.Count(x=>x.Quantity+x.LostQuantity>0)!=h.LotInputCount)
            throw Invalid("AUDIT","Receipt nháp nhận có khóa trùng hoặc không đủ dòng/SKU/lô nguồn.");
        foreach(var line in native)
        {
            var source=origins.Where(x=>x.TransferDetailId==line.TransferDetailId).ToArray();
            if(line.TransferDetailId<=0||line.ProductId<=0||line.FromLocationId<=0||line.ToLocationId<=0||line.FromLocationId==line.ToLocationId
                ||!DocumentRules.IsAmount(line.ShippedQuantity)||line.ShippedQuantity<=0||!DocumentRules.IsAmount(line.PriorReceived)||!DocumentRules.IsAmount(line.PriorLost)
                ||!DocumentRules.IsAmount(line.PriorPending)||line.PriorReceived+line.PriorLost+line.PriorPending!=line.ShippedQuantity
                ||(line.IsSelected?!Pair(line.Quantity,line.LostQuantity):line.Quantity!=0||line.LostQuantity!=0)||line.Quantity+line.LostQuantity>line.PriorPending
                ||(line.IsTracked?(source.Sum(x=>x.ShippedQuantity)!=line.ShippedQuantity||source.Sum(x=>x.PriorReceived)!=line.PriorReceived||source.Sum(x=>x.PriorLost)!=line.PriorLost
                    ||source.Sum(x=>x.Quantity)!=line.Quantity||source.Sum(x=>x.LostQuantity)!=line.LostQuantity):source.Length!=0))
                throw Invalid("AUDIT","Tiến độ trước nhận hoặc hai lượng nhận/mất không khớp riêng từng dòng native.");
        }
        foreach(var item in origins)
            if(item.ShipmentItemId<=0||!byLine.TryGetValue(item.TransferDetailId,out var line)||!line.IsTracked||line.ProductId!=item.ProductId||item.LotId<=0
                ||!DocumentRules.IsAmount(item.ShippedQuantity)||item.ShippedQuantity<=0||!DocumentRules.IsAmount(item.PriorReceived)||!DocumentRules.IsAmount(item.PriorLost)
                ||item.PriorReceived+item.PriorLost>item.ShippedQuantity||!DocumentRules.IsAmount(item.Quantity)||!DocumentRules.IsAmount(item.LostQuantity)
                ||item.Quantity+item.LostQuantity>item.ShippedQuantity-item.PriorReceived-item.PriorLost
                ||(item.DestinationBalanceVersion is not null&&(!Hex(item.DestinationBalanceVersion,16)||item.Quantity==0)))
                throw Invalid("AUDIT","Nhận/mất vượt chính item lô nguồn hoặc sai phiên bản ô đích.");
        bool loss=native.Any(x=>x.LostQuantity>0),discrepancy=loss||native.Any(x=>x.PriorPending>x.Quantity);
        if((loss?h.LossAuthorizedByEmployeeId!=h.EmployeeId:h.LossAuthorizedByEmployeeId is not null)||discrepancy&&string.IsNullOrWhiteSpace(h.Note))
            throw Invalid("AUDIT","Receipt nháp thiếu ghi chú ngoại lệ hoặc chứng thực quyền xác nhận mất.");
        var nativeInput=native.Where(x=>x.IsSelected).Select(x=>new TransferLotNativeReceiveInput(x.TransferDetailId,x.Quantity,x.LostQuantity)).ToArray();
        var lotInput=origins.Where(x=>x.Quantity+x.LostQuantity>0).Select(x=>new TransferLotReceiveInput(x.ShipmentItemId,x.Quantity,x.LostQuantity)).ToArray();
        if(Hash(h.TransferId,h.ExpectedRevision,h.SourceVersion,h.PolicyVersion,h.WarehouseDate,nativeInput,lotInput,h.Note)!=h.RequestHash.ToUpperInvariant()
            ||SealHash(h,native,products,origins)!=frozenHash.ToUpperInvariant())throw Invalid("AUDIT","Intent hoặc toàn bộ payload nháp nhận đã đổi; dừng để đối soát trước replay.");
    }
    public static string? Note(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();
    private static bool Pair(decimal quantity,decimal lost)=>DocumentRules.IsAmount(quantity)&&DocumentRules.IsAmount(lost)&&quantity+lost>0&&quantity<=9999999999999999.99m-lost;
    private static bool Hex(string? value,int size)=>value is not null&&value.Length==size&&value.All(Uri.IsHexDigit);
    private static string Amount(decimal value)=>value.ToString("0.############################",CultureInfo.InvariantCulture);
    private static TransferLotValidationException Invalid(string code,string message)=>new(code,message);
    private static Dictionary<TKey,T>? ToDictionaryChecked<T,TKey>(this IEnumerable<T> rows,Func<T,TKey> key) where TKey:notnull
    {
        var result=new Dictionary<TKey,T>();foreach(var row in rows)if(!result.TryAdd(key(row),row))return null;return result;
    }
}
