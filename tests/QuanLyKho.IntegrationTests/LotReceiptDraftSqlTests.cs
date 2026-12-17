using System.Security.Claims;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.IntegrationTests;

internal static class LotReceiptDraftSqlTests
{
    public static async Task<int> RunAsync()
    {
        string? connection=Environment.GetEnvironmentVariable("ConnectionStrings__DefaultConnection");
        if(string.IsNullOrWhiteSpace(connection) || !new SqlConnectionStringBuilder(connection).InitialCatalog
            .StartsWith("QuanLyKho_Integration_Lots_",StringComparison.Ordinal))
        {Console.Error.WriteLine("Provide a dedicated lot integration connection with fixture R2 and migration 014 applied twice.");return 2;}
        var options=new DbContextOptionsBuilder<WarehouseDbContext>().UseSqlServer(connection).Options;
        await using var db=new WarehouseDbContext(options);
        if(!await db.Database.SqlQuery<bool>($"SELECT CAST(CASE WHEN OBJECT_ID('dbo.LotReceiptDraftLines','U') IS NULL THEN 0 ELSE 1 END AS bit) AS Value").SingleAsync())
            throw new Exception("Migration 014 required. No fixture has been inserted.");
        string suffix=Guid.NewGuid().ToString("N")[..12];
        int import,detail,check,employee,warehouse,orderLine;
        await using(var sql=new SqlConnection(connection))
        {
            await sql.OpenAsync();
            await using var command=sql.CreateCommand();
            command.Parameters.AddWithValue("@code","LD-"+suffix);
            command.CommandText="""
                SET XACT_ABORT ON; BEGIN TRANSACTION;
                DECLARE @w int=(SELECT WarehouseId FROM dbo.Warehouses WHERE WarehouseCode='QA-A'),
                    @e int=(SELECT EmployeeId FROM dbo.Employees WHERE EmployeeCode='QA-MANAGER'),
                    @p int=(SELECT ProductId FROM dbo.Products WHERE ProductCode='QA-PROD'),
                    @s int=(SELECT SupplierId FROM dbo.Suppliers WHERE SupplierCode='LOT-SUP'),@l int,@q int,@o int,@ol int,@i int,@d int,@c int;
                SELECT @l=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A1';
                SELECT @q=LocationId FROM dbo.WarehouseLocations WHERE WarehouseId=@w AND LocationCode='QA-A-Q';
                IF @w IS NULL OR @e IS NULL OR @p IS NULL OR @s IS NULL OR @l IS NULL OR @q IS NULL
                    OR NOT EXISTS(SELECT 1 FROM dbo.ProductLotSettings WHERE ProductId=@p AND TrackingEnabled=0)
                    THROW 52940,'R2 fixture and disabled product policy required.',1;
                INSERT dbo.PurchaseOrders(OrderCode,SupplierId,WarehouseId,Status) VALUES(@code,@s,@w,'APPROVED'); SET @o=SCOPE_IDENTITY();
                INSERT dbo.PurchaseOrderDetails(PurchaseOrderId,ProductId,Quantity,UnitPrice) VALUES(@o,@p,10,100); SET @ol=SCOPE_IDENTITY();
                INSERT dbo.ImportReceipts(ImportCode,PurchaseOrderId,WarehouseId,SupplierId,CreatedBy,Status) VALUES(@code,@o,@w,@s,@e,'CHECKING'); SET @i=SCOPE_IDENTITY();
                INSERT dbo.ImportDetails(ImportId,PurchaseOrderId,OrderDetailId,WarehouseId,LocationId,ProductId,Quantity,UnitCost)
                    VALUES(@i,@o,@ol,@w,@l,@p,10,100); SET @d=SCOPE_IDENTITY();
                INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES(@i,@e,'PARTIAL'); SET @c=SCOPE_IDENTITY();
                INSERT dbo.ImportCheckDetails(ImportCheckId,ImportId,ImportDetailId,GoodQuantity,BadQuantity,QuarantineLocationId) VALUES(@c,@i,@d,9,1,@q);
                COMMIT; SELECT @i,@d,@c,@e,@w,@ol;
                """;
            await using var reader=await command.ExecuteReaderAsync();
            if(!await reader.ReadAsync())throw new Exception("Fixture returned no identifiers.");
            import=reader.GetInt32(0);detail=reader.GetInt32(1);check=reader.GetInt32(2);
            employee=reader.GetInt32(3);warehouse=reader.GetInt32(4);orderLine=reader.GetInt32(5);
        }
        Console.WriteLine($"Draft SQL fixture: {suffix}; ImportId={import}; ImportCheckId={check}. Kept for evidence.");
        var user=new ClaimsPrincipal(new ClaimsIdentity([new(ClaimTypes.Role,Access.Admin),new(Access.EmployeeClaim,employee.ToString())],"test"));
        LotReceiptInput[] rows=[new(detail,"LD-A-"+suffix,new(2026,1,1),new(2027,1,1),6,0),
            new(detail,"LD-B-"+suffix,new(2026,1,1),new(2027,1,1),3,1)];
        async Task<LotReceiptDraftResult> Save(Guid request,int revision,int inspection,LotReceiptInput[]? input=null,ClaimsPrincipal? principal=null)
        {
            await using var context=new WarehouseDbContext(options);
            return await new LotReceiptDraftService(context).SaveAsync(principal??user,request,import,revision,inspection,input??rows,default);
        }
        int passed=0;
        void Pass(string name){Console.WriteLine($"PASS LOT-DRAFT-SQL-{++passed:D2} {name}");}
        void Assert(bool value){if(!value)throw new Exception("Draft SQL assertion failed.");}
        async Task Reject(string code,Guid id,int revision,int inspection,LotReceiptInput[]? input=null)
        {
            try{await Save(id,revision,inspection,input);}
            catch(LotReceiptValidationException error)when(error.Code==code)
            {Assert(!await db.Database.SqlQuery<bool>($"SELECT CAST(CASE WHEN EXISTS(SELECT 1 FROM dbo.LotReceiptDrafts WHERE RequestId={id}) THEN 1 ELSE 0 END AS bit) AS Value").SingleAsync());return;}
            throw new Exception("Expected "+code);
        }
        async Task<string> Stock()=>await db.Database.SqlQuery<string>($"""
            SELECT (SELECT WarehouseId,LocationId,ProductId,Quantity,UpdatedAt FROM dbo.Stock ORDER BY WarehouseId,LocationId,ProductId FOR JSON PATH)
                +(SELECT WarehouseId,LocationId,ProductId,LotId,Quantity,CONVERT(varchar(18),CONVERT(binary(8),Version),1) AS Version FROM dbo.StockLotBalances ORDER BY WarehouseId,LocationId,ProductId,LotId FOR JSON PATH)
                +(SELECT PostingId,RequestId FROM dbo.StockPostings ORDER BY PostingId FOR JSON PATH) AS Value
            """).SingleAsync();
        string before=await Stock();
        Guid first=Guid.NewGuid();
        var result=await Save(first,0,check);Assert(result.Revision==1&&!result.AlreadySaved);
        Assert(await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.LotReceiptDraftLines WHERE RequestId={first}").SingleAsync()==2);
        Assert(await db.Database.SqlQuery<decimal>($"SELECT SUM(GoodQuantity+BadQuantity) AS Value FROM dbo.LotReceiptDraftLines WHERE RequestId={first}").SingleAsync()==10);
        Pass("first-save-two-lots-base-quantity-conserved");
        Assert(await db.Database.SqlQuery<decimal>($"SELECT SUM(GoodQuantity) AS Value FROM dbo.LotReceiptDraftLines WHERE RequestId={first}").SingleAsync()==9
            &&await db.Database.SqlQuery<decimal>($"SELECT SUM(BadQuantity) AS Value FROM dbo.LotReceiptDraftLines WHERE RequestId={first}").SingleAsync()==1
            &&await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS Value FROM dbo.LotReceiptDraftLines l JOIN dbo.WarehouseLocations q ON q.LocationId=l.QuarantineLocationId AND q.WarehouseId=l.WarehouseId WHERE l.RequestId={first} AND l.BadQuantity>0 AND q.IsActive=1 AND q.IsQuarantine=1 AND l.ApprovedUnitPrice=100 AND l.UnitFactor=1").SingleAsync()==1);
        Pass("quality-quarantine-and-approved-price-persisted");
        result=await Save(first,0,check,rows.Reverse().ToArray());Assert(result.AlreadySaved&&result.Revision==1);
        Pass("reordered-replay-returns-same-revision");
        try{await Save(first,0,check,[rows[0]with{GoodQuantity=5},rows[1]]);throw new Exception("Reuse accepted.");}
        catch(LotReceiptValidationException error)when(error.Code=="REQUEST_REUSE"){}
        Pass("changed-request-payload-rejected");
        await Reject("STALE_REVISION",Guid.NewGuid(),0,check);Pass("stale-revision-no-header-created");
        var foreignUser=new ClaimsPrincipal(new ClaimsIdentity([new(Access.EmployeeClaim,employee.ToString()),
            new(Access.PermissionClaim,Access.PurchaseRead),new(Access.PermissionClaim,Access.Inspect),new(Access.WarehouseClaim,"0")],"test"));
        try{await Save(Guid.NewGuid(),1,check,principal:foreignUser);throw new Exception("Foreign warehouse accepted.");}
        catch(UnauthorizedAccessException){}
        Pass("foreign-warehouse-request-rejected");
        result=await Save(Guid.NewGuid(),1,check);Assert(result.Revision==2);Pass("next-revision-appends-history");
        async Task<string> Race(){try{await Save(Guid.NewGuid(),2,check);return "saved";}
            catch(LotReceiptValidationException error)when(error.Code=="STALE_REVISION"){return "stale";}}
        var race=await Task.WhenAll(Race(),Race());Assert(race.Count(row=>row=="saved")==1&&race.Count(row=>row=="stale")==1);
        Pass("two-contexts-same-revision-only-one-save");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.ImportChecks(ImportId,CheckedBy,Result) VALUES({import},{employee},'PARTIAL')");
        await Reject("STALE_INSPECTION",Guid.NewGuid(),3,check);Pass("new-inspection-invalidates-new-save");
        // Existing Edit deletes inspections and replaces detail IDs; the audit must not block it.
        await db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.ImportCheckDetails WHERE ImportId={import}; DELETE dbo.ImportChecks WHERE ImportId={import}; DELETE dbo.ImportDetails WHERE ImportId={import}");
        result=await Save(first,0,check);Assert(result.AlreadySaved&&result.Revision==1);Pass("source-edit-preserves-audit-and-replay");
        Assert(before==await Stock());Pass("drafts-do-not-change-stock-lot-balances-or-postings");
        Console.WriteLine($"Draft SQL adapter tests: {passed}/{passed}. No HTTP/UI, posting or T01-T11 acceptance claims.");
        return 0;
    }
}
