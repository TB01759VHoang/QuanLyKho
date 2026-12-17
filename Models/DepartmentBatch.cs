namespace QuanLyKho.Models;

public sealed record BatchLine(int RequestId,string Code,string Department,string Receiver,string Version,int LineId,
    int ProductId,string Product,string Unit,decimal Requested,decimal Issued,long SentEvent,DateTime SentAt,
    string? UrgentReason,bool Inactive)
{
    public decimal Need => Requested-Issued;
}
public sealed record QueuePart(int RequestId,int ProductId,long SentEventId,decimal Quantity);
public sealed record PickBin(int ProductId,int LocationId,string Code,decimal Stock,decimal Available);
public sealed record BatchPick(int RequestId,int LineId,int ProductId,int LocationId,string Bin,decimal Quantity);
public sealed record BatchAllocation(BatchLine Line,decimal Quantity,string? Exception)
{
    public decimal Waiting => Line.Need-Quantity;
}
public sealed record DepartmentPlan(int WarehouseId,string Policy,BatchAllocation[] Allocations,BatchPick[] Picks)
{
    public int IssueCount => Picks.Select(p=>p.RequestId).Distinct().Count();
}
public sealed record BatchRecord(Guid BatchId,int WarehouseId,int ActorId,string Owner,string State,
    DateTime CreatedAt,DateTime ExpiresAt,string PlanJson,string PlanHash);
public sealed record BatchScreen(Warehouse[] Warehouses,DepartmentPlan? Plan,BatchRecord? Batch,string? Digest,bool Ready)
{
    public PickReceiver[] Pickers {get;init;}=[];
    public PickProgress? Progress {get;init;}
    public bool CanStage {get;init;}
}
public sealed record PickReceiver(int UserId,string UserName);
public sealed record PickProgress(int NoteId,string Tray,string ProgressJson,string Sender,DateTime CreatedAt);
