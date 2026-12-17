using System.Data;
using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;

namespace QuanLyKho.Controllers;

[Authorize(Policy=Access.CatalogRead)]
public sealed partial class SuppliersController(WarehouseDbContext db) : Controller
{
    [HttpGet]
    public async Task<IActionResult> Index(string? search,int? groupId,string? status,string? origin,int page=1,CancellationToken ct=default)
    {
        search=search?.Trim(); if(search?.Length>150)search=search[..150];
        var query=db.Suppliers.AsNoTracking();
        if(!string.IsNullOrEmpty(search))query=query.Where(s=>s.SupplierCode.Contains(search)||s.SupplierName.Contains(search)||(s.TaxCode!=null&&s.TaxCode.Contains(search))||(s.Phone!=null&&s.Phone.Contains(search)));
        if(groupId.HasValue)query=query.Where(s=>s.SupplierGroupId==groupId);
        if(status is "active" or "inactive")query=query.Where(s=>s.IsActive==(status=="active")); else status=null;
        if(origin is "DOMESTIC" or "IMPORTED" or "UNKNOWN")query=query.Where(s=>db.ProductSuppliers.Any(ps=>ps.SupplierId==s.SupplierId&&ps.IsActive&&db.Products.Any(p=>p.ProductId==ps.ProductId&&p.OriginType==origin))); else origin=null;
        int total=await query.CountAsync(ct),pages=Math.Max(1,(int)Math.Ceiling(total/20d)); page=Math.Clamp(page,1,pages);
        var rows=await query.OrderBy(s=>s.SupplierCode).Skip((page-1)*20).Take(20).Select(s=>new SupplierListRow(s.SupplierId,s.SupplierCode,s.SupplierName,db.SupplierGroups.Where(g=>g.SupplierGroupId==s.SupplierGroupId).Select(g=>g.GroupName).FirstOrDefault(),s.Phone,s.Email,s.IsActive,db.ProductSuppliers.Count(p=>p.SupplierId==s.SupplierId&&p.IsActive))).ToListAsync(ct);
        return View(new SupplierList(search,groupId,status,origin,page,pages,total,rows,await db.SupplierGroups.OrderBy(g=>g.GroupName).ToListAsync(ct)));
    }

    [HttpGet]
    public async Task<IActionResult> Details(int id,string tab="overview",string? origin=null,int historyPage=1,CancellationToken ct=default)
    {
        var s=await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(x=>x.SupplierId==id,ct); if(s is null)return NotFound();
        if(tab is not ("overview" or "contacts" or "products" or "history"))tab="overview";
        if(origin is not ("DOMESTIC" or "IMPORTED" or "UNKNOWN"))origin=null;
        var offers=from link in db.ProductSuppliers.AsNoTracking().Where(x=>x.SupplierId==id)
                   join p in db.Products on link.ProductId equals p.ProductId join u in db.Units on p.UnitId equals u.UnitId
                   where origin==null||p.OriginType==origin orderby p.ProductCode
                   select new SupplierOfferRow(link,p.ProductCode,p.ProductName,u.UnitName,p.OriginType,p.CountryOfOrigin);
        var offerRows=await offers.ToListAsync(ct);
        if(!Access.Can(User,Access.ViewPrices))foreach(var offer in offerRows)offer.Offer.PurchasePrice=null;
        List<SupplierHistoryRow> history=[]; bool more=false;historyPage=Math.Clamp(historyPage,1,100000);
        if(tab=="history"&&Access.Can(User,Access.PurchaseRead))
        {
            bool prices=Access.Can(User,Access.ViewPrices);int[] scope=Access.AssignedWarehouses(User);
            var rows=db.Database.SqlQuery<SupplierHistoryData>($"""
                SELECT o.PurchaseOrderId AS Id,o.OrderCode AS Code,CAST('Đơn mua' AS nvarchar(30)) AS Type,CAST('Purchases' AS varchar(20)) AS Controller,CAST(o.OrderDate AS datetime2) AS Date,o.Status,o.WarehouseId,w.WarehouseName AS Warehouse,
                CASE WHEN {prices}=1 THEN (SELECT SUM(CAST(d.Quantity/COALESCE(d.UnitFactor,1)*d.UnitPrice AS decimal(38,2))) FROM dbo.PurchaseOrderDetails d WHERE d.PurchaseOrderId=o.PurchaseOrderId) ELSE NULL END AS Amount
                FROM dbo.PurchaseOrders o JOIN dbo.Warehouses w ON w.WarehouseId=o.WarehouseId WHERE o.SupplierId={id}
                UNION ALL
                SELECT r.ImportId,r.ImportCode,N'Nhập kho','Imports',r.ImportDate,r.Status,r.WarehouseId,w.WarehouseName,
                CASE WHEN {prices}=1 THEN (SELECT SUM(CAST(a.GoodQuantity/COALESCE(p.UnitFactor,1)*d.UnitCost AS decimal(38,2))) FROM dbo.ReceiptAllocations a JOIN dbo.ImportDetails d ON d.ImportDetailId=a.ImportDetailId LEFT JOIN dbo.PurchaseOrderDetails p ON p.OrderDetailId=d.OrderDetailId WHERE d.ImportId=r.ImportId) ELSE NULL END
                FROM dbo.ImportReceipts r JOIN dbo.Warehouses w ON w.WarehouseId=r.WarehouseId WHERE r.SupplierId={id}
                UNION ALL
                SELECT r.PurchaseReturnId,r.ReturnCode,N'Trả nhà cung cấp','Returns',r.ReturnDate,r.Status,r.WarehouseId,w.WarehouseName,CAST(NULL AS decimal(38,2))
                FROM dbo.PurchaseReturns r JOIN dbo.Warehouses w ON w.WarehouseId=r.WarehouseId WHERE r.SupplierId={id}
                """);
            if(!User.IsInRole(Access.Admin))rows=rows.Where(x=>scope.Contains(x.WarehouseId));
            var data=await rows.OrderByDescending(x=>x.Date).ThenBy(x=>x.Controller).ThenByDescending(x=>x.Id).Skip((historyPage-1)*30).Take(31).ToListAsync(ct);
            more=data.Count>30;history=data.Take(30).Select(x=>new SupplierHistoryRow(x.Id,x.Code,x.Type,x.Controller,x.Date.ToString("dd/MM/yyyy"),x.Status,x.Warehouse,x.Amount)).ToList();
        }
        var banks=Access.Can(User,Access.ManageCatalog)?await db.SupplierBankAccounts.AsNoTracking().Where(x=>x.SupplierId==id).OrderByDescending(x=>x.IsPrimary).ToListAsync(ct):[];
        if(!Access.Can(User,Access.ViewPrices)&&!Access.Can(User,Access.ManageCatalog)){s.CreditLimit=null;s.MinimumOrderValue=null;}
        return View(new SupplierDetail(s,await db.SupplierGroups.Where(g=>g.SupplierGroupId==s.SupplierGroupId).Select(g=>g.GroupName).FirstOrDefaultAsync(ct),await db.SupplierContacts.AsNoTracking().Where(x=>x.SupplierId==id).OrderByDescending(x=>x.IsPrimary).ToListAsync(ct),await db.SupplierAddresses.AsNoTracking().Where(x=>x.SupplierId==id).OrderByDescending(x=>x.IsPrimary).ToListAsync(ct),banks,offerRows,history,tab,origin,historyPage,more));
    }

    [HttpGet,Authorize(Policy=Access.ManageCatalog)]
    public async Task<IActionResult> Edit(int id,CancellationToken ct)
    {
        var s=await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(x=>x.SupplierId==id,ct);if(id!=0&&s is null)return NotFound();
        var form=s is null?new SupplierForm():new SupplierForm{Id=id,Code=s.SupplierCode,Name=s.SupplierName,GroupId=s.SupplierGroupId,LegalName=s.LegalName,TaxCode=s.TaxCode,Phone=s.Phone,Email=s.Email,PaymentTermDays=s.PaymentTermDays,CreditLimit=s.CreditLimit,MinimumOrderValue=s.MinimumOrderValue,DefaultLeadTimeDays=s.DefaultLeadTimeDays,ReturnPolicy=s.ReturnPolicy,WarrantyPolicy=s.WarrantyPolicy,Notes=s.Notes,IsActive=s.IsActive,Version=Convert.ToBase64String(s.RowVersion)};
        return View(await Populate(form,ct));
    }

    [HttpPost,Authorize(Policy=Access.ManageCatalog)]
    public async Task<IActionResult> Edit(int id,SupplierForm form,CancellationToken ct)
    {
        form.Id=id;
        if(form.GroupId.HasValue&&!await db.SupplierGroups.AnyAsync(g=>g.SupplierGroupId==form.GroupId,ct))ModelState.AddModelError(nameof(form.GroupId),"Nhóm NCC không tồn tại.");
        foreach(var value in new[]{form.CreditLimit,form.MinimumOrderValue})if(value.HasValue&&!DocumentRules.IsAmount(value.Value))ModelState.AddModelError("","Giá trị tiền phải là số nguyên không âm.");
        if(!ModelState.IsValid)return View(await Populate(form,ct));
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var s=id==0?new Supplier():await Locked(id,ct);if(s is null)return NotFound();
        if(id!=0&&!VersionMatches(form.Version,s.RowVersion)){ModelState.AddModelError("","Hồ sơ đã thay đổi ở phiên khác. Mở lại trang để tránh ghi đè dữ liệu.");return View(await Populate(form,ct));}
        string? tax=Clean(form.TaxCode)?.ToUpperInvariant();
        if(tax!=null&&await db.Suppliers.AnyAsync(x=>x.SupplierId!=id&&x.TaxCode==tax,ct)){ModelState.AddModelError(nameof(form.TaxCode),"Mã số thuế đã được sử dụng bởi NCC khác.");return View(await Populate(form,ct));}
        s.SupplierCode=form.Code.Trim();s.SupplierName=form.Name.Trim();s.SupplierGroupId=form.GroupId;s.LegalName=Clean(form.LegalName);s.TaxCode=tax;s.Phone=Clean(form.Phone);s.Email=Clean(form.Email);s.PaymentTermDays=form.PaymentTermDays;s.CreditLimit=form.CreditLimit;s.MinimumOrderValue=form.MinimumOrderValue;s.DefaultLeadTimeDays=form.DefaultLeadTimeDays;s.ReturnPolicy=Clean(form.ReturnPolicy);s.WarrantyPolicy=Clean(form.WarrantyPolicy);s.Notes=Clean(form.Notes);s.IsActive=form.IsActive;s.ModifiedAt=DateTime.UtcNow;
        if(id==0)db.Suppliers.Add(s);
        try{await db.SaveChangesAsync(ct);await Audit(s.SupplierId,id==0?"SUPPLIER_CREATE":"SUPPLIER_EDIT","Cập nhật hồ sơ, trạng thái và điều khoản NCC.",ct);await tx.CommitAsync(ct);}
        catch(DbUpdateException e) when(DocumentRules.IsConflict(e)){ModelState.AddModelError("","Dữ liệu đã thay đổi hoặc bị trùng. Kiểm tra và thử lại.");return View(await Populate(form,ct));}
        TempData["Success"]="Đã lưu hồ sơ nhà cung cấp.";
        return id==0?RedirectToAction(nameof(Index),new{search=s.SupplierCode}):RedirectToAction(nameof(Details),new{id});
    }

    [HttpPost,Authorize(Policy=Access.ManageCatalog)]
    public async Task<IActionResult> Group(string? name,CancellationToken ct)
    {
        name=Clean(name);if(name is null||name.Length>80){TempData["Error"]="Tên nhóm cần từ 1 đến 80 ký tự.";return RedirectToAction(nameof(Index));}
        if(!await db.SupplierGroups.AnyAsync(g=>g.GroupName==name,ct)){
            db.SupplierGroups.Add(new SupplierGroup{GroupName=name});try{await db.SaveChangesAsync(ct);}catch(DbUpdateException e)when(DocumentRules.IsConflict(e)){TempData["Error"]="Nhóm đã tồn tại.";}
        }
        return RedirectToAction(nameof(Index));
    }

    private async Task<SupplierForm> Populate(SupplierForm form,CancellationToken ct){form.Groups=await db.SupplierGroups.OrderBy(g=>g.GroupName).Select(g=>new SelectListItem(g.GroupName,g.SupplierGroupId.ToString())).ToListAsync(ct);return form;}
    private Task<Supplier?> Locked(int id,CancellationToken ct)=>db.Suppliers.FromSqlInterpolated($"SELECT * FROM dbo.Suppliers WITH(UPDLOCK,HOLDLOCK) WHERE SupplierId={id}").SingleOrDefaultAsync(ct);
    private static string? Clean(string? value)=>string.IsNullOrWhiteSpace(value)?null:value.Trim();
    private static bool VersionMatches(string? value,byte[] version){if(string.IsNullOrEmpty(value))return false;try{return Convert.FromBase64String(value).SequenceEqual(version);}catch(FormatException){return false;}}
    private Task Audit(int id,string action,string details,CancellationToken ct){int? userId=int.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier),out int n)?n:null;return db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.ActivityLogs(UserId,ActionName,TableName,RecordId,Details) VALUES({userId},{action},'Suppliers',{id.ToString()},{details})",ct);}
}
public sealed class SupplierHistoryData { public int Id {get;set;} public string Code {get;set;}="";public string Type {get;set;}="";public string Controller {get;set;}="";public DateTime Date {get;set;}public string Status {get;set;}="";public int WarehouseId {get;set;}public string Warehouse {get;set;}="";[Precision(38,2)]public decimal? Amount {get;set;} }

