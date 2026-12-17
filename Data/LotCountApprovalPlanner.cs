using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static class LotCountApprovalPlanner
{
    public static LotCountApprovalPlan Plan(LotCountPlan lots,IReadOnlyList<LotCountFirst> first,IReadOnlyList<LotCountSecond> second,
        IReadOnlyList<LotCountNativeState> native,IReadOnlyList<LotCountNativeRecount> recounts,IReadOnlyList<LotCountNativeGap> gaps,
        int creator,int reviewer,DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(lots);ArgumentNullException.ThrowIfNull(first);ArgumentNullException.ThrowIfNull(second);
        ArgumentNullException.ThrowIfNull(native);ArgumentNullException.ThrowIfNull(recounts);ArgumentNullException.ThrowIfNull(gaps);
        if(creator<=0||reviewer<=0||lots.ReviewedByEmployeeId!=reviewer||reviewer==creator
            ||first.Any(x=>x is null||x.EmployeeId==reviewer)||second.Any(x=>x is null||x.EmployeeId==reviewer))
            Fail("INDEPENDENT_REVIEW","Người duyệt phải độc lập với người lập và mọi người đếm.");
        if(native.Count==0||native.Any(x=>x is null||x.StockCheckDetailId<=0||x.WarehouseId!=lots.WarehouseId||x.LocationId<=0||x.ProductId<=0
                ||!DocumentRules.IsAmount(x.SystemQuantity))||native.Select(x=>x.StockCheckDetailId).Distinct().Count()!=native.Count
            ||native.Select(x=>(x.ProductId,x.LocationId)).Distinct().Count()!=native.Count)
            Fail("NATIVE_SOURCE","Tập dòng kiểm kê gốc thiếu, trùng hoặc sai kho/SKU.");
        var tracked=native.Where(x=>x.IsTracked).ToDictionary(x=>x.StockCheckDetailId);
        if(tracked.Count!=lots.Cells.Count||lots.Cells.Select(x=>x.StockCheckDetailId).Distinct().Count()!=tracked.Count
            ||lots.Cells.Any(x=>!tracked.TryGetValue(x.StockCheckDetailId,out var row)||x.WarehouseId!=row.WarehouseId||x.LocationId!=row.LocationId
                ||x.ProductId!=row.ProductId||x.SystemQuantity!=row.SystemQuantity))
            Fail("NATIVE_SOURCE","Dòng gốc không khớp đủ phạm vi theo lô đã được kiểm lại.");
        if(first.Any(x=>!tracked.ContainsKey(x.StockCheckDetailId)||!DocumentRules.IsAmount(x.Quantity)||x.RecordedAt==DateTimeOffset.MinValue||x.RecordedAt>now)
            ||second.Any(x=>!tracked.ContainsKey(x.StockCheckDetailId)||!DocumentRules.IsAmount(x.Quantity))
            ||first.Select(x=>(x.StockCheckDetailId,x.LotId)).Distinct().Count()!=first.Count
            ||second.Select(x=>(x.StockCheckDetailId,x.LotId)).Distinct().Count()!=second.Count)
            Fail("AUDIT","Nguồn hai lượt đếm theo lô không hợp lệ.");
        foreach(var row in native)
            if(!row.SnapshotStockVersion.HasValue||row.SnapshotStockVersion==default(DateTime)||!row.CurrentStockVersion.HasValue
                ||row.SnapshotStockVersion!=row.CurrentStockVersion||row.CurrentQuantity!=row.SystemQuantity)
                Fail("STALE_NATIVE","Tồn native đã đổi hoặc thiếu phiên bản cũ; cần phiên kiểm kê mới.");
        var untracked=native.Where(x=>!x.IsTracked).ToDictionary(x=>x.StockCheckDetailId);
        if(recounts.Any(x=>x is null||!untracked.ContainsKey(x.StockCheckDetailId)||!DocumentRules.IsAmount(x.FirstQuantity)||!DocumentRules.IsAmount(x.Quantity)
                ||x.EmployeeId<=0||x.RecordedAt>now.UtcDateTime)||recounts.Select(x=>x.StockCheckDetailId).Distinct().Count()!=recounts.Count)
            Fail("NATIVE_RECOUNT","Biên bản đếm lại gốc bị trùng, sai phạm vi hoặc cần xử lý dữ liệu cũ.");
        var untrackedProducts=untracked.Values.Select(x=>x.ProductId).ToHashSet();
        if(gaps.Any(x=>x is null||!untrackedProducts.Contains(x.ProductId)||!SignedAmount(x.AfterFirstCount)||!SignedAmount(x.AfterRecount))
            ||gaps.Select(x=>x.ProductId).Distinct().Count()!=gaps.Count)
            Fail("NATIVE_HOLD","Nguồn đối soát giữ hàng native không hợp lệ.");
        if(gaps.Any(x=>x.AfterRecount<0))Fail("HELD_SHORTAGE","Số đếm sau cùng của SKU không theo lô vẫn thiếu lượng giữ.");
        var endangered=gaps.Where(x=>x.AfterFirstCount<0).Select(x=>x.ProductId).ToHashSet();
        var result=new List<LotCountApprovedCell>();
        foreach(var row in native.OrderBy(x=>x.StockCheckDetailId))
        {
            if(row.IsTracked)
            {
                if(row.ActualQuantity.HasValue||row.CountedByEmployeeId.HasValue||row.CountedAt.HasValue)
                    Fail("LEGACY","Dòng theo lô đã được đếm theo tổng; không được ghi đè biên bản cũ.");
                var one=first.Where(x=>x.StockCheckDetailId==row.StockCheckDetailId).ToArray();
                var two=second.Where(x=>x.StockCheckDetailId==row.StockCheckDetailId).ToArray();
                if(one.Length==0||two.Length!=one.Length||one.Select(x=>x.EmployeeId).Distinct().Count()!=1||one.Select(x=>x.RecordedAt).Distinct().Count()!=1
                    ||two.Select(x=>x.EmployeeId).Distinct().Count()!=1||two.Select(x=>x.RecordedAt).Distinct().Count()!=1
                    ||one[0].EmployeeId<=0||two[0].EmployeeId<=0||one[0].EmployeeId==two[0].EmployeeId
                    ||two[0].RecordedAt<one[0].RecordedAt||two[0].RecordedAt>now)
                    Fail("AUDIT","Cần hai lượt đếm ô đầy đủ với actor/thời điểm thống nhất và độc lập.");
                var cell=lots.Cells.Single(x=>x.StockCheckDetailId==row.StockCheckDetailId);
                if(one.Sum(x=>x.Quantity)!=cell.FirstQuantity||two.Sum(x=>x.Quantity)!=cell.SecondQuantity)
                    Fail("AUDIT","Tổng hai lượt theo lô không khớp đề xuất đã kiểm lại.");
                result.Add(new(row.StockCheckDetailId,row.WarehouseId,row.LocationId,row.ProductId,true,row.SystemQuantity,cell.FirstQuantity,cell.SecondQuantity,
                    one[0].EmployeeId,one[0].RecordedAt.UtcDateTime,two[0].EmployeeId,two[0].RecordedAt.UtcDateTime,row.SnapshotStockVersion!.Value));
            }
            else
            {
                if(row.ActualQuantity is not decimal actual||!DocumentRules.IsAmount(actual)||row.CountedByEmployeeId is not int employee||employee<=0
                    ||row.CountedAt is not DateTime at||at==default||at>now.UtcDateTime)
                    Fail("NATIVE_FIRST","Dòng không theo lô cần số đếm và audit lần đầu đầy đủ; không suy diễn dữ liệu cũ.");
                actual=row.ActualQuantity!.Value;employee=row.CountedByEmployeeId!.Value;at=row.CountedAt!.Value;
                var recount=recounts.SingleOrDefault(x=>x.StockCheckDetailId==row.StockCheckDetailId);
                decimal variance=Math.Abs(actual-row.SystemQuantity);
                bool required=recount is not null||variance>=2||(variance>0&&row.SystemQuantity>0&&variance>=row.SystemQuantity*.02m)
                    ||(actual<row.SystemQuantity&&endangered.Contains(row.ProductId));
                if(required&&recount is null)Fail("NATIVE_RECOUNT_REQUIRED","Chênh lệch gốc cần đếm lại theo chính sách đang dùng.");
                if(recount is not null&&(recount.FirstQuantity!=actual||recount.EmployeeId==employee||recount.RecordedAt<at))
                    Fail("NATIVE_RECOUNT","Biên bản đếm lại gốc không còn khớp số đầu hoặc không độc lập.");
                if(employee==reviewer||recount?.EmployeeId==reviewer)Fail("INDEPENDENT_REVIEW","Người duyệt không được là người đếm SKU không theo lô.");
                result.Add(new(row.StockCheckDetailId,row.WarehouseId,row.LocationId,row.ProductId,false,row.SystemQuantity,actual,recount?.Quantity??actual,
                    employee,at,recount?.EmployeeId,recount?.RecordedAt,row.SnapshotStockVersion!.Value));
            }
        }
        return new(lots.StockCheckId,lots.WarehouseId,reviewer,lots.WarehouseDate,lots,result.AsReadOnly());
    }
    private static bool SignedAmount(decimal value)=>value>=-99999999999999999999999999.99m&&value<=99999999999999999999999999.99m&&decimal.Round(value,2)==value;
    private static void Fail(string code,string message)=>throw new LotCountValidationException(code,message);
}
