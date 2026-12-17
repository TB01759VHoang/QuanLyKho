using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static class LotExportPlanner
{
    public static LotExportPlan Plan(WarehouseLotPolicy policy,DateTimeOffset now,
        IReadOnlyList<LotExportSource> sources,IReadOnlyList<LotExportCandidate> balances,
        IReadOnlyDictionary<int,bool> expiryRequired,IReadOnlyDictionary<int,decimal> protectedHeld)
    {
        ArgumentNullException.ThrowIfNull(sources);ArgumentNullException.ThrowIfNull(balances);
        ArgumentNullException.ThrowIfNull(expiryRequired);ArgumentNullException.ThrowIfNull(protectedHeld);
        var day=WarehouseLotClock.LocalDate(now,policy);
        if(balances.Any(row=>row is null || row.Lot is null)) throw new ArgumentException("Ảnh chụp số dư lô không hợp lệ.",nameof(balances));
        if(sources.Count is <1 or >50 || sources.Any(row=>row is null || row.ExportDetailId<=0
            || row.WarehouseId!=policy.WarehouseId || row.LocationId<=0 || row.ProductId<=0
            || !DocumentRules.IsAmount(row.BaseQuantity) || row.BaseQuantity==0)
            || sources.Select(row=>row.ExportDetailId).Distinct().Count()!=sources.Count)
            throw new ArgumentException("Dòng xuất phải hợp lệ, không trùng và thuộc đúng kho.",nameof(sources));
        var allPicks=new List<LotPick>();
        var versions=new Dictionary<(int Product,int Lot,int Location),string>();
        foreach(var product in sources.GroupBy(row=>row.ProductId).OrderBy(row=>row.Key))
        {
            if(!expiryRequired.TryGetValue(product.Key,out bool required) || !protectedHeld.TryGetValue(product.Key,out decimal held)
                || held<0 || held>99999999999999999999999999.99m || decimal.Round(held,2)!=held)
                throw new ArgumentException("Cần chính sách SKU và số giữ còn phải bảo vệ do máy chủ nạp.");
            var scoped=balances.Where(row=>row is not null && row.Lot is not null
                && row.Lot.WarehouseId==policy.WarehouseId && row.Lot.ProductId==product.Key).ToArray();
            if(scoped.Any(row=>row.BalanceVersion is null || row.BalanceVersion.Length!=16 || !row.BalanceVersion.All(Uri.IsHexDigit)))
                throw new ArgumentException("Thiếu rowversion của số dư lô.",nameof(balances));
            foreach(var row in scoped)
                if(!versions.TryAdd((product.Key,row.Lot.LotId,row.Lot.LocationId),row.BalanceVersion.ToUpperInvariant()))
                    throw new ArgumentException("Số dư lô/ô bị trùng.",nameof(balances));
            var remaining=scoped.Select(row=>row.Lot with {IsActive=row.Lot.IsActive && (!row.IsOpeningCohort || policy.OpeningCohortFifoAllowed)}).ToArray();
            decimal requested=product.Sum(row=>row.BaseQuantity);
            var first=LotAllocator.Plan(remaining,policy.WarehouseId,product.Key,Math.Min(requested,9999999999999999.99m),day,required,0,policy.ExpiryDayInclusive);
            if(requested>first.Eligible-held) throw new InvalidOperationException("Không đủ tồn lô sau phần giữ cần bảo vệ.");
            // A document may have several decimal(18,2) lines for the same SKU. Chunk
            // the aggregate while each lot balance/pick retains its native precision.
            while(requested>0)
            {
                decimal take=Math.Min(requested,9999999999999999.99m);
                var picks=LotAllocator.Plan(remaining,policy.WarehouseId,product.Key,take,day,required,0,policy.ExpiryDayInclusive).Picks;
                allPicks.AddRange(picks);
                foreach(var pick in picks)
                {
                    int index=Array.FindIndex(remaining,row=>row.LotId==pick.LotId && row.LocationId==pick.LocationId);
                    remaining[index]=remaining[index] with {Available=remaining[index].Available-pick.Quantity};
                }
                requested-=take;
            }
        }
        var grouped=allPicks.GroupBy(row=>(row.WarehouseId,row.LocationId,row.ProductId,row.LotId))
            .Select(group=>new LotPick(group.Key.LotId,group.Key.WarehouseId,group.Key.LocationId,group.Key.ProductId,group.Sum(row=>row.Quantity))).ToArray();
        var expected=sources.GroupBy(row=>(row.ProductId,row.LocationId)).ToDictionary(group=>group.Key,group=>group.Sum(row=>row.BaseQuantity));
        var proposed=grouped.GroupBy(row=>(row.ProductId,row.LocationId)).ToDictionary(group=>group.Key,group=>group.Sum(row=>row.Quantity));
        if(expected.Count!=proposed.Count || expected.Any(row=>!proposed.TryGetValue(row.Key,out decimal quantity)||quantity!=row.Value))
            return new(day,true,Array.AsReadOnly(grouped),Array.Empty<LotExportAllocation>());
        var allocations=new List<LotExportAllocation>();
        foreach(var location in sources.GroupBy(row=>(row.ProductId,row.LocationId)).OrderBy(group=>group.Key.ProductId).ThenBy(group=>group.Key.LocationId))
        {
            var picks=new Queue<LotPick>(grouped.Where(row=>row.ProductId==location.Key.ProductId && row.LocationId==location.Key.LocationId));
            LotPick current=picks.Dequeue();decimal available=current.Quantity;
            foreach(var source in location.OrderBy(row=>row.ExportDetailId))
            {
                decimal left=source.BaseQuantity;
                while(left>0)
                {
                    if(available==0){current=picks.Dequeue();available=current.Quantity;}
                    decimal take=Math.Min(left,available);
                    allocations.Add(new(source.ExportDetailId,policy.WarehouseId,source.LocationId,source.ProductId,current.LotId,take,
                        versions[(source.ProductId,current.LotId,source.LocationId)]));
                    available-=take;left-=take;
                }
            }
        }
        return new(day,false,Array.AsReadOnly(grouped),allocations.AsReadOnly());
    }
}
