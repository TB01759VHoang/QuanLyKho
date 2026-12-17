using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public sealed class LotExportValidationException(string code,string message):ArgumentException(message)
{
    public string Code{get;}=code;
}
public sealed class LotSourceReallocationException(LotExportPlan plan):InvalidOperationException("FEFO cần phân bổ lại vị trí trên phiếu xuất.")
{
    public LotExportPlan Plan{get;}=plan;
}
public sealed record LotExportDraftResult(Guid RequestId,int Revision,bool AlreadySaved);

public static class LotExportDraftRequest
{
    public static string Hash(int exportId,int expectedRevision,string sourceVersion,string policyVersion)
    {
        if(exportId<=0 || expectedRevision<0 || expectedRevision==int.MaxValue
            || !Hex(sourceVersion,64)||!Hex(policyVersion,16))
            throw new LotExportValidationException("REQUEST","Cần phiếu, phiên bản nguồn, chính sách và revision hợp lệ.");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
            {ExportId=exportId,ExpectedRevision=expectedRevision,SourceVersion=sourceVersion.ToUpperInvariant(),PolicyVersion=policyVersion.ToUpperInvariant()}))));
    }
    private static bool Hex(string? value,int length)=>value is not null&&value.Length==length&&value.All(Uri.IsHexDigit);
}
