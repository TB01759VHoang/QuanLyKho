using System.Globalization;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public enum LotCountRound { First=1,Second=2 }
public sealed record LotCountQuantity(int? LotId,decimal Quantity);
public sealed record LotCountDraftResult(Guid RequestId,int Revision,bool AlreadySaved);

public static class LotCountDraftRequest
{
    public static string CaptureHash(int countId,string sourceVersion,string policyVersion,DateOnly warehouseDate)
    {
        Context(countId,sourceVersion,policyVersion,warehouseDate);
        return DraftVersion.For("COUNT_CAPTURE_V1",countId,sourceVersion.ToUpperInvariant(),policyVersion.ToUpperInvariant(),warehouseDate);
    }

    public static string RoundHash(int countId,int detailId,LotCountRound round,int expectedRevision,string sourceVersion,string policyVersion,
        DateOnly warehouseDate,IReadOnlyList<LotCountQuantity> inputs)
    {
        Context(countId,sourceVersion,policyVersion,warehouseDate);ArgumentNullException.ThrowIfNull(inputs);
        if(detailId<=0||round is not(LotCountRound.First or LotCountRound.Second)||expectedRevision<0||expectedRevision==int.MaxValue
            ||inputs.Count==0||inputs.Any(x=>x is null||(x.LotId.HasValue&&x.LotId<=0)||!DocumentRules.IsAmount(x.Quantity)
                ||(!x.LotId.HasValue&&x.Quantity!=0))||inputs.Select(x=>x.LotId).Distinct().Count()!=inputs.Count)
            throw Invalid();
        return DraftVersion.For("COUNT_ROUND_V1",countId,detailId,(int)round,expectedRevision,sourceVersion.ToUpperInvariant(),policyVersion.ToUpperInvariant(),warehouseDate,
            inputs.OrderBy(x=>x.LotId).Select(x=>new{x.LotId,Quantity=Number(x.Quantity)}).ToArray());
    }

    /// <summary>Fingerprint of server-loaded source. Excludes only the proposed capture instant; actual capture time is stored by SQL.</summary>
    public static string SourceVersion(LotCountSnapshot snapshot,DateOnly checkDate,DateTime recountPolicyUpdatedAt,IReadOnlyDictionary<int,bool> expiryRequired)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(expiryRequired);
        if(checkDate==DateOnly.MinValue||recountPolicyUpdatedAt==default||snapshot.Cells.Any(x=>!expiryRequired.ContainsKey(x.ProductId)))throw Invalid();
        return DraftVersion.For("COUNT_SOURCE_V1",snapshot.Session.StockCheckId,snapshot.Session.WarehouseId,snapshot.Session.CreatedByEmployeeId,
            snapshot.Session.EnforceRecount,checkDate,recountPolicyUpdatedAt.Ticks,
            snapshot.Cells.OrderBy(x=>x.StockCheckDetailId).Select(x=>new{x.StockCheckDetailId,x.WarehouseId,x.LocationId,x.ProductId,
                Quantity=Number(x.SystemQuantity),StockVersion=x.StockVersion.Ticks}),
            snapshot.Balances.OrderBy(x=>x.StockCheckDetailId).ThenBy(x=>x.LotId).Select(x=>new{x.StockCheckDetailId,x.LotId,x.WarehouseId,x.LocationId,x.ProductId,
                Quantity=Number(x.Quantity),Version=x.BalanceVersion.ToUpperInvariant(),x.IsVerified,x.IsUnknown,x.IsQuarantine,x.IsActive,x.ExpiryDate,
                ReceivedAtUtc=x.ReceivedAt?.UtcTicks,x.IsOpeningCohort,x.LotCode,x.ManufactureDate}),expiryRequired.OrderBy(x=>x.Key).Select(x=>new{x.Key,x.Value}));
    }

    private static string Number(decimal value)=>value.ToString("0.############################",CultureInfo.InvariantCulture);
    private static void Context(int id,string source,string policy,DateOnly day)
    {
        if(id<=0||!Hex(source,64)||!Hex(policy,16)||day==DateOnly.MinValue)throw Invalid();
    }
    private static bool Hex(string? text,int length)=>text is not null&&text.Length==length&&text.All(Uri.IsHexDigit);
    private static LotCountValidationException Invalid()=>new("REQUEST","Yêu cầu ảnh chụp hoặc đếm lô không hợp lệ.");
}
