using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static partial class TransferLotPlanner
{
    public static TransferLotMovePlan PlanMove(TransferLotDocument document,WarehouseLotPolicy policy,DateTimeOffset now,
        IReadOnlyList<TransferLotLine> lines,IReadOnlyList<TransferLotLocation> locations,IReadOnlyList<TransferLotBalance> balances,
        IReadOnlyList<TransferLotMoveInput> inputs,IReadOnlyDictionary<int,bool> expiryRequired,IReadOnlyDictionary<int,decimal> protectedHeld)
    {
        ArgumentNullException.ThrowIfNull(balances);ArgumentNullException.ThrowIfNull(inputs);
        ArgumentNullException.ThrowIfNull(expiryRequired);ArgumentNullException.ThrowIfNull(protectedHeld);
        var context=Context(document,lines,locations,"APPROVED",false);DateOnly day=Day(policy,now,document.FromWarehouseId);
        foreach(var line in lines)
        {
            var from=context.Locations[line.FromLocationId];var to=context.Locations[line.ToLocationId];
            if(!document.FromWarehouseActive||!document.ToWarehouseActive||!line.ProductActive||!from.IsActive||!to.IsActive||from.IsQuarantine&&!to.IsQuarantine)
                throw Invalid("LOCATION","Chuyển vị trí cần SKU/kho/ô hoạt động; không được đưa hàng từ cách ly sang ô thường qua luồng chuyển.");
        }
        var tracked=lines.Where(x=>x.IsTracked).ToArray();var products=tracked.Select(x=>x.ProductId).ToHashSet();
        var physical=Balances(balances,document.FromWarehouseId,products,context.Locations);
        foreach(int product in products)
            if(!expiryRequired.ContainsKey(product)||!protectedHeld.TryGetValue(product,out decimal held)||!Aggregate(held))
                throw Invalid("POLICY","Máy chủ phải nạp đủ chính sách SKU và lượng giữ toàn kho trước khi chuyển vị trí.");
        if(inputs.Count>500||tracked.Length>0&&inputs.Count==0)throw Invalid("QUANTITY","Cần phân bổ đầy đủ các dòng theo lô, tối đa 500 phân bổ.");
        var seen=new HashSet<(int Detail,int Lot)>();var lineTotals=new Dictionary<int,decimal>();
        var outgoing=new Dictionary<(int Product,int Location,int Lot),decimal>();var incoming=new Dictionary<(int Product,int Location,int Lot),decimal>();
        var allocations=new List<TransferLotMoveAllocation>();
        foreach(var input in inputs)
        {
            if(input is null||!context.Lines.TryGetValue(input.TransferDetailId,out var line)||!line.IsTracked||!Positive(input.Quantity)
                ||!seen.Add((input.TransferDetailId,input.LotId)))throw Invalid("LOT_INPUT","Phân bổ chuyển vị trí phải thuộc dòng theo lô, có lượng dương và không trùng.");
            var key=(line.ProductId,line.FromLocationId,input.LotId);
            if(!physical.TryGetValue(key,out var balance)||!balance.IsActive)throw Invalid("BALANCE","Cần đúng lô đang tồn ở ô nguồn hoạt động.");
            if(!Version(input.ExpectedBalanceVersion)||!string.Equals(input.ExpectedBalanceVersion,balance.BalanceVersion,StringComparison.OrdinalIgnoreCase))
                throw Invalid("STALE_BALANCE","Phiên bản lô nguồn đã đổi; tải lại trước khi chuyển vị trí.");
            decimal used=outgoing.GetValueOrDefault(key)+input.Quantity;
            // Native posting checks gross outflow before applying any inflow; do not finance a source with a planned incoming move.
            if(used>balance.Quantity)throw Invalid("INSUFFICIENT_BALANCE","Tổng chuyển vượt số dư lô ban đầu của ô nguồn, kể cả khi có dòng chuyển vào cùng phiếu.");
            outgoing[key]=used;var target=(line.ProductId,line.ToLocationId,input.LotId);
            incoming[target]=incoming.GetValueOrDefault(target)+input.Quantity;
            lineTotals[line.TransferDetailId]=lineTotals.GetValueOrDefault(line.TransferDetailId)+input.Quantity;
            allocations.Add(new(document.TransferId,line.TransferDetailId,line.FromWarehouseId,line.FromLocationId,line.ToLocationId,
                balance.Lot,input.Quantity,balance.BalanceVersion.ToUpperInvariant()));
        }
        if(tracked.Any(x=>lineTotals.GetValueOrDefault(x.TransferDetailId)!=x.Quantity))
            throw Invalid("TOTAL","Tổng phân bổ lô phải khớp riêng từng dòng chuyển vị trí native.");
        var deltas=new List<TransferLotMoveDelta>();
        foreach(var key in outgoing.Keys.Union(incoming.Keys).OrderBy(x=>x.Product).ThenBy(x=>x.Location).ThenBy(x=>x.Lot))
        {
            physical.TryGetValue(key,out var balance);decimal after=(balance?.Quantity??0)-outgoing.GetValueOrDefault(key)+incoming.GetValueOrDefault(key);
            if(!DocumentRules.IsAmount(after))throw Invalid("DESTINATION_CAPACITY","Số dư lô sau chuyển phải không âm và nằm trong miền decimal(18,2).");
            deltas.Add(new(document.FromWarehouseId,key.Location,key.Product,key.Lot,outgoing.GetValueOrDefault(key),incoming.GetValueOrDefault(key),after,balance?.BalanceVersion.ToUpperInvariant()));
        }
        foreach(var cell in deltas.GroupBy(x=>(x.ProductId,x.LocationId)))
        {
            decimal before=Bounded(physical.Values.Where(x=>x.Lot.ProductId==cell.Key.ProductId&&x.LocationId==cell.Key.LocationId).Select(x=>x.Quantity),RowMax,"DESTINATION_CAPACITY");
            decimal after=before-cell.Sum(x=>x.OutQuantity)+cell.Sum(x=>x.InQuantity);
            if(!DocumentRules.IsAmount(after))throw Invalid("DESTINATION_CAPACITY","Tổng tồn ô sau chuyển vượt miền native dù từng lô riêng còn hợp lệ.");
        }
        bool Eligible(TransferLotBalance balance)=>balance.IsActive&&balance.Lot.IsVerified&&context.Locations[balance.LocationId].IsActive
            &&!context.Locations[balance.LocationId].IsQuarantine&&balance.ReceivedAt is DateTimeOffset age&&age<=now
            &&(!balance.IsOpeningCohort||policy.OpeningCohortFifoAllowed)
            &&(balance.Lot.ManufactureDate is null||balance.Lot.ManufactureDate<=day)
            &&WarehouseLotClock.IsEligible(balance.Lot.ExpiryDate,day,expiryRequired[balance.Lot.ProductId],policy.ExpiryDayInclusive);
        var impacts=new List<TransferLotMoveHoldImpact>();
        foreach(int product in products.Order())
        {
            decimal before=Bounded(physical.Values.Where(x=>x.Lot.ProductId==product&&Eligible(x)).Select(x=>x.Quantity),AggregateMax,"BALANCE_SNAPSHOT"),removed=0;
            foreach(var allocation in allocations.Where(x=>x.Lot.ProductId==product))
            {
                var balance=physical[(product,allocation.FromLocationId,allocation.Lot.LotId)];
                if(Eligible(balance)&&context.Locations[allocation.ToLocationId].IsQuarantine)removed+=allocation.Quantity;
            }
            decimal after=before-removed;
            if(removed>0&&after<protectedHeld[product])throw Invalid("HOLDS","Chuyển vào cách ly sẽ làm thiếu hàng đủ điều kiện đang giữ cho đơn bán.");
            impacts.Add(new(product,before,after,protectedHeld[product]));
        }
        return new(day,Array.AsReadOnly(allocations.OrderBy(x=>x.TransferDetailId).ThenBy(x=>x.Lot.LotId).ToArray()),deltas.AsReadOnly(),impacts.AsReadOnly());
    }
}
