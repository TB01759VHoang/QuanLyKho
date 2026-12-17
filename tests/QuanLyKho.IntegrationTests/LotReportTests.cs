using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Controllers;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotReportTests
{
    public static void Run()
    {
        int passed = 0;
        void Assert(bool ok) { if (!ok) throw new Exception("Lot report regression failed."); }
        void Check(string name, Action test) { test(); Console.WriteLine($"PASS LOT-REPORT-{++passed:D2} {name}"); }
        using var db = new WarehouseDbContext(new DbContextOptionsBuilder<WarehouseDbContext>()
            .UseSqlServer("Server=invalid-report-test;Database=QuanLyKho_Integration_Lots_Reports;Integrated Security=True;TrustServerCertificate=True").Options);
        var user = new ClaimsPrincipal(new ClaimsIdentity([new(Access.WarehouseClaim, "7"),
            new(Access.PermissionClaim, Access.WarehouseRead)], "report-test"));
        var admin = new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role, Access.Admin)], "report-test"));
        DateOnly from = new(2026, 11, 1), to = new(2026, 11, 30);
        Check("historical-period-removes-movements-after-end", () =>
        {
            // Opening 10, sale -4 in November, receipt +100 in December => current 106.
            var row = LotOperationsPlanner.CalculateTurnover([new LotTurnoverSnapshot(1,"A","P",106,96,100,4)],from,to).Single();
            Assert(row.AverageStock == 8m && row.Turnover == .5m && row.Days == 30);
        });
        Check("zero-sales-stock-remains-visible", () =>
        {
            var row = LotOperationsPlanner.CalculateTurnover([new LotTurnoverSnapshot(1,"A","P",10,0,0,0)],from,to).Single();
            Assert(row.AverageStock == 10 && row.Turnover == 0);
        });
        Check("exhausted-products-remain-visible", () =>
        {
            var row = LotOperationsPlanner.CalculateTurnover([new LotTurnoverSnapshot(1,"A","P",0,-10,0,10)],from,to).Single();
            Assert(row.AverageStock == 5 && row.Turnover == 2);
        });
        Check("invalid-reconstructed-stock-is-rejected", () =>
        {
            try { LotOperationsPlanner.CalculateTurnover([new LotTurnoverSnapshot(1,"A","P",0,1,0,1)],from,to); }
            catch (LotOperationsValidationException) { return; }
            throw new Exception("Negative reconstructed stock was accepted.");
        });
        Check("lot-card-includes-opening-cohort-without-fabricated-event", () =>
        {
            LotCardEvent[] events = [new(8,"EXPORT",new(2026,11,2),-2,"A"),new(9,"IMPORT",new(2026,12,1),1,"B")];
            decimal current = 9;
            var rows = LotOperationsPlanner.BuildLotCard(events,current-events.Sum(e=>e.QuantityChange));
            Assert(rows[0].RunningQuantity == 8 && rows[1].RunningQuantity == current);
            Assert(rows.Where(r=>DateOnly.FromDateTime(r.ChangedAt)<=to).Single().RunningQuantity == 8);
        });
        Check("expiry-all-warehouses-is-filtered-in-sql", () =>
        {
            string sql = LotReportQueries.Expiring(db,user,null,30,null,new(2026,12,2)).ToQueryString();
            if (!(sql.Contains("[WarehouseId] = @assigned") && sql.Contains("int = 7") && sql.Contains("AT TIME ZONE")
                && sql.Contains("PolicyApproved=1") && sql.Contains("DATEADD"))) throw new Exception(sql);
        });
        Check("expiry-search-is-parameterized", () =>
        {
            string sql = LotReportQueries.Expiring(db,user,7,0,"x' OR 1=1 --",new(2026,12,2)).ToQueryString();
            Assert(sql.Contains("LIKE @") && sql.Contains("[WarehouseId] ="));
        });
        Check("expiry-explicit-foreign-warehouse-is-rejected-before-sql", () =>
        {
            try { LotReportQueries.Expiring(db,user,8,30,null,new(2026,12,2)); }
            catch (UnauthorizedAccessException) { return; }
            throw new Exception("Foreign warehouse accepted.");
        });
        Check("turnover-query-translates-scoped-temporal-aggregates", () =>
        {
            string sql = LotReportQueries.Turnover(db,user,from,to,null).ToQueryString();
            Assert(sql.Contains("[WarehouseId] = @assigned") && sql.Contains("int = 7") && sql.Contains("[ChangedAt] >=")
                && sql.Contains("[ChangedAt] < ") && !sql.Contains("[ChangedAt] <=")
                && sql.Contains("2026-10-31T17:00:00") && sql.Contains("2026-11-30T17:00:00") && sql.Contains("EXPORT") && sql.Contains("EXISTS"));
        });
        Check("admin-query-has-no-assignment-restriction", () =>
        {
            string sql = LotReportQueries.Turnover(db,admin,from,to,null).ToQueryString();
            Assert(!sql.Contains("[WarehouseId] IN"));
        });
        Check("unassigned-reader-cannot-query-stock-or-history", () =>
        {
            var unassigned = new ClaimsPrincipal(new ClaimsIdentity([new(Access.PermissionClaim,Access.WarehouseRead)],"report-test"));
            string expiry = LotReportQueries.Expiring(db,unassigned,null,30,null,new(2026,12,2)).ToQueryString();
            string turnover = LotReportQueries.Turnover(db,unassigned,from,to,null).ToQueryString();
            Assert(expiry.Contains("0 = 1") && turnover.Contains("0 = 1"));
        });
        Check("every-turnover-subquery-is-warehouse-scoped", () =>
        {
            string sql = LotReportQueries.Turnover(db,user,from,to,null).ToQueryString();
            Assert(System.Text.RegularExpressions.Regex.Matches(sql,@"\[WarehouseId\] = @assigned").Count >= 6);
        });
        Check("controller-rejects-foreign-warehouse-before-reading", () =>
        {
            var controller = new InventoryController(db) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user } } };
            Assert(controller.LotExpiry(8).GetAwaiter().GetResult() is ForbidResult);
            Assert(controller.LotCard(8,1,1,1).GetAwaiter().GetResult() is ForbidResult);
        });
        Check("controller-rejects-invalid-filters-before-reading", () =>
        {
            var controller = new InventoryController(db) { ControllerContext = new() { HttpContext = new DefaultHttpContext { User = user } } };
            Assert(controller.LotExpiry(7,-1).GetAwaiter().GetResult() is BadRequestObjectResult);
            Assert(controller.LotCard(7,1,1,1,to,from).GetAwaiter().GetResult() is BadRequestObjectResult);
            Assert(controller.Turnover(to,from).GetAwaiter().GetResult() is BadRequestObjectResult);
        });
        Assert(db.Database.GetDbConnection().State == System.Data.ConnectionState.Closed);
        Console.WriteLine($"Lot report regression: {passed}/{passed}. SQL translation and offline logic only; no live SQL or browser.");
    }
}
