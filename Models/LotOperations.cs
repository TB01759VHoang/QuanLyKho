using System.ComponentModel.DataAnnotations.Schema;

namespace QuanLyKho.Models;

public sealed record LotLabelInput(
    string ProductCode,
    string ProductName,
    string LotCode,
    DateOnly? ManufactureDate,
    DateOnly? ExpiryDate,
    decimal Quantity,
    string WarehouseCode,
    string LocationCode);

public sealed record LotLabel(
    string ProductCode,
    string ProductName,
    string LotCode,
    DateOnly? ManufactureDate,
    DateOnly? ExpiryDate,
    decimal Quantity,
    string WarehouseCode,
    string LocationCode,
    string BarcodeValue,
    string HumanReadableCode);

public sealed record LotExpirySnapshot(
    int WarehouseId,
    string WarehouseCode,
    int LocationId,
    string LocationCode,
    int ProductId,
    string ProductCode,
    string ProductName,
    int LotId,
    string LotCode,
    decimal Quantity,
    DateOnly? ExpiryDate,
    bool IsQuarantine);

public sealed record LotExpiryRow(
    int WarehouseId,
    string WarehouseCode,
    string LocationCode,
    string ProductCode,
    string ProductName,
    int LotId,
    string LotCode,
    decimal Quantity,
    DateOnly ExpiryDate,
    int DaysRemaining,
    bool IsQuarantine)
{
    public int LocationId { get; init; }
    public int ProductId { get; init; }
    public DateOnly WarehouseDate { get; init; }
}

public sealed record LotExpiryReportSnapshot(int WarehouseId, string WarehouseCode, int LocationId,
    string LocationCode, int ProductId, string ProductCode, string ProductName, int LotId,
    string LotCode, [property: Column(TypeName = "decimal(18,2)")] decimal Quantity,
    DateOnly ExpiryDate, bool IsQuarantine, DateOnly WarehouseDate);

public sealed record LotTurnoverSnapshot(int ProductId, string ProductCode, string ProductName,
    decimal CurrentQuantity, decimal ChangeSinceStart, decimal ChangeAfterEnd, decimal OutboundQuantity);

public sealed record LotTurnoverEvent(
    int ProductId,
    string ProductCode,
    string ProductName,
    string ChangeType,
    decimal QuantityChange,
    DateTime ChangedAt);

public sealed record LotTurnoverRow(
    int ProductId,
    string ProductCode,
    string ProductName,
    decimal OutboundQuantity,
    decimal AverageStock,
    decimal Turnover,
    int Days);

public sealed record LotExpiryList(
    int? WarehouseId,
    int Days,
    string? Search,
    IReadOnlyList<LotExpiryRow> Items,
    IReadOnlyList<Microsoft.AspNetCore.Mvc.Rendering.SelectListItem> Warehouses,
    string? Notice);

public sealed record LotCardEvent(long PostingId, string ChangeType, DateTime ChangedAt,
    [property: Column(TypeName = "decimal(18,2)")] decimal QuantityChange, string Employee);
public sealed record LotCardRow(long PostingId, string ChangeType, DateTime ChangedAt, decimal QuantityChange, decimal RunningQuantity, string Employee);
public sealed record LotCardList(int WarehouseId, int LocationId, int ProductId, int LotId, DateOnly? From, DateOnly? To,
    IReadOnlyList<LotCardRow> Items, string? Notice)
{
    public decimal OpeningQuantity { get; init; }
    public decimal ClosingQuantity { get; init; }
}

public sealed record LotTurnoverList(DateOnly From, DateOnly To, string? Search, IReadOnlyList<LotTurnoverRow> Items, string? Notice);
