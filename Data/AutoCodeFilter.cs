using Microsoft.AspNetCore.Mvc.Filters;
namespace QuanLyKho.Data;
public sealed class AutoCodeFilter(CodeGenerator codes):IAsyncActionFilter{
 public async Task OnActionExecutionAsync(ActionExecutingContext c,ActionExecutionDelegate next){
 if(!HttpMethods.IsPost(c.HttpContext.Request.Method)){await next();return;}
 string controller=c.RouteData.Values["controller"]?.ToString()??"",action=c.RouteData.Values["action"]?.ToString()??"";
 var a=c.ActionArguments;string routeKind=a.TryGetValue("kind",out var rk)?rk as string??"":"";int id=a.TryGetValue("id",out var raw)&&raw is int n?n:0;
 string? kind=(controller,action) switch{
 ("Purchases","Create" or "Edit")=>"PO",("Sales","Create" or "Edit")=>"SO",("Imports","Create" or "Edit")=>"IN",("Exports","Create" or "Edit")=>"OUT",
 ("Transfers","Create" or "Edit")=>"TR",("Counts","Create")=>"COUNT",("Deliveries","Create")=>"DEL",
 ("Returns","Create" or "Edit")=>routeKind=="supplier"?"SR":"CR",
 ("Products","Edit")=>"PRODUCT",("Suppliers","Edit")=>"SUPPLIER",("Partners","Edit")=>routeKind=="suppliers"?"SUPPLIER":"CUSTOMER",
 ("Warehouses","Edit")=>"WH",("Warehouses","Location")=>"LOC",("Warehouses","Shelf")=>"SHELF",("Administration","Account")=>"EMP",_=>null};
 if(kind is null){await next();return;}
 if(kind=="SHELF")id=a.TryGetValue("shelfId",out var shelf)&&shelf is int sn?sn:0;
 var ct=c.HttpContext.RequestAborted;
 string? value=id>0?(kind=="EMP"?await codes.EmployeeForUserAsync(id,ct):await codes.ExistingAsync(kind,id,ct)):await codes.NextAsync(kind,ct);
 if(value is not null){string property=kind=="EMP"?"EmployeeCode":"Code";
 foreach(var input in a.Values.Where(v=>v is not null).ToArray()){var field=input!.GetType().GetProperty(property);if(field?.CanWrite==true&&field.PropertyType==typeof(string))field.SetValue(input,value);}
 if(kind=="SHELF")a["code"]=value;
 foreach(string key in c.ModelState.Keys.Where(k=>k.Equals(property,StringComparison.OrdinalIgnoreCase)||k.EndsWith("."+property,StringComparison.OrdinalIgnoreCase)).ToArray())c.ModelState.Remove(key);
 }await next();}}

