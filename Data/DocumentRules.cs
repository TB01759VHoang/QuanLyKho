using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace QuanLyKho.Data;

public static class DocumentRules
{
    public static bool IsAmount(decimal value) =>
        value >= 0 && value <= 9999999999999999.99m && decimal.Round(value, 2) == value;

    public static bool IsConflict(Exception exception) =>
        (exception is DbUpdateException ? exception.InnerException : exception) is SqlException { Number: 2601 or 2627 or 547 or 51200 or 51201 or 51202 or 51203 };
}

