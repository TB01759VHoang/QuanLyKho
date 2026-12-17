using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed record LowStockRow(int WarehouseId, int ProductId, string Warehouse, string Product, decimal Quantity, decimal Minimum);
public sealed record PendingDocument(string Controller, int Id, string Code, string Warehouse, string Status);
public sealed record DashboardModel(int? WarehouseId, IReadOnlyList<SelectListItem> Warehouses,
    int ProductCount, int WarehouseCount, int PendingImports, int PendingExports,
    IReadOnlyList<LowStockRow> LowStock, IReadOnlyList<PendingDocument> Documents,
    bool ShowRequests, int RequestCount, IReadOnlyList<PendingDocument> RequestTasks)
{
    public Dictionary<string,int> RequestsByStatus {get;init;} = [];
    public StockActivity? Activity {get;init;}
    public List<WorkChart> Charts {get;}=[];
    public string Heading {get;set;}="Tổng quan kho";
    public string RequestTitle {get;set;}="Yêu cầu nội bộ";
}

public sealed record WorkValue(string Label,int Count,string? Link=null,string Tone="info");
public sealed record WorkChart(string Key,string Title,string Caption,IReadOnlyList<WorkValue> Rows,
    string? Link=null,string LinkLabel="Xem danh sách",bool Ring=false,string Unit="phiếu");

public sealed record DailyPosting(DateTime LocalDay,string Kind,int Count);
public sealed record MovementDay(DateOnly Date,int Incoming,int Outgoing);
public sealed record StockActivity(MovementDay[] Days,Dictionary<string,int> Totals)
{
    public static StockActivity Build(DateOnly today,int days,IEnumerable<DailyPosting> entries)
    {
        var byDay=entries.ToLookup(x=>DateOnly.FromDateTime(x.LocalDay));
        var totals=new Dictionary<string,int>();
        var series=new MovementDay[days];
        int incoming=0,outgoing=0;
        for(int i=0;i<days;i++)
        {
            var day=today.AddDays(i+1-days);
            foreach(var row in byDay[day])
            {
                totals[row.Kind]=totals.GetValueOrDefault(row.Kind)+row.Count;
                if(row.Kind=="IMPORT")incoming+=row.Count;
                if(row.Kind is "EXPORT" or "DEPARTMENT_ISSUE")outgoing+=row.Count;
            }
            series[i]=new MovementDay(day,incoming,outgoing);
        }
        return new StockActivity(series,totals);
    }
}

