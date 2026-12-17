using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotSupplierReturnDraftResult(Guid RequestId,int Revision,bool AlreadySaved);

public static class LotSupplierReturnDraftRequest
{
    public static string Hash(int returnId,int expectedRevision,string expectedSourceVersion,string expectedPolicyVersion,
        DateOnly expectedWarehouseDate,IReadOnlyList<SupplierReturnLotInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if(returnId<=0||expectedRevision<0||expectedRevision==int.MaxValue||!Hex(expectedSourceVersion,64)||!Hex(expectedPolicyVersion,16)
            ||expectedWarehouseDate==DateOnly.MinValue||inputs.Count is <1 or >500
            ||inputs.Any(row=>row is null||row.PurchaseReturnDetailId<=0||row.SourcePostingId<=0||row.LotId<=0
                ||row.Quantity<=0||!DocumentRules.IsAmount(row.Quantity)||!Hex(row.ExpectedBalanceVersion,16)))
            throw new SupplierReturnLotValidationException("REQUEST","Yêu cầu lưu phân bổ trả NCC không hợp lệ.");
        var lines=inputs.OrderBy(row=>row.PurchaseReturnDetailId).ThenBy(row=>row.SourcePostingId).ThenBy(row=>row.LotId)
            .ThenBy(row=>row.Quantity).ThenBy(row=>row.ExpectedBalanceVersion,StringComparer.OrdinalIgnoreCase).Select(row=>new
            {
                row.PurchaseReturnDetailId,row.SourcePostingId,row.LotId,
                Quantity=row.Quantity.ToString("0.############################",CultureInfo.InvariantCulture),
                BalanceVersion=row.ExpectedBalanceVersion.ToUpperInvariant()
            }).ToArray();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            ReturnId=returnId,ExpectedRevision=expectedRevision,SourceVersion=expectedSourceVersion.ToUpperInvariant(),
            PolicyVersion=expectedPolicyVersion.ToUpperInvariant(),WarehouseDate=expectedWarehouseDate,Lines=lines
        }))));
    }

    private static bool Hex(string? value,int length)=>value is not null&&value.Length==length&&value.All(Uri.IsHexDigit);
}
