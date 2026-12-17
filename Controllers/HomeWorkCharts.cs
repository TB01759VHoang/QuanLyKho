using System.Security.Claims;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

public sealed partial class HomeController
{
    private bool May(string permission)=>Access.Can(User,permission);
    private int CurrentUser=>int.Parse(User.FindFirstValue(ClaimTypes.NameIdentifier)!);

    private async Task AddWorkCharts(DashboardModel model,int[] stores,bool personalSales,bool buyer,
        IQueryable<DepartmentRequest>? work,CancellationToken ct)
    {
        int? warehouseId=model.WarehouseId;
        string? List(string controller,string? status=null)=>Url.Action("Index",controller,new{warehouseId,status});
        var charts=model.Charts;
        bool admin=User.IsInRole(Access.Admin);
        if(admin)
        {
            var accounts=await db.Users.GroupBy(u=>u.IsActive).Select(g=>new {Active=g.Key,N=g.Count()})
                .ToDictionaryAsync(x=>x.Active,x=>x.N,ct);
            charts.Add(new("accounts","Tài khoản toàn hệ thống","Trạng thái tài khoản độc lập với bộ lọc kho.",
                [new("Đang bật",accounts.GetValueOrDefault(true),Tone:"success"),new("Đã khóa",accounts.GetValueOrDefault(false),Tone:"muted")],
                Url.Action("Index","Administration"),"Tài khoản",true,"tài khoản"));
        }
        bool manager=May(Access.ApprovePurchase)||May(Access.ApproveSales)||May(Access.DepartmentWarehouseApprove)||May(Access.ApproveCount);
        bool operatorDesk=May(Access.Receive)||May(Access.Inspect)||May(Access.Export)||May(Access.DepartmentIssue)||May(Access.Transfer)||May(Access.Count);
        if(!admin)
        {
            model.Heading=manager?"Điều hành kho":operatorDesk?"Công việc tại kho":buyer?"Tổng quan mua hàng":
                personalSales?"Kinh doanh của tôi":May(Access.Audit)?"Đối soát kho":
                May(Access.DepartmentApprove)?"Tổng quan phòng ban":model.ShowRequests?"Yêu cầu của tôi":"Tổng quan công việc";
        }

        if(work!=null)
        {
            if(!admin&&!May(Access.DepartmentIssue)&&!May(Access.DepartmentWarehouseApprove))
                model.RequestTitle=May(Access.DepartmentApprove)?"Tiến độ yêu cầu phòng ban":"Tiến độ yêu cầu của tôi";
            if(!admin)
                await AddRequestWork(charts,work,warehouseId,ct);
        }

        if(manager||operatorDesk)
        {
            var rows=new List<WorkValue>();
            if(May(Access.PurchaseRead)&&May(Access.ApprovePurchase))
                rows.Add(new("Đơn mua nháp",await db.PurchaseOrders.CountAsync(o=>stores.Contains(o.WarehouseId)&&o.Status=="NEW",ct),List("Purchases","NEW")));
            if(May(Access.SalesRead)&&May(Access.ApproveSales))
                rows.Add(new("Đơn bán nháp",await db.SalesOrders.CountAsync(o=>stores.Contains(o.WarehouseId)&&o.Status=="NEW",ct),List("Sales","NEW")));
            if(May(Access.PurchaseRead)&&(May(Access.Inspect)||May(Access.Receive)||May(Access.PostImport)))
                rows.Add(new("Nhập chờ kiểm",model.PendingImports,List("Imports"),"warning"));
            if(May(Access.SalesRead)&&(May(Access.PostExport)||May(Access.Export)))
                rows.Add(new("Xuất chờ chốt",model.PendingExports,Url.Action("Pending","Exports",new{warehouseId}),"warning"));
            if(May(Access.WarehouseRead)&&(May(Access.Transfer)||May(Access.PostTransfer)))
                rows.Add(new("Đang chuyển kho",await db.StockTransfers.CountAsync(t=>t.Status=="IN_TRANSIT"&&
                    (stores.Contains(t.FromWarehouseId)||stores.Contains(t.ToWarehouseId)),ct),List("Transfers","IN_TRANSIT")));
            if(May(Access.WarehouseRead)&&(May(Access.Count)||May(Access.ApproveCount)))
                rows.Add(new("Đang kiểm kê",await db.StockChecks.CountAsync(c=>stores.Contains(c.WarehouseId)&&c.Status=="COUNTING",ct),List("Counts","COUNTING")));
            if(rows.Count>0)charts.Add(new("warehouse-work",manager?"Chứng từ cần theo dõi":"Việc trong ca kho",
                "Số phiếu theo từng bước xử lý tại kho được giao.",rows));
        }

        if(buyer)
        {
            var orders=await (await ReceivingProgress.Orders(db,ct)).Where(o=>stores.Contains(o.WarehouseId))
                .GroupBy(o=>o.Stage).Select(g=>new{Status=g.Key,N=g.Count()}).ToDictionaryAsync(x=>x.Status,x=>x.N,ct);
            charts.Add(new("purchases","Tiến độ đơn mua","Tiến độ tính theo lượng đạt đã ghi sổ của từng dòng.",
                ReceivingProgress.Stages.Select(s=>new WorkValue(ReceivingProgress.Label(s),orders.GetValueOrDefault(s),List("Purchases",s),ReceivingProgress.Tone(s))).ToArray(),List("Purchases"),"Đơn mua",true,"đơn"));
            if(May(Access.WarehouseRead)&&await StockBand.Installed(db,ct))
            {
                var needs=await SupplyPlanning.Query(db,WarehouseTime.Today).Where(x=>stores.Contains(x.WarehouseId)&&x.Enabled
                    &&x.Available+x.Incoming-x.SalesDemand-x.DepartmentDemand<x.Minimum)
                    .GroupBy(x=>x.SupplierId!=null).Select(g=>new{Quoted=g.Key,N=g.Count()}).ToDictionaryAsync(x=>x.Quoted,x=>x.N,ct);
                charts.Add(new("sourcing","Nhu cầu bổ sung","Mỗi sản phẩm cần mua được tính riêng theo kho. Chỉ tính mã đã bật đề xuất.",
                    [new("Đã có báo giá",needs.GetValueOrDefault(true),Tone:"success"),new("Thiếu nguồn hàng",needs.GetValueOrDefault(false),Tone:"warning")],
                    List("Supply","LOW"),"Kế hoạch mua"));
            }
        }
        if(personalSales)
        {
            int actor=CurrentUser;
            var sales=await db.SalesOrders.Where(o=>o.CreatedByUserId==actor&&stores.Contains(o.WarehouseId))
                .GroupBy(o=>o.Status).Select(g=>new{Status=g.Key,N=g.Count()}).ToDictionaryAsync(x=>x.Status,x=>x.N,ct);
            string? Mine(string? status)=>Url.Action("Index","Sales",new{warehouseId,status,mine=true});
            charts.Add(new("my-orders","Đơn bán của tôi","Chỉ tính đơn do bạn lập tại các kho được giao.",
                OrderRows(sales,true,Mine),Mine(null),"Đơn của tôi",true,"đơn"));
            if(ViewData["SalesJobs"] is SalesJob[] jobs)
                charts.Add(new("my-followup","Liên hệ khách và hẹn giao","Ưu tiên liên hệ lại khi giao không thành công.",
                [new("Giao chưa thành công",jobs.Count(j=>j.Failed),Tone:"danger"),
                 new("Đã xin lịch",jobs.Count(j=>!j.Failed&&j.LastStep=="ASK")),
                 new("Đã hẹn",jobs.Count(j=>!j.Failed&&j.LastStep!="ASK"&&j.DueAt.HasValue),Tone:"success"),
                 new("Chưa có lịch",jobs.Count(j=>!j.Failed&&j.LastStep!="ASK"&&!j.DueAt.HasValue),Tone:"warning")],
                 "#my-sales","Đơn chờ kho"));
        }
        if(!admin&&May(Access.Audit))await AddAuditCharts(charts,stores,ct);
        if(User.HasClaim(Access.PermissionClaim,Access.Drive)&&await DriversController.Ready(db,ct))
            charts.Add(DriversController.TripChart(await DriversController.Stops(db,CurrentUser,ct),Url.Action("Index","Drivers")));
        if(!admin&&!operatorDesk&&May(Access.CatalogRead)&&charts.Count==0&&model.Activity==null)
        {
            int inactive=await db.Products.CountAsync(p=>!p.IsActive,ct);
            charts.Add(new("catalog","Danh mục sản phẩm","Sản phẩm theo trạng thái sử dụng trong danh mục.",
                [new("Đang hoạt động",model.ProductCount,Tone:"success"),new("Ngừng hoạt động",inactive,Tone:"muted")],
                Url.Action("Index","Products"),"Sản phẩm",true,"sản phẩm"));
        }
    }

    private static WorkValue[] OrderRows(Dictionary<string,int> counts,bool sale,Func<string?,string?> link)
    {
        var partial=sale?"PREPARING":"PARTIAL";
        return [new("Bản nháp",counts.GetValueOrDefault("NEW"),link("NEW"),"muted"),
                new("Đã duyệt",counts.GetValueOrDefault("APPROVED"),link("APPROVED")),
                new(sale?"Đang chuẩn bị":"Đã nhận một phần",counts.GetValueOrDefault(partial),link(partial),"warning"),
                new("Hoàn tất",counts.GetValueOrDefault("COMPLETED"),link("COMPLETED"),"success"),
                new("Đã hủy",counts.GetValueOrDefault("CANCELLED"),link("CANCELLED"),"danger")];
    }

    private async Task AddRequestWork(List<WorkChart> charts,IQueryable<DepartmentRequest> work,int? warehouseId,CancellationToken ct)
    {
        string? Queue(string? status=null)=>Url.Action("Index","DepartmentRequests",new{warehouseId,work=true,status});
        var states=await work.GroupBy(r=>r.Status).Select(g=>new{Status=g.Key,N=g.Count()}).ToDictionaryAsync(x=>x.Status,x=>x.N,ct);
        var items=new List<WorkValue>();
        void Add(string state,string label,string tone="info")
        {
            items.Add(new(label,states.GetValueOrDefault(state),Queue(state),tone));
            states.Remove(state);
        }
        if(May(Access.DepartmentApprove)||states.ContainsKey("SUBMITTED"))
        {
            var midnight=WarehouseTime.StartUtc(WarehouseTime.Today);
            var yesterday=midnight.AddDays(-1);
            var submissions=db.DepartmentRequestEvents.Where(e=>e.Action=="SUBMIT"||e.Action=="SUBMITTED")
                .GroupBy(e=>e.RequestId).Select(g=>new{Id=g.Key,Last=g.Max(x=>(DateTime?)x.CreatedAt)});
            var sent=from r in work.Where(r=>r.Status=="SUBMITTED")
                     join s in submissions on r.RequestId equals s.Id into times
                     from t in times.DefaultIfEmpty()
                     select t.Last??r.CreatedAt;
            var age=await sent.GroupBy(t=>t>=midnight?0:t>=yesterday?1:2)
                .Select(g=>new{Key=g.Key,N=g.Count()}).ToDictionaryAsync(x=>x.Key,x=>x.N,ct);
            charts.Add(new("review-age","Chờ tôi duyệt","Tính từ lần gửi gần nhất, theo ngày Việt Nam. Không tính phiếu tự lập.",
                [new("Từ 2 ngày trở lên",age.GetValueOrDefault(2),Tone:"danger"),new("Hôm qua",age.GetValueOrDefault(1),Tone:"warning"),
                 new("Hôm nay",age.GetValueOrDefault(0),Tone:"info")],Queue("SUBMITTED"),"Mở hàng đợi",true));
            states.Remove("SUBMITTED");
        }
        if(May(Access.DepartmentWarehouseApprove)||states.ContainsKey("DEPARTMENT_APPROVED"))
            Add("DEPARTMENT_APPROVED","Chờ duyệt kho","warning");
        if(May(Access.DepartmentIssue))
        {
            Add("APPROVED","Chờ cấp lần đầu");
            Add("PARTIALLY_ISSUED","Đã cấp một phần","warning");
        }
        if(May(Access.DepartmentCreate)||states.ContainsKey("DRAFT"))Add("DRAFT","Cần sửa và gửi lại","warning");
        if(states.Count!=0||May(Access.DepartmentCreate)||May(Access.DepartmentWarehouseApprove))
            items.Add(new(May(Access.DepartmentWarehouseApprove)?"Bàn giao và đối soát":"Cần xác nhận đã nhận",
                states.Values.Sum(),states.Count==1?Queue(states.Keys.First()):Queue(),"success"));
        if(items.Count>0)
            charts.Add(new("request-tasks",May(Access.DepartmentIssue)?"Công việc xuất nội bộ":"Việc của tôi",
                "Các yêu cầu cần bạn xử lý ở thời điểm hiện tại.",items,Queue(),"Xem công việc"));
    }

    private async Task AddAuditCharts(List<WorkChart> charts,int[] stores,CancellationToken ct)
    {
        var start=WarehouseTime.StartUtc(WarehouseTime.Today.AddDays(-29));
        var end=WarehouseTime.EndUtc(WarehouseTime.Today);
        var postings=await db.StockHistory.Where(h=>stores.Contains(h.WarehouseId)&&h.ChangedAt>=start&&h.ChangedAt<end)
            .GroupBy(h=>h.ChangeType=="IMPORT_QUARANTINE"?"IMPORT":h.ChangeType)
            .Select(g=>new{Kind=g.Key,N=g.Select(x=>x.PostingId).Distinct().Count()}).ToListAsync(ct);
        var rows=postings.OrderByDescending(g=>g.N).Select(g=>new WorkValue(HistoryList.Label(g.Kind),g.N)).ToList();
        charts.Add(new("book-volume","Ghi sổ trong 30 ngày","Đếm lượt theo nghiệp vụ trong sổ được phép đối chiếu.",rows));
        if(!await db.Database.SqlQueryRaw<int>("SELECT 1 AS Value WHERE OBJECT_ID('dbo.BookClosings') IS NOT NULL").AnyAsync(ct))return;
        var corrections=await db.Database.SqlQueryRaw<int>("SELECT WarehouseId AS Value FROM dbo.BookCorrections c WHERE NOT EXISTS(SELECT 1 FROM dbo.StockPostings p WHERE p.AdjustmentId=c.DocumentId)")
            .Where(id=>stores.Contains(id)).GroupBy(id=>id).Select(g=>new{Id=g.Key,N=g.Count()}).ToDictionaryAsync(x=>x.Id,x=>x.N,ct);
        var names=await db.Warehouses.Where(w=>stores.Contains(w.WarehouseId)).OrderBy(w=>w.WarehouseCode)
            .Select(w=>new {w.WarehouseId,w.WarehouseName}).ToArrayAsync(ct);
        var pending=names.Select(w=>new WorkValue(w.WarehouseName,corrections.GetValueOrDefault(w.WarehouseId),
            Url.Action("Index","Books",new{warehouseId=w.WarehouseId}),"warning")).ToList();
        charts.Add(new("corrections","Điều chỉnh chờ ghi sổ","Chọn kho để mở đúng sổ đối soát.",pending));
    }
}
