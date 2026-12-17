using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class LotCountValidationException(string code,string message):InvalidOperationException(message)
{
    public string Code { get; }=code;
}

public static class LotCountPlanner
{
    private const decimal AggregateMax=99999999999999999999999999.99m;

    public static LotCountSnapshot Capture(LotCountSession session,IReadOnlyList<LotCountCell> cells,
        IReadOnlyList<LotCountBalance> balances)
    {
        ArgumentNullException.ThrowIfNull(session);ArgumentNullException.ThrowIfNull(cells);ArgumentNullException.ThrowIfNull(balances);
        if(session.StockCheckId<=0||session.WarehouseId<=0||session.CreatedByEmployeeId<=0||session.CapturedAt==DateTimeOffset.MinValue
            ||!session.EnforceRecount)
            Fail("SESSION","Kiểm kê lô cần phiên hợp lệ và chính sách hai lần đếm.");
        ValidateStock(session.WarehouseId,cells,balances);
        return new(session,cells.OrderBy(x=>x.StockCheckDetailId).ToArray(),balances.OrderBy(x=>x.StockCheckDetailId).ThenBy(x=>x.LotId)
            .Select(x=>x with{BalanceVersion=x.BalanceVersion.ToUpperInvariant()}).ToArray());
    }

    public static LotCountPlan Review(LotCountSnapshot snapshot,IReadOnlyList<LotCountCell> currentCells,
        IReadOnlyList<LotCountBalance> currentBalances,IReadOnlyList<LotCountFirst> firstCounts,
        IReadOnlyList<LotCountSecond> secondCounts,int reviewer,WarehouseLotPolicy policy,DateTimeOffset now,
        IReadOnlyDictionary<int,bool> expiryRequired,IReadOnlyDictionary<int,decimal> protectedHeld)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(currentCells);ArgumentNullException.ThrowIfNull(currentBalances);
        ArgumentNullException.ThrowIfNull(firstCounts);ArgumentNullException.ThrowIfNull(secondCounts);
        ArgumentNullException.ThrowIfNull(expiryRequired);ArgumentNullException.ThrowIfNull(protectedHeld);ArgumentNullException.ThrowIfNull(policy);
        var session=snapshot.Session;
        if(reviewer<=0||policy.WarehouseId!=session.WarehouseId||now<session.CapturedAt)
            Fail("REVIEW","Người duyệt, kho hoặc thời điểm kiểm kê không hợp lệ.");
        DateOnly day=WarehouseLotClock.LocalDate(now,policy);
        EnsureCurrent(snapshot,currentCells,currentBalances);

        var balanceCells=snapshot.Balances.ToLookup(x=>x.StockCheckDetailId);
        var keys=snapshot.Balances.Select(Key).ToHashSet();
        foreach(var cell in snapshot.Cells.Where(x=>!balanceCells.Contains(x.StockCheckDetailId)))
            keys.Add((cell.StockCheckDetailId,null));
        if(firstCounts.Any(x=>x is null||!keys.Contains((x.StockCheckDetailId,x.LotId))||!DocumentRules.IsAmount(x.Quantity)
                ||(!x.LotId.HasValue&&x.Quantity!=0)||x.EmployeeId<=0||x.RecordedAt<session.CapturedAt||x.RecordedAt>now)
            ||firstCounts.Count!=keys.Count||firstCounts.Select(x=>(x.StockCheckDetailId,x.LotId)).Distinct().Count()!=keys.Count)
            Fail("FIRST_COUNT","Cần đủ đúng một số đếm lần đầu hợp lệ cho từng ô/lô, kể cả số không.");
        if(secondCounts.Any(x=>x is null||!keys.Contains((x.StockCheckDetailId,x.LotId))||!DocumentRules.IsAmount(x.Quantity)
                ||(!x.LotId.HasValue&&x.Quantity!=0)||x.EmployeeId<=0||x.RecordedAt>now)
            ||secondCounts.Count!=keys.Count||secondCounts.Select(x=>(x.StockCheckDetailId,x.LotId)).Distinct().Count()!=keys.Count)
            Fail("SECOND_COUNT","Cần đủ đúng một số đếm lần hai hợp lệ cho từng ô/lô, kể cả số không.");
        var first=firstCounts.ToDictionary(x=>(x.StockCheckDetailId,x.LotId));
        var second=secondCounts.ToDictionary(x=>(x.StockCheckDetailId,x.LotId));
        foreach(var row in secondCounts)
        {
            var original=first[(row.StockCheckDetailId,row.LotId)];
            if(row.FirstQuantity!=original.Quantity||row.FirstEmployeeId!=original.EmployeeId||row.FirstRecordedAt!=original.RecordedAt
                ||row.RecordedAt<original.RecordedAt)
                Fail("FIRST_CHANGED","Lần đếm đầu không khớp biên bản đếm lại hoặc thứ tự thời gian không hợp lệ.");
            if(row.EmployeeId==original.EmployeeId)
                Fail("SAME_COUNTER","Người đếm lại phải độc lập với người đếm lần đầu.");
        }
        // The native StockCheckDetail has one counter per cell in each round.
        var secondByCell=secondCounts.ToLookup(x=>x.StockCheckDetailId);
        foreach(var group in firstCounts.GroupBy(x=>x.StockCheckDetailId))
            if(group.Select(x=>x.EmployeeId).Distinct().Count()!=1
                ||secondByCell[group.Key].Select(x=>x.EmployeeId).Distinct().Count()!=1)
                Fail("CELL_COUNTER","Mỗi ô/SKU cần một người chịu trách nhiệm cho từng lần đếm.");
        if(reviewer==session.CreatedByEmployeeId||firstCounts.Any(x=>x.EmployeeId==reviewer)||secondCounts.Any(x=>x.EmployeeId==reviewer))
            Fail("INDEPENDENT_REVIEW","Người duyệt phải độc lập với người lập và mọi người đếm.");

        var cells=new List<LotCountCellResult>();var deltas=new List<LotCountDelta>();
        foreach(var cell in snapshot.Cells)
        {
            var rows=balanceCells[cell.StockCheckDetailId].ToArray();
            decimal firstTotal=Sum(rows.Select(x=>first[Key(x)].Quantity)),secondTotal=Sum(rows.Select(x=>second[Key(x)].Quantity));
            // Both persisted native count quantities are decimal(18,2), even when SKU aggregates are wider.
            if(!DocumentRules.IsAmount(firstTotal)||!DocumentRules.IsAmount(secondTotal))
                Fail("CELL_PRECISION","Tổng mỗi ô vượt độ chính xác số đếm của chứng từ gốc.");
            cells.Add(new(cell.StockCheckDetailId,cell.WarehouseId,cell.LocationId,cell.ProductId,cell.SystemQuantity,firstTotal,secondTotal));
            foreach(var row in rows)
                if(row.Quantity!=second[Key(row)].Quantity)
                    deltas.Add(new(row.StockCheckDetailId,row.LotId,row.WarehouseId,row.LocationId,row.ProductId,
                        row.Quantity,second[Key(row)].Quantity,row.BalanceVersion));
        }

        var impacts=new List<LotCountHoldImpact>();
        foreach(int product in snapshot.Cells.Select(x=>x.ProductId).Distinct().Order())
        {
            if(!expiryRequired.TryGetValue(product,out bool required))
                Fail("HOLD_CONTEXT","Cần chính sách SKU và toàn bộ giữ hàng hiện tại do máy chủ nạp.");
            if(!protectedHeld.TryGetValue(product,out decimal held)||!IsAggregate(held))
                Fail("HOLD_CONTEXT","Cần chính sách SKU và toàn bộ giữ hàng hiện tại do máy chủ nạp.");
            var eligible=snapshot.Balances.Where(x=>x.ProductId==product&&Eligible(x,policy,now,day,required)).ToArray();
            var impact=new LotCountHoldImpact(product,Sum(eligible.Select(x=>x.Quantity)),
                Sum(eligible.Select(x=>first[Key(x)].Quantity)),Sum(eligible.Select(x=>second[Key(x)].Quantity)),held);
            if(impact.EligibleAfterSecond<held)
                Fail("HELD_SHORTAGE","Số đếm sau cùng làm thiếu tồn lô bán được để bảo vệ giữ hàng; cần xử lý trước khi duyệt.");
            impacts.Add(impact);
        }
        return new(session.StockCheckId,session.WarehouseId,reviewer,day,cells.AsReadOnly(),deltas.AsReadOnly(),impacts.AsReadOnly());
    }

    public static void EnsureCurrent(LotCountSnapshot snapshot,IReadOnlyList<LotCountCell> currentCells,IReadOnlyList<LotCountBalance> currentBalances)
    {
        ArgumentNullException.ThrowIfNull(snapshot);ArgumentNullException.ThrowIfNull(currentCells);ArgumentNullException.ThrowIfNull(currentBalances);
        ValidateStock(snapshot.Session.WarehouseId,currentCells,currentBalances);
        if(!snapshot.Cells.SequenceEqual(currentCells.OrderBy(x=>x.StockCheckDetailId))
            ||!snapshot.Balances.SequenceEqual(currentBalances.OrderBy(x=>x.StockCheckDetailId).ThenBy(x=>x.LotId)
                .Select(x=>x with{BalanceVersion=x.BalanceVersion.ToUpperInvariant()})))
            Fail("STALE","Tồn, tập lô hoặc điều kiện lô đã thay đổi; cần lập phiên kiểm kê mới.");
    }

    private static void ValidateStock(int warehouse,IReadOnlyList<LotCountCell> cells,IReadOnlyList<LotCountBalance> balances)
    {
        if(cells.Count==0||cells.Any(x=>x is null||x.StockCheckDetailId<=0||x.WarehouseId!=warehouse||x.LocationId<=0||x.ProductId<=0
                ||!DocumentRules.IsAmount(x.SystemQuantity)||x.StockVersion==default)
            ||cells.Select(x=>x.StockCheckDetailId).Distinct().Count()!=cells.Count
            ||cells.Select(x=>(x.ProductId,x.LocationId)).Distinct().Count()!=cells.Count)
            Fail("STOCK_CONTEXT","Ảnh chụp ô/SKU thiếu, trùng hoặc không hợp lệ.");
        var byId=cells.ToDictionary(x=>x.StockCheckDetailId);
        if(balances.Any(x=>x is null||x.LotId<=0||!byId.TryGetValue(x.StockCheckDetailId,out var cell)
                ||x.WarehouseId!=warehouse||x.LocationId!=cell.LocationId||x.ProductId!=cell.ProductId||!DocumentRules.IsAmount(x.Quantity)
                ||x.BalanceVersion is null||x.BalanceVersion.Length!=16||!x.BalanceVersion.All(Uri.IsHexDigit)
                ||(x.IsUnknown&&x.IsVerified)||(x.ManufactureDate.HasValue&&x.ExpiryDate.HasValue&&x.ManufactureDate>x.ExpiryDate)
                ||(x.LotCode is not null&&(x.LotCode.Length>80||string.IsNullOrWhiteSpace(x.LotCode)
                    ||x.IsUnknown!=string.Equals(x.LotCode,"__UNVERIFIED__",StringComparison.OrdinalIgnoreCase))))||balances.Select(Key).Distinct().Count()!=balances.Count)
            Fail("LOT_CONTEXT","Ảnh chụp lô thiếu phiên bản, sai ô/SKU, trùng hoặc không hợp lệ.");
        foreach(var lot in balances.GroupBy(x=>x.LotId))
        {
            var origin=lot.First();
            if(lot.Any(x=>x.ProductId!=origin.ProductId||x.IsVerified!=origin.IsVerified||x.IsUnknown!=origin.IsUnknown
                ||x.ExpiryDate!=origin.ExpiryDate||x.ReceivedAt!=origin.ReceivedAt||x.IsOpeningCohort!=origin.IsOpeningCohort
                ||x.LotCode!=origin.LotCode||x.ManufactureDate!=origin.ManufactureDate))
                Fail("LOT_CONTEXT","Nhận diện hoặc tuổi cùng một lô không nhất quán giữa các ô.");
        }
        var byCell=balances.ToLookup(x=>x.StockCheckDetailId);
        foreach(var cell in cells)
            if(Sum(byCell[cell.StockCheckDetailId].Select(x=>x.Quantity))!=cell.SystemQuantity)
                Fail("RECONCILIATION","Tổng tồn lô không khớp tồn ô/SKU; phải đối soát trước khi đếm.");
    }

    private static bool Eligible(LotCountBalance row,WarehouseLotPolicy policy,DateTimeOffset now,DateOnly day,bool required)=>
        row.IsActive&&row.IsVerified&&!row.IsUnknown&&!row.IsQuarantine&&row.ReceivedAt.HasValue&&row.ReceivedAt<=now
        &&(!row.IsOpeningCohort||policy.OpeningCohortFifoAllowed)&&WarehouseLotClock.IsEligible(row.ExpiryDate,day,required,policy.ExpiryDayInclusive);
    private static (int,int?) Key(LotCountBalance row)=>(row.StockCheckDetailId,row.LotId);
    private static bool IsAggregate(decimal value)=>value>=0&&value<=AggregateMax&&decimal.Round(value,2)==value;
    private static decimal Sum(IEnumerable<decimal> values)
    {
        decimal total=0;
        foreach(decimal value in values)
        {
            try{total=checked(total+value);}catch(OverflowException){Fail("PRECISION","Tổng số lượng vượt giới hạn.");}
            if(!IsAggregate(total))Fail("PRECISION","Tổng số lượng vượt độ chính xác lưu trữ.");
        }
        return total;
    }
    private static void Fail(string code,string message)=>throw new LotCountValidationException(code,message);
}
