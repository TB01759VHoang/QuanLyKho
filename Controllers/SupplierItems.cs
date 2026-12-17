using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;
namespace QuanLyKho.Controllers;

public sealed partial class SuppliersController
{
    private static bool ItemKind(string kind)=>kind is "contact" or "address" or "bank" or "product";
    private static string ItemTab(string kind)=>kind=="product"?"products":"contacts";

    [HttpGet,Authorize(Policy=Access.ManageCatalog)]
    public async Task<IActionResult> Item(int supplierId,string kind,int id=0,CancellationToken ct=default)
    {
        if(!ItemKind(kind))return NotFound();if(kind=="product"&&!Access.Can(User,Access.ViewPrices))return Forbid();
        var s=await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(x=>x.SupplierId==supplierId,ct);if(s is null)return NotFound();
        var f=new SupplierItemForm{SupplierId=supplierId,Id=id,Kind=kind,SupplierName=s.SupplierName,Version=Convert.ToBase64String(s.RowVersion),LeadTimeDays=s.DefaultLeadTimeDays};
        if(id!=0)switch(kind){
            case "contact":var c=await db.SupplierContacts.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.SupplierContactId==id,ct);if(c is null)return NotFound();f.ContactName=c.ContactName;f.Phone=c.Phone;f.Email=c.Email;f.Position=c.Position;f.IsPrimary=c.IsPrimary;break;
            case "address":var a=await db.SupplierAddresses.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.SupplierAddressId==id,ct);if(a is null)return NotFound();f.Address=a.Address;f.AddressType=a.AddressType;f.IsPrimary=a.IsPrimary;break;
            case "bank":var b=await db.SupplierBankAccounts.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.SupplierBankAccountId==id,ct);if(b is null)return NotFound();f.BankName=b.BankName;f.Branch=b.Branch;f.AccountNumber=b.AccountNumber;f.AccountHolder=b.AccountHolder;f.IsPrimary=b.IsPrimary;break;
            case "product":var p=await db.ProductSuppliers.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.ProductId==id,ct);if(p is null)return NotFound();f.ProductId=p.ProductId;f.SupplierProductCode=p.SupplierProductCode;f.PurchasePrice=p.PurchasePrice;f.MinOrderQuantity=p.MinOrderQuantity;f.OrderMultiple=p.OrderMultiple;f.LeadTimeDays=p.LeadTimeDays;f.ValidFrom=p.ValidFrom;f.ValidTo=p.ValidTo;f.IsActive=p.IsActive;break;
        }
        return View(await PopulateItem(f,ct));
    }

    [HttpPost,Authorize(Policy=Access.ManageCatalog)]
    public async Task<IActionResult> Item(int supplierId,string kind,int id,SupplierItemForm f,CancellationToken ct)
    {
        if(!ItemKind(kind))return NotFound();if(kind=="product"&&!Access.Can(User,Access.ViewPrices))return Forbid();
        f.Id=id;f.Kind=kind;f.SupplierId=supplierId;
        var supplier=await db.Suppliers.AsNoTracking().SingleOrDefaultAsync(x=>x.SupplierId==supplierId,ct);if(supplier is null)return NotFound();f.SupplierName=supplier.SupplierName;
        if(kind=="contact"&&string.IsNullOrWhiteSpace(f.ContactName))ModelState.AddModelError(nameof(f.ContactName),"Nhập họ tên người liên hệ.");
        if(kind=="address"){
            if(string.IsNullOrWhiteSpace(f.Address))ModelState.AddModelError(nameof(f.Address),"Nhập địa chỉ.");
            if(f.AddressType is not ("OFFICE" or "WAREHOUSE" or "INVOICE" or "RETURN"))ModelState.AddModelError(nameof(f.AddressType),"Chọn loại địa chỉ hợp lệ.");
        }
        if(kind=="bank"){
            if(string.IsNullOrWhiteSpace(f.BankName))ModelState.AddModelError(nameof(f.BankName),"Nhập tên ngân hàng.");
            if(string.IsNullOrWhiteSpace(f.AccountNumber))ModelState.AddModelError(nameof(f.AccountNumber),"Nhập số tài khoản.");
            if(string.IsNullOrWhiteSpace(f.AccountHolder))ModelState.AddModelError(nameof(f.AccountHolder),"Nhập tên chủ tài khoản.");
        }
        if(kind=="product"){
            if(id>0)f.ProductId=id;
            if(!await db.Products.AnyAsync(p=>p.ProductId==f.ProductId&&(p.IsActive||id>0),ct))ModelState.AddModelError(nameof(f.ProductId),"Chọn sản phẩm đang hoạt động.");
            if(id==0&&await db.ProductSuppliers.AnyAsync(p=>p.SupplierId==supplierId&&p.ProductId==f.ProductId,ct))ModelState.AddModelError(nameof(f.ProductId),"Mặt hàng đã có trong danh sách NCC. Hãy sửa thỏa thuận hiện có.");
            if(f.PurchasePrice.HasValue&&!DocumentRules.IsAmount(f.PurchasePrice.Value)||!DocumentRules.IsAmount(f.MinOrderQuantity)||!DocumentRules.IsAmount(f.OrderMultiple))ModelState.AddModelError("","Giá và số lượng phải là số nguyên hợp lệ.");
            if(f.ValidTo.HasValue&&(!f.ValidFrom.HasValue||f.ValidTo<f.ValidFrom))ModelState.AddModelError(nameof(f.ValidTo),"Ngày hết hạn phải từ ngày có hiệu lực trở đi.");
        }
        if(!ModelState.IsValid)return View(await PopulateItem(f,ct));
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var s=await Locked(supplierId,ct);if(s is null)return NotFound();
        if(!VersionMatches(f.Version,s.RowVersion)){ModelState.AddModelError("","Hồ sơ NCC đã thay đổi. Mở lại trang trước khi lưu.");return View(await PopulateItem(f,ct));}
        switch(kind){
            case "contact":
                var c=id==0?new SupplierContact{SupplierId=supplierId}:await db.SupplierContacts.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.SupplierContactId==id,ct);if(c is null)return NotFound();
                if(f.IsPrimary)await db.SupplierContacts.Where(x=>x.SupplierId==supplierId&&x.SupplierContactId!=id&&x.IsPrimary).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.IsPrimary,false),ct);
                c.ContactName=f.ContactName!.Trim();c.Position=Clean(f.Position);c.Phone=Clean(f.Phone);c.Email=Clean(f.Email);c.IsPrimary=f.IsPrimary;if(id==0)db.SupplierContacts.Add(c);break;
            case "address":
                var a=id==0?new SupplierAddress{SupplierId=supplierId}:await db.SupplierAddresses.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.SupplierAddressId==id,ct);if(a is null)return NotFound();
                if(f.IsPrimary)await db.SupplierAddresses.Where(x=>x.SupplierId==supplierId&&x.AddressType==f.AddressType&&x.SupplierAddressId!=id&&x.IsPrimary).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.IsPrimary,false),ct);
                a.Address=f.Address!.Trim();a.AddressType=f.AddressType;a.IsPrimary=f.IsPrimary;if(id==0)db.SupplierAddresses.Add(a);break;
            case "bank":
                var b=id==0?new SupplierBankAccount{SupplierId=supplierId}:await db.SupplierBankAccounts.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.SupplierBankAccountId==id,ct);if(b is null)return NotFound();
                if(f.IsPrimary)await db.SupplierBankAccounts.Where(x=>x.SupplierId==supplierId&&x.SupplierBankAccountId!=id&&x.IsPrimary).ExecuteUpdateAsync(u=>u.SetProperty(x=>x.IsPrimary,false),ct);
                b.BankName=f.BankName!.Trim();b.AccountNumber=f.AccountNumber!.Trim();b.AccountHolder=f.AccountHolder!.Trim();b.Branch=Clean(f.Branch);b.IsPrimary=f.IsPrimary;if(id==0)db.SupplierBankAccounts.Add(b);break;
            case "product":
                var p=id==0?new ProductSupplier{SupplierId=supplierId,ProductId=f.ProductId}:await db.ProductSuppliers.SingleOrDefaultAsync(x=>x.SupplierId==supplierId&&x.ProductId==id,ct);if(p is null)return NotFound();
                p.SupplierProductCode=Clean(f.SupplierProductCode);p.PurchasePrice=f.PurchasePrice;p.MinOrderQuantity=f.MinOrderQuantity;p.OrderMultiple=f.OrderMultiple;p.LeadTimeDays=f.LeadTimeDays;p.ValidFrom=f.ValidFrom;p.ValidTo=f.ValidTo;p.IsActive=f.IsActive;if(id==0)db.ProductSuppliers.Add(p);break;
        }
        s.ModifiedAt=DateTime.UtcNow;
        try{await db.SaveChangesAsync(ct);await Audit(supplierId,"SUPPLIER_ITEM",$"Cập nhật {kind}; bản ghi {id}. Không lưu thông tin tài khoản ngân hàng vào log.",ct);await tx.CommitAsync(ct);}
        catch(DbUpdateException e)when(DocumentRules.IsConflict(e)){ModelState.AddModelError("","Dữ liệu bị trùng hoặc đã thay đổi. Kiểm tra và thử lại.");return View(await PopulateItem(f,ct));}
        TempData["Success"]="Đã lưu thông tin nhà cung cấp.";return RedirectToAction(nameof(Details),new{id=supplierId,tab=ItemTab(kind)});
    }

    private async Task<SupplierItemForm> PopulateItem(SupplierItemForm f,CancellationToken ct){
        if(f.Kind=="product")f.Products=await db.Products.Where(p=>p.IsActive||p.ProductId==f.ProductId).OrderBy(p=>p.ProductCode).Select(p=>new SelectListItem(p.ProductCode+" · "+p.ProductName,p.ProductId.ToString())).ToListAsync(ct);
        return f;
    }

    [HttpPost,Authorize(Policy=Access.ManageCatalog)]
    public async Task<IActionResult> RemoveItem(int supplierId,string kind,int id,string? version,CancellationToken ct)
    {
        if(kind is not ("contact" or "address" or "bank"))return BadRequest();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        var supplier=await Locked(supplierId,ct);if(supplier is null)return NotFound();
        if(!VersionMatches(version,supplier.RowVersion)){TempData["Error"]="Hồ sơ đã thay đổi ở phiên khác. Kiểm tra lại trước khi xóa thông tin.";return RedirectToAction(nameof(Details),new{id=supplierId,tab="contacts"});}
        try{
            int removed=kind switch{
                "contact"=>await db.SupplierContacts.Where(x=>x.SupplierId==supplierId&&x.SupplierContactId==id).ExecuteDeleteAsync(ct),
                "address"=>await db.SupplierAddresses.Where(x=>x.SupplierId==supplierId&&x.SupplierAddressId==id).ExecuteDeleteAsync(ct),
                _=>await db.SupplierBankAccounts.Where(x=>x.SupplierId==supplierId&&x.SupplierBankAccountId==id).ExecuteDeleteAsync(ct)
            };
            if(removed==0)return NotFound();
            supplier.ModifiedAt=DateTime.UtcNow;await db.SaveChangesAsync(ct);
            await Audit(supplierId,"SUPPLIER_ITEM_REMOVE",$"Xóa {kind}; bản ghi {id}. Không ghi nội dung ngân hàng vào log.",ct);await tx.CommitAsync(ct);
        }catch(Microsoft.Data.SqlClient.SqlException e)when(e.Number==547){TempData["Error"]="Thông tin đang được tham chiếu, không thể xóa.";return RedirectToAction(nameof(Details),new{id=supplierId,tab="contacts"});}
        TempData["Success"]="Đã xóa thông tin khỏi hồ sơ. Nhà cung cấp và các chứng từ được giữ nguyên.";
        return RedirectToAction(nameof(Details),new{id=supplierId,tab="contacts"});
    }
}
