using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class ProductUnitConversion
{
    public int ProductId { get; set; }
    public int UnitId { get; set; }
    public decimal Factor { get; set; }
    public bool CanPurchase { get; set; }
    public bool CanSell { get; set; }
    public decimal? ListPrice { get; set; }
    public bool IsActive { get; set; }
}

public sealed record TransactionUnitChoice(int ProductId, int UnitId, string Label, decimal Factor, decimal? ListPrice);
public sealed record OrderUnitSnapshot(int UnitId, string Label, decimal Factor);
public sealed record ProductUnitsDetails(int Id, string Code, string Name, string BaseUnit, decimal? BasePrice,
    bool Enabled, IReadOnlyList<SelectListItem> AvailableUnits, IReadOnlyList<ProductUnitConversion> Conversions);

