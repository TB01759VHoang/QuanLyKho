using System.Globalization;

namespace QuanLyKho.Data;

public static class InputNumbers
{
    public const decimal Maximum = 9999999999999999m;
    public const string EditFormat = "0.############################";

    public static bool IsWhole(decimal amount) => amount >= 0 && amount <= Maximum && decimal.Truncate(amount) == amount;

    // Preserve any historical fraction and signed ledger movement; never round stock for display.
    public static string Display(decimal amount) => amount.ToString(EditFormat, CultureInfo.CurrentCulture);
    public static string Input(decimal amount) => amount.ToString(EditFormat, CultureInfo.InvariantCulture);
}
