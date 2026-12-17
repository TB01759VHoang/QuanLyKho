using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace QuanLyKho.Data;

internal static class DraftVersion
{
    public static string For(params object?[] values) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(values))));
}
