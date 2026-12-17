using System.Globalization;
using QuanLyKho.Models;

namespace QuanLyKho.Data;

public enum TransferLotDraftMode { Move,Ship }
public sealed record TransferLotDraftInput(int TransferDetailId,int LotId,decimal Quantity,string ExpectedBalanceVersion);
public sealed record TransferLotDraftResult(Guid RequestId,int TransferId,TransferLotDraftMode Mode,int Revision,bool AlreadySaved);
public sealed record TransferLotDraftSeal(int TransferId,string Mode,int FromWarehouseId,int ToWarehouseId,int Revision,int ExpectedRevision,int EmployeeId,
    string SourceVersion,string RequestHash,string PolicyVersion,DateOnly WarehouseDate,DateTime SnapshotAtUtc,int NativeCount,int TrackedCount,int ProductCount,int AllocationCount);
public sealed record TransferLotDraftNativeSnapshot(int TransferDetailId,int ProductId,int FromLocationId,int ToLocationId,decimal Quantity,bool IsTracked,bool ProductActive,
    bool FromQuarantine,bool ToQuarantine);
public sealed record TransferLotDraftProductSnapshot(int ProductId,bool ExpiryRequired);
public sealed record TransferLotDraftAllocationSnapshot(int TransferDetailId,int ProductId,int LotId,int FromLocationId,int ToLocationId,decimal Quantity,
    string BalanceVersion,string LotCode,DateOnly? ManufactureDate,DateOnly? ExpiryDate,bool IsVerified,DateTime? SourceReceivedAt,bool IsOpeningCohort);

/// <summary>Canonical intent and immutable receipt hashes. Snapshot/authority values are server-owned, never request DTOs.</summary>
public static class TransferLotDraftRequest
{
    public static string Hash(TransferLotDraftMode mode,int transfer,int revision,string source,string policy,DateOnly day,IReadOnlyList<TransferLotDraftInput> inputs)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if(mode is not (TransferLotDraftMode.Move or TransferLotDraftMode.Ship)||transfer<=0||revision<0||revision==int.MaxValue
            ||!Hex(source,64)||!Hex(policy,16)||day==DateOnly.MinValue||inputs.Count is <1 or >500
            ||inputs.Any(x=>x is null||x.TransferDetailId<=0||x.LotId<=0||x.Quantity<=0||!DocumentRules.IsAmount(x.Quantity)||!Hex(x.ExpectedBalanceVersion,16))
            ||inputs.Select(x=>(x.TransferDetailId,x.LotId)).Distinct().Count()!=inputs.Count)
            throw new TransferLotValidationException("REQUEST","Yêu cầu lưu chuyển lô, phiên bản hoặc phân bổ không hợp lệ.");
        return DraftVersion.For("TRANSFER_LOT_DRAFT_V1",Code(mode),transfer,revision,source.ToUpperInvariant(),policy.ToUpperInvariant(),day,
            inputs.OrderBy(x=>x.TransferDetailId).ThenBy(x=>x.LotId).Select(x=>new{x.TransferDetailId,x.LotId,Quantity=Amount(x.Quantity),Version=x.ExpectedBalanceVersion.ToUpperInvariant()}).ToArray());
    }

    public static string SealHash(TransferLotDraftSeal h,IReadOnlyList<TransferLotDraftNativeSnapshot> native,
        IReadOnlyList<TransferLotDraftProductSnapshot> products,IReadOnlyList<TransferLotDraftAllocationSnapshot> allocations)
    {
        ArgumentNullException.ThrowIfNull(h);ArgumentNullException.ThrowIfNull(native);ArgumentNullException.ThrowIfNull(products);ArgumentNullException.ThrowIfNull(allocations);
        return DraftVersion.For("TRANSFER_LOT_FROZEN_V1",h.TransferId,h.Mode,h.FromWarehouseId,h.ToWarehouseId,h.Revision,h.ExpectedRevision,h.EmployeeId,
            h.SourceVersion.ToUpperInvariant(),h.RequestHash.ToUpperInvariant(),h.PolicyVersion.ToUpperInvariant(),h.WarehouseDate,Utc(h.SnapshotAtUtc),
            h.NativeCount,h.TrackedCount,h.ProductCount,h.AllocationCount,
            native.OrderBy(x=>x.TransferDetailId).Select(x=>new{x.TransferDetailId,x.ProductId,x.FromLocationId,x.ToLocationId,Quantity=Amount(x.Quantity),x.IsTracked,x.ProductActive,x.FromQuarantine,x.ToQuarantine}).ToArray(),
            products.OrderBy(x=>x.ProductId).ToArray(),
            allocations.OrderBy(x=>x.TransferDetailId).ThenBy(x=>x.LotId).Select(x=>new{x.TransferDetailId,x.ProductId,x.LotId,x.FromLocationId,x.ToLocationId,
                Quantity=Amount(x.Quantity),Version=x.BalanceVersion.ToUpperInvariant(),x.LotCode,x.ManufactureDate,x.ExpiryDate,x.IsVerified,
                ReceivedAt=x.SourceReceivedAt is DateTime at?Utc(at):null,x.IsOpeningCohort}).ToArray());
    }
    public static string Code(TransferLotDraftMode mode)=>mode switch{TransferLotDraftMode.Move=>"M",TransferLotDraftMode.Ship=>"S",_=>throw new TransferLotValidationException("REQUEST","Loại chuyển lô không hợp lệ.")};
    private static string Amount(decimal value)=>value.ToString("0.############################",CultureInfo.InvariantCulture);
    private static string Utc(DateTime value)=>DateTime.SpecifyKind(value,DateTimeKind.Utc).ToString("O",CultureInfo.InvariantCulture);
    private static bool Hex(string? value,int length)=>value is not null&&value.Length==length&&value.All(Uri.IsHexDigit);
}
