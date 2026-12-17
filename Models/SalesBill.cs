using System.Globalization;
using System.Numerics;

namespace QuanLyKho.Models;

public sealed record SalesBill(int ExportId, string ExportCode, string OrderCode, string Customer, string Warehouse,
    DateTime ExportDate, IReadOnlyList<SalesBillLine> Lines)
{
    public BigInteger Total => Lines.Aggregate(BigInteger.Zero, (total, line) => total + line.Amount);
}

public sealed record SalesBillLine(string ProductCode, string ProductName, string Unit, decimal Quantity, decimal UnitPrice)
{
    public BigInteger Amount => SalesMoney.LineTotal(Quantity, UnitPrice);
}

public static class SalesMoney
{
    private static readonly CultureInfo Vietnamese = CultureInfo.GetCultureInfo("vi-VN");

    public static BigInteger LineTotal(decimal quantity, decimal price) =>
        (new BigInteger(quantity * 100m) * new BigInteger(price * 100m) + 50) / 100;

    public static string Format(BigInteger cents)
    {
        var whole = BigInteger.DivRem(cents, 100, out var fractional);
        return whole.ToString("N0", Vietnamese) + (fractional.IsZero ? "" : "," + fractional.ToString("D2")) + " đ";
    }

    public static string Format(decimal price) => Format(new BigInteger(price * 100m));
    public static string Quantity(decimal quantity) => quantity.ToString("0.##", Vietnamese);
}

