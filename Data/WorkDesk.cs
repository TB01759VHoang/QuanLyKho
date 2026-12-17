using Microsoft.EntityFrameworkCore;
using System.Security.Claims;
namespace QuanLyKho.Data;

public record ReviewTask(int RequestId,string RequestCode,string Status,string Purpose,string DepartmentName,string WarehouseName,
    string Items,byte[] Version,DateTime SinceAt,bool Eligible);
public record Ticket(int TicketId,string Kind,int WarehouseId,string WarehouseName,int Actor,string UserName,int? ProductId,
    string? Product,int? Quantity,long? PostingId,string Reason,DateTime CreatedAt,string? Answer,DateTime? AnsweredAt,string? Responder);
public record CashItem(int RefundId,string Kind,int DocumentId,int WarehouseId,string Code,long Amount,string State,int Actor,DateTime CreatedAt,DateTime? ClosedAt,string? Evidence);
public record WorkLink(string Title,string Code,string Controller,int Id,DateTime Since,string? Kind=null,bool Alert=false);
public record AssignmentLog(long DelegationId,int DepartmentId,string DepartmentName,string Owner,string Receiver,string Reason,DateTime StartsAt,DateTime ExpiresAt,DateTime? RevokedAt,string? Revoker,int AssignedBy);
public record PermissionChange(string Actor,string RoleName,string Previous,string CurrentCodes,DateTime ChangedAt);
public record DeskPerson(int UserId,string UserName,int DepartmentId,string DepartmentName,bool Head);
public record ReviewerAlert(int RequestId,string RequestCode,string Status,DateTime SinceAt,bool Missing);
public record WorkBoard(WorkLink[] Tasks,Ticket[] Tickets,ReviewTask[] Reviews,int Hours);

public sealed class WorkDesk(WarehouseDbContext db,DepartmentRequestGate gate,IConfiguration config,DepartmentRequestService requests)
{
    public int Hours=>Math.Clamp(config.GetValue<int?>("Work:ReminderHours")??24,1,720);
    public static Task<bool> Ready(WarehouseDbContext context,CancellationToken ct)=>context.Database.SqlQueryRaw<int>(
        "SELECT 1 AS Value WHERE OBJECT_ID('dbo.WorkRouting') IS NOT NULL").AnyAsync(ct);
    public static async Task<int[]> Reviewing(WarehouseDbContext db,CancellationToken ct)=>
        !await Ready(db,ct)?[]:await db.Database.SqlQueryRaw<int>("SELECT DISTINCT RequestId AS Value FROM dbo.WorkRouting").ToArrayAsync(ct);

    // An approval never reserves goods. Exceptions go back through individual review.
    private static IQueryable<ReviewTask> ReviewRows(WarehouseDbContext db,int actor)=>db.Database.SqlQuery<ReviewTask>($"""
        SELECT r.RequestId,r.RequestCode,r.Status,r.Purpose,d.DepartmentName,w.WarehouseName,
         ISNULL(lines.Items,N'Không có dòng hàng') Items,r.Version,r.SinceAt,
         CONVERT(bit,CASE WHEN lines.Errors=0 AND w.IsActive=1 AND
           NOT EXISTS(SELECT 1 FROM dbo.DepartmentRequestEvents e WHERE e.RequestId=r.RequestId AND e.Action='REVISION')
           THEN 1 ELSE 0 END) Eligible
        FROM dbo.WorkRouting r JOIN dbo.DepartmentRequests q ON q.RequestId=r.RequestId
        JOIN dbo.Departments d ON d.DepartmentId=q.DepartmentId JOIN dbo.Warehouses w ON w.WarehouseId=r.WarehouseId
        OUTER APPLY(SELECT STRING_AGG(CONVERT(nvarchar(max),CONCAT(p.ProductName,N' × ',CONVERT(bigint,l.Quantity),N' ',COALESCE(s.UnitName,u.UnitName))),N' · ')
          WITHIN GROUP (ORDER BY l.LineId) Items,
          SUM(CASE WHEN p.IsActive=0 OR a.Available IS NULL OR a.Available<l.Quantity OR l.Quantity<=0 THEN 1 ELSE 0 END) Errors
          FROM dbo.DepartmentRequestLines l JOIN dbo.Products p ON p.ProductId=l.ProductId
          JOIN dbo.Units u ON p.UnitId=u.UnitId LEFT JOIN dbo.DepartmentLineUnits s ON s.LineId=l.LineId
          LEFT JOIN dbo.SalesAvailability a ON a.ProductId=l.ProductId AND a.WarehouseId=r.WarehouseId
          WHERE l.RequestId=r.RequestId) lines
        WHERE r.UserId={actor} AND r.PriorityNo=1
        """);
    public static Task<bool> BulkEligible(WarehouseDbContext db,int id,int actor,CancellationToken ct)=>
        ReviewRows(db,actor).AnyAsync(r=>r.RequestId==id&&r.Eligible,ct);
    public IQueryable<CashItem> Cash(ClaimsPrincipal user){
        bool all=user.IsInRole(Access.Admin),sale=Access.Can(user,Access.SalesPrices),buy=Access.Can(user,Access.ViewPrices);
        var warehouses=Access.AssignedWarehouses(user);
        return db.Database.SqlQueryRaw<CashItem>("SELECT * FROM dbo.WorkRefunds")
            .Where(x=>(all||warehouses.Contains(x.WarehouseId))&&((sale&&x.Kind=="customer")||(buy&&x.Kind=="supplier")));
    }
    public static bool CanAnswer(ClaimsPrincipal user,string kind)=>kind=="SUPPLY"
        ?Access.Can(user,Access.PurchaseWrite)&&Access.Can(user,Access.ViewPrices)
        :Access.Can(user,Access.ApproveCount);
    public IQueryable<Ticket> Tickets(ClaimsPrincipal user,int actor){
        var stores=Access.AssignedWarehouses(user);
        bool admin=user.IsInRole(Access.Admin),buy=CanAnswer(user,"SUPPLY"),manager=CanAnswer(user,"VARIANCE");
        bool supply=Access.Can(user,Access.SupplySuggest),audit=Access.Can(user,Access.Audit);
        return db.Database.SqlQueryRaw<Ticket>("""
           SELECT t.*,w.WarehouseName,u.UserName,a.UserName Responder,
           CASE WHEN t.ProductId IS NOT NULL THEN CONCAT(p.ProductCode,N' · ',p.ProductName,N' (',n.UnitName,')') END Product
           FROM dbo.WorkTickets t JOIN dbo.Warehouses w ON w.WarehouseId=t.WarehouseId JOIN dbo.Users u ON u.UserId=t.Actor
           LEFT JOIN dbo.Users a ON a.UserId=t.AnsweredBy LEFT JOIN dbo.Products p ON p.ProductId=t.ProductId
           LEFT JOIN dbo.Units n ON n.UnitId=p.UnitId
           """).Where(x=>(admin||stores.Contains(x.WarehouseId))&&
           (x.Kind=="SUPPLY"&&(buy||supply&&x.Actor==actor)||x.Kind=="VARIANCE"&&(manager||audit&&x.Actor==actor)));
    }
    public async Task<WorkBoard> Board(ClaimsPrincipal user,CancellationToken ct){
        int me=int.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
        bool Can(string p)=>Access.Can(user,p);
        var work=new List<WorkLink>();
        ReviewTask[] reviews=[];
        if(gate.IsEnabled&&Can(Access.DepartmentRead)){
            var active=await requests.WorkAsync(user,ct);
            var related=await active.Where(r=>r.Status!="SUBMITTED"&&r.Status!="DEPARTMENT_APPROVED"&&r.Status!="DRAFT").ToArrayAsync(ct);
            work.AddRange(related.Select(r=>new WorkLink(r.Status is "APPROVED" or "PARTIALLY_ISSUED"&&Can(Access.DepartmentIssue)
                ?"Soạn và cấp hàng":Can(Access.DepartmentWarehouseApprove)?"Đối chiếu bàn giao":"Xác nhận thực nhận",r.RequestCode,"DepartmentRequests",r.RequestId,r.CreatedAt)));
            reviews=await ReviewRows(db,me).OrderBy(r=>r.SinceAt).ThenBy(r=>r.RequestId).ToArrayAsync(ct);
            work.AddRange(reviews.Select(r=>new WorkLink(r.Status=="SUBMITTED"?"Duyệt cấp phòng":"Duyệt cấp kho",r.RequestCode,"DepartmentRequests",r.RequestId,r.SinceAt)));
            bool admin=user.IsInRole(Access.Admin);
            var alerts=await db.Database.SqlQuery<ReviewerAlert>($"""
                SELECT r.RequestId,r.RequestCode,r.Status,e.CreatedAt SinceAt, CONVERT(bit,
                CASE WHEN e.Action='BLOCKED' AND EXISTS(SELECT 1 FROM dbo.WorkApprovalPairs p WHERE p.RequestId=r.RequestId) THEN 0
                    WHEN e.Action='BLOCKED' OR r.Status IN('SUBMITTED','DEPARTMENT_APPROVED') THEN 1 ELSE 0 END) Missing
                FROM dbo.DepartmentRequests r JOIN dbo.DepartmentOwners o ON o.RequestId=r.RequestId
                CROSS APPLY(SELECT TOP(1) ev.Action,ev.CreatedAt FROM dbo.DepartmentRequestEvents ev WHERE ev.RequestId=r.RequestId ORDER BY ev.EventId DESC) e
                WHERE ({admin}=1 OR o.OwnerId={me}) AND
                ((r.Status='DRAFT' AND (e.Action='BLOCKED' OR (o.OwnerId={me} AND e.Action='REVISION')))
                OR (r.Status IN ('SUBMITTED','DEPARTMENT_APPROVED') AND NOT EXISTS(SELECT 1 FROM dbo.WorkRouting wr WHERE wr.RequestId=r.RequestId)))
                """).ToArrayAsync(ct);
            foreach(var a in alerts){
                if(admin&&!a.Missing)continue;
                work.Add(new(a.Missing?"Thiếu người duyệt": "Kiểm tra và gửi lại",a.RequestCode,"DepartmentRequests",a.RequestId,a.SinceAt,Alert:a.Missing));
            }
        }
        if(Can(Access.WarehouseRead)&&Can(Access.RefundConfirm)){
            var threshold=config.GetValue<long>("Returns:SecondReviewFrom");
            bool high=Can(Access.RefundHigh);
            var cash=await Cash(user).Where(c=>c.State=="PENDING"&&c.Actor!=me&&(high||threshold<=0||c.Amount<threshold)).ToListAsync(ct);
            work.AddRange(cash.Select(c=>new WorkLink(c.Kind=="customer"?"Đối chiếu chi cho khách":"Đối chiếu thu từ nhà cung cấp",c.Code,"Returns",c.DocumentId,c.CreatedAt,c.Kind)));
        }
        var tickets=await Tickets(user,me).OrderBy(x=>x.AnsweredAt!=null).ThenByDescending(x=>x.TicketId).ToArrayAsync(ct);
        work.AddRange(tickets.Where(t=>t.AnsweredAt==null&&t.Actor!=me).Select(t=>new WorkLink(t.Kind=="SUPPLY"?"Xem đề xuất bổ sung":"Kiểm tra sai lệch","#"+t.TicketId,"Work",t.TicketId,t.CreatedAt)));
        var stores=Access.AssignedWarehouses(user);
        bool all=user.IsInRole(Access.Admin);
        if(Can(Access.PurchaseRead)&&Can(Access.ApprovePurchase)){
            var mine=db.Database.SqlQuery<string>($"SELECT RecordId AS Value FROM dbo.ActivityLogs WHERE TableName='PurchaseOrders' AND ActionName='CREATE_PURCHASE' AND UserId={me}");
            var docs=await db.PurchaseOrders.Where(x=>x.Status=="NEW"&&(all||stores.Contains(x.WarehouseId))&&!mine.Contains(x.PurchaseOrderId.ToString())).ToArrayAsync(ct);
            work.AddRange(docs.Select(i=>new WorkLink("Duyệt đơn mua",i.OrderCode,"Purchases",i.PurchaseOrderId,WarehouseTime.StartUtc(i.OrderDate))));
        }
        if(Can(Access.SalesRead)&&Can(Access.ApproveSales)){
            var docs=await db.SalesOrders.Where(x=>x.Status=="NEW"&&(all||stores.Contains(x.WarehouseId))&&x.CreatedByUserId!=me).ToArrayAsync(ct);
            work.AddRange(docs.Select(i=>new WorkLink("Duyệt đơn bán",i.OrderCode,"Sales",i.SalesOrderId,i.OrderDate)));
        }
        if(Can(Access.SalesWrite)&&Can(Access.SalesRead)){
            var calls=await db.Database.SqlQuery<ReviewerAlert>($"""
                SELECT s.SalesOrderId RequestId,s.OrderCode RequestCode,s.Status,s.OrderDate SinceAt,CONVERT(bit,1) Missing
                FROM dbo.SalesOrders s WHERE s.CreatedByUserId={me} AND EXISTS(
                    SELECT 1 FROM dbo.ExportReceipts x JOIN dbo.Deliveries d ON d.ExportId=x.ExportId
                    OUTER APPLY(SELECT TOP(1) n.DueAt FROM dbo.DispatchNotes n WHERE Kind='delivery' AND DocumentId=d.DeliveryId ORDER BY NoteId DESC) a
                    WHERE x.SalesOrderId=s.SalesOrderId AND d.DeliveryStatus='FAILED' AND a.DueAt IS NULL
                    AND NOT EXISTS(SELECT 1 FROM dbo.FailedReturns f WHERE f.DeliveryId=d.DeliveryId))
                """).Where(x=>db.SalesOrders.Any(s=>s.SalesOrderId==x.RequestId&&(all||stores.Contains(s.WarehouseId)))).ToArrayAsync(ct);
            work.AddRange(calls.Select(x=>new WorkLink("Gọi lại khách",x.RequestCode,"Sales",x.RequestId,x.SinceAt,Alert:true)));
        }
        if((Can(Access.PostImport)||Can(Access.Inspect))&&Can(Access.PurchaseRead)){
            var docs=await db.ImportReceipts.Where(i=>(all||stores.Contains(i.WarehouseId))&&i.Status=="CHECKING").ToArrayAsync(ct);
            work.AddRange(docs.Select(i=>new WorkLink("Kiểm tra phiếu nhập",i.ImportCode,"Imports",i.ImportId,i.ImportDate)));
        }
        if(Can(Access.PostExport)&&Can(Access.SalesRead)){
            var docs=await db.ExportReceipts.Where(i=>(all||stores.Contains(i.WarehouseId))&&i.Status=="APPROVED").ToArrayAsync(ct);
            work.AddRange(docs.Select(i=>new WorkLink("Chốt xuất bán",i.ExportCode,"Exports",i.ExportId,i.ExportDate)));
        }
        return new(work.OrderByDescending(x=>x.Alert).ThenBy(x=>x.Since).ToArray(),tickets,reviews,Hours);
    }
}
