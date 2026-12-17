using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
namespace QuanLyKho.Data;
public sealed record CodeDefinition(string Prefix,string Table,string Column,string Key,bool Dated);
public sealed class CodeGenerator(WarehouseDbContext db) {
 public static readonly IReadOnlyDictionary<string,CodeDefinition> Definitions=new Dictionary<string,CodeDefinition>{
["PO"]=new("DM","PurchaseOrders","OrderCode","PurchaseOrderId",true),
["SO"]=new("DB","SalesOrders","OrderCode","SalesOrderId",true),
["IN"]=new("PN","ImportReceipts","ImportCode","ImportId",true),
["OUT"]=new("PX","ExportReceipts","ExportCode","ExportId",true),
["DEL"]=new("GH","Deliveries","DeliveryCode","DeliveryId",true),
["TR"]=new("CK","StockTransfers","TransferCode","TransferId",true),
["COUNT"]=new("KK","StockChecks","CheckCode","StockCheckId",true),
["ADJ"]=new("DC","StockAdjustments","AdjustmentCode","AdjustmentId",true),
["CR"]=new("TK","SalesReturns","ReturnCode","SalesReturnId",true),
["SR"]=new("TN","PurchaseReturns","ReturnCode","PurchaseReturnId",true),
["PRODUCT"]=new("SP","Products","ProductCode","ProductId",false),
["CUSTOMER"]=new("KH","Customers","CustomerCode","CustomerId",false),
["SUPPLIER"]=new("NCC","Suppliers","SupplierCode","SupplierId",false),
["WH"]=new("KHO","Warehouses","WarehouseCode","WarehouseId",false),
["SHELF"]=new("KE","WarehouseShelves","ShelfCode","ShelfId",false),
["LOC"]=new("VT","WarehouseLocations","LocationCode","LocationId",false),
["EMP"]=new("NV","Employees","EmployeeCode","EmployeeId",false)
 };
 private async Task<object?> ScalarAsync(string sql,object? value,CancellationToken ct){
 var c=db.Database.GetDbConnection();bool opened=c.State!=ConnectionState.Open;if(opened)await c.OpenAsync(ct);
 try {await using var cmd=c.CreateCommand();cmd.CommandText=sql;cmd.Transaction=db.Database.CurrentTransaction?.GetDbTransaction();
 if(value is not null){var p=cmd.CreateParameter();p.ParameterName="@value";p.Value=value;cmd.Parameters.Add(p);}return await cmd.ExecuteScalarAsync(ct);}
 finally{if(opened)await c.CloseAsync();}}
 public async Task<string> NextAsync(string kind,CancellationToken ct){
 var d=Definitions[kind];
 for(int i=0;i<1000;i++){long n=Convert.ToInt64(await ScalarAsync("SELECT NEXT VALUE FOR dbo.Seq_Code_"+kind,null,ct));
 string code=d.Prefix+"-"+(d.Dated?WarehouseTime.Today.ToString("yyyyMMdd")+"-":"")+n.ToString("D6");
 if(Convert.ToInt32(await ScalarAsync($"SELECT COUNT(*) FROM dbo.[{d.Table}] WHERE [{d.Column}]=@value",code,ct))==0)return code;}
 throw new InvalidOperationException("Không thể cấp mã mới.");}
 public async Task<string?> ExistingAsync(string kind,int id,CancellationToken ct){var d=Definitions[kind];return await ScalarAsync($"SELECT [{d.Column}] FROM dbo.[{d.Table}] WHERE [{d.Key}]=@value",id,ct) as string;}
 public async Task<string?> EmployeeForUserAsync(int id,CancellationToken ct)=> await ScalarAsync("SELECT e.EmployeeCode FROM dbo.Employees e JOIN dbo.Users u ON u.EmployeeId=e.EmployeeId WHERE u.UserId=@value",id,ct) as string;
}
