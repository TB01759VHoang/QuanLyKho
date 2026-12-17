using System.ComponentModel.DataAnnotations;
using QuanLyKho.Data;

namespace QuanLyKho.Models;

public class LotCommandForm
{
    public Guid RequestId { get; set; }
    [Range(0,int.MaxValue)] public int ExpectedRevision { get; set; }
    [Required,StringLength(128)] public string SourceVersion { get; set; }="";
    [Required,StringLength(16,MinimumLength=16)] public string PolicyVersion { get; set; }="";
    public DateOnly WarehouseDate { get; set; }
}
public sealed class LotReceiptForm
{
    public Guid RequestId { get; set; }
    [Range(0,int.MaxValue)] public int ExpectedRevision { get; set; }
    [Range(1,int.MaxValue)] public int InspectionId { get; set; }
    [Required,MinLength(1),MaxLength(500)] public List<LotReceiptInput> Lines { get; set; }=[];
}
public sealed class LotCountRoundForm:LotCommandForm
{
    [Range(1,int.MaxValue)] public int DetailId { get; set; }
    [EnumDataType(typeof(LotCountRound))] public LotCountRound Round { get; set; }
    [Required,MinLength(1),MaxLength(500)] public List<LotCountQuantity> Lines { get; set; }=[];
}
public sealed class LotCountApproveForm:LotCommandForm
{
    [Required,StringLength(128)] public string ReviewVersion { get; set; }="";
    [Required,StringLength(300)] public string Reason { get; set; }="";
}
public sealed record LotReceiptPage(int Id,LotReceiptDraftService.Preview Preview,IReadOnlyDictionary<int,string> Products);
public sealed record LotExportPage(int Id,LotExportDraftPreview Preview,IReadOnlyDictionary<int,string> Products,
    IReadOnlyDictionary<int,string> Locations,IReadOnlyDictionary<int,string> Lots);
public sealed record LotCountPage(int Id,LotCountDraftPreview Preview,IReadOnlyDictionary<int,string> Products,IReadOnlyDictionary<int,string> Locations);
public sealed record LotCountReviewPage(int Id,LotCountApprovalPreview Preview,
    IReadOnlyDictionary<int,string> Products,IReadOnlyDictionary<int,string> Locations,IReadOnlyDictionary<int,string> Lots);
