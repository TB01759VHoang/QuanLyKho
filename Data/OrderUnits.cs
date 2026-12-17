using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public static class OrderUnits
{
    public const string InvalidAmount = "Số lượng quy đổi không biểu diễn được ở đơn vị cơ sở. Chọn lượng có tối đa hai chữ số thập phân sau quy đổi.";

    public static Task<bool> IsEnabledAsync(WarehouseDbContext db, CancellationToken ct) =>
        db.Database.SqlQuery<bool>($"SELECT MultiUnitEnabled AS Value FROM dbo.OperationalOptions WHERE Id=1").SingleAsync(ct);

    public static async Task<List<TransactionUnitChoice>> ChoicesAsync(WarehouseDbContext db, bool sales, CancellationToken ct)
    {
        if (!await IsEnabledAsync(db, ct)) return [];
        return await (from item in db.Set<ProductUnitConversion>()
                      join unit in db.Units on item.UnitId equals unit.UnitId
                      join product in db.Products on item.ProductId equals product.ProductId
                      where item.IsActive && product.IsActive && item.UnitId != product.UnitId
                        && (sales ? item.CanSell : item.CanPurchase)
                      orderby unit.UnitName
                      select new TransactionUnitChoice(item.ProductId, item.UnitId, unit.UnitName, item.Factor,
                        sales ? item.ListPrice : null)).ToListAsync(ct);
    }

    public static async Task ValidateAsync(WarehouseDbContext db, IReadOnlyList<OrderLineInput> lines, bool sales,
        ModelStateDictionary state, CancellationToken ct,
        IReadOnlyDictionary<int,(int ProductId,OrderUnitSnapshot Unit)>? previous = null)
    {
        if (!lines.Any(line => line.TransactionUnitId > 0)) return;
        var active = (await ChoicesAsync(db, sales, ct)).ToDictionary(row => (row.ProductId,row.UnitId));
        var reused = new HashSet<int>();
        for (int index=0; index<lines.Count; index++)
        {
            var line = lines[index];
            if (line.TransactionUnitId <= 0) continue;
            var key = $"Lines[{index}].TransactionUnitId";
            if (previous is not null && previous.TryGetValue(line.SourceLineId, out var source)
                && source.ProductId == line.ProductId && source.Unit.UnitId == line.TransactionUnitId
                && reused.Add(line.SourceLineId))
                line.Unit = source.Unit;
            else if (active.TryGetValue((line.ProductId,line.TransactionUnitId), out var choice))
                line.Unit = new OrderUnitSnapshot(choice.UnitId, choice.Label, choice.Factor);
            else
            {
                state.AddModelError(key, "Đơn vị này chưa được phép dùng cho sản phẩm và nghiệp vụ đang chọn.");
                continue;
            }
            if (!TryConvert(line.Quantity, line.Unit.Factor, out _))
                state.AddModelError($"Lines[{index}].Quantity", InvalidAmount);
        }
    }

    public static decimal BaseQuantity(decimal quantity, decimal? factor) => quantity * (factor ?? 1);
    public static decimal DisplayQuantity(decimal quantity, decimal? factor) => quantity / (factor ?? 1);

    public static bool TryConvert(decimal amount, decimal? factor, out decimal quantity)
    {
        quantity = 0;
        if (amount <= 0 || !DocumentRules.IsAmount(amount)) return false;
        quantity = BaseQuantity(amount,factor);
        return DocumentRules.IsAmount(quantity);
    }
}

