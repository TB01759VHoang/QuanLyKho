using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed record LotCustomerReturnDraftResult(Guid RequestId,int Revision,bool AlreadySaved);

public static class LotCustomerReturnDraftRequest
{
    public static string Hash(int returnId,int expectedRevision,string expectedSourceVersion,IReadOnlyList<CustomerReturnLotInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if(returnId<=0||expectedRevision<0||expectedRevision==int.MaxValue||expectedSourceVersion is null
            ||expectedSourceVersion.Length!=64||expectedSourceVersion.Any(ch=>!Uri.IsHexDigit(ch))
            ||inputs.Count is <1 or >500||inputs.Any(row=>row is null||row.ReturnDetailId<=0||row.SourcePostingId<=0||row.LotId<=0
                ||!DocumentRules.IsAmount(row.Quantity)||row.Quantity<=0))
            throw new CustomerReturnLotValidationException("REQUEST","Yêu cầu lưu phân bổ trả khách không hợp lệ.");
        var lines=inputs.OrderBy(row=>row.ReturnDetailId).ThenBy(row=>row.SourcePostingId).ThenBy(row=>row.LotId)
            .ThenBy(row=>row.Quantity).Select(row=>new
            {
                row.ReturnDetailId,row.SourcePostingId,row.LotId,
                Quantity=row.Quantity.ToString("0.############################",CultureInfo.InvariantCulture)
            }).ToArray();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
        {
            ReturnId=returnId,ExpectedRevision=expectedRevision,SourceVersion=expectedSourceVersion.ToUpperInvariant(),Lines=lines
        }))));
    }
}
