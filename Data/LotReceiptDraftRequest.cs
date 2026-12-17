using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotReceiptDraftResult(Guid RequestId, int Revision, bool AlreadySaved);

public static class LotReceiptDraftRequest
{
    // Only the user-editable intent is hashed. Server factors, prices, scope and quality
    // are loaded afresh for a new request. A replay returns the immutable prior revision.
    public static string Hash(int importId, int expectedRevision, int expectedInspectionId,
        IReadOnlyList<LotReceiptInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (importId <= 0 || expectedRevision < 0 || expectedRevision == int.MaxValue || expectedInspectionId <= 0
            || inputs.Count is < 1 or > 500 || inputs.Any(row => row is null))
            throw new LotReceiptValidationException("REQUEST", null, "Yêu cầu lưu phân bổ không hợp lệ.");
        static string Number(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);
        var rows = inputs.Select(row => new
        {
            row.ImportDetailId, LotCode = row.LotCode?.Trim(), row.ManufactureDate, row.ExpiryDate,
            GoodQuantity = Number(row.GoodQuantity), BadQuantity = Number(row.BadQuantity), Basis = (int)row.QuantityBasis
        }).OrderBy(row => row.ImportDetailId).ThenBy(row => row.LotCode, StringComparer.Ordinal)
          .ThenBy(row => row.ManufactureDate).ThenBy(row => row.ExpiryDate)
          .ThenBy(row => row.GoodQuantity, StringComparer.Ordinal).ThenBy(row => row.BadQuantity, StringComparer.Ordinal)
          .ThenBy(row => row.Basis).ToArray();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            { ImportId = importId, ExpectedRevision = expectedRevision, ExpectedInspectionId = expectedInspectionId, Lines = rows }))));
    }
}
