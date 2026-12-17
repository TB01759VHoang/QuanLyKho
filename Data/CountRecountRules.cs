using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static class CountRecountRules
{
    public static HashSet<int> Required(IEnumerable<StockCheckDetail> lines, IEnumerable<int> recorded,
        IReadOnlySet<int> affectedProducts)
    {
        var result = recorded.ToHashSet();
        foreach (var line in lines)
        {
            if (line.ActualQuantity is not decimal actual) continue;
            decimal variance = Math.Abs(actual-line.SystemQuantity);
            if (variance>=2 || variance>0 && line.SystemQuantity>0 && variance>=line.SystemQuantity*0.02m
                || actual<line.SystemQuantity && affectedProducts.Contains(line.ProductId))
                result.Add(line.StockCheckDetailId);
        }
        return result;
    }
}
