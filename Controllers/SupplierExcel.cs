using System.ComponentModel.DataAnnotations;
using System.Data;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using QuanLyKho.Data;
using QuanLyKho.Models;
namespace QuanLyKho.Controllers;
public sealed partial class SuppliersController
{
    private const string ExcelType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    [HttpGet,Authorize(Policy=Access.ManageCatalog)] public IActionResult Import()=>View();
    [HttpGet,Authorize(Policy=Access.ManageCatalog)] public IActionResult Template()=>File(SupplierWorkbook.Write(new[]{SupplierWorkbook.Headers,new[]{"Công ty mẫu (xóa dòng này)","","0900000000","lienhe@example.test","","","30","3","","",""}}),ExcelType,"Mau_NhaCungCap.xlsx");
    [HttpPost,Authorize(Policy=Access.ManageCatalog),RequestSizeLimit(2_500_000)]
    public async Task<IActionResult> Import(IFormFile? file,[FromServices]CodeGenerator codes,CancellationToken ct)
    {
        if(file is null||file.Length is <1 or >2_000_000||!string.Equals(Path.GetExtension(file.FileName),".xlsx",StringComparison.OrdinalIgnoreCase)){ModelState.AddModelError("","Chọn file .xlsx tối đa 2 MB.");return View();}
        List<string[]> rows;
        try{using var input=file.OpenReadStream();rows=SupplierWorkbook.Read(input);}catch(Exception e)when(e is InvalidDataException or System.Xml.XmlException or OverflowException){ModelState.AddModelError("",e is InvalidDataException?e.Message:"File Excel không hợp lệ.");return View();}
        var batch=new List<(SupplierForm Form,string[] Row)>();int number=1;
        foreach(var r in rows){number++;var f=new SupplierForm{Code="AUTO",Name=r[0],Phone=Clean(r[2]),Email=Clean(r[3]),TaxCode=Clean(r[4])?.ToUpperInvariant(),LegalName=Clean(r[5])};
            if(!int.TryParse(r[6].Length==0?"0":r[6],out int days)||!int.TryParse(r[7].Length==0?"0":r[7],out int lead)){ModelState.AddModelError("",$"Dòng {number}: kỳ hạn và thời gian giao phải là số nguyên.");continue;}
            f.PaymentTermDays=days;f.DefaultLeadTimeDays=lead;
            var errors=new List<ValidationResult>();Validator.TryValidateObject(f,new ValidationContext(f),errors,true);
            foreach(var error in errors)ModelState.AddModelError("",$"Dòng {number}: {error.ErrorMessage}");
            if(r[1].Length>80||r[8].Length>250||r[9].Length>100||r[10].Length>20||r[10].Length>0&&!new PhoneAttribute().IsValid(r[10]))ModelState.AddModelError("",$"Dòng {number}: kiểm tra độ dài nhóm, địa chỉ, tên và điện thoại liên hệ.");
            if(batch.Any(b=>b.Form.Name.Equals(f.Name,StringComparison.OrdinalIgnoreCase)||f.TaxCode!=null&&b.Form.TaxCode==f.TaxCode))ModelState.AddModelError("",$"Dòng {number}: trùng tên hoặc mã số thuế trong file.");
            batch.Add((f,r));
        }
        if(!ModelState.IsValid)return View();
        await using var tx=await db.Database.BeginTransactionAsync(IsolationLevel.Serializable,ct);
        foreach(var(f,r)in batch){
            if(await db.Suppliers.AnyAsync(s=>s.SupplierName==f.Name||f.TaxCode!=null&&s.TaxCode==f.TaxCode,ct)){ModelState.AddModelError("",$"NCC '{f.Name}' đã có tên hoặc mã số thuế trong hệ thống. File chưa được nhập.");return View();}
        }
        try{
            foreach(var(f,r)in batch){
                int? group=null;if(r[1].Length>0){var g=await db.SupplierGroups.SingleOrDefaultAsync(g=>g.GroupName==r[1],ct);if(g is null){g=new SupplierGroup{GroupName=r[1]};db.SupplierGroups.Add(g);await db.SaveChangesAsync(ct);}group=g.SupplierGroupId;}
                var s=new Supplier{SupplierCode=await codes.NextAsync("SUPPLIER",ct),SupplierName=f.Name,Phone=f.Phone,Email=f.Email,TaxCode=f.TaxCode,LegalName=f.LegalName,SupplierGroupId=group,PaymentTermDays=f.PaymentTermDays,DefaultLeadTimeDays=f.DefaultLeadTimeDays,IsActive=true,ModifiedAt=DateTime.UtcNow};db.Suppliers.Add(s);await db.SaveChangesAsync(ct);
                if(r[8].Length>0)db.SupplierAddresses.Add(new SupplierAddress{SupplierId=s.SupplierId,Address=r[8],AddressType="OFFICE",IsPrimary=true});
                if(r[9].Length>0)db.SupplierContacts.Add(new SupplierContact{SupplierId=s.SupplierId,ContactName=r[9],Phone=Clean(r[10]),IsPrimary=true});
                await db.SaveChangesAsync(ct);await Audit(s.SupplierId,"SUPPLIER_IMPORT","Tạo NCC từ Excel; mã do máy chủ cấp.",ct);
            }
            await tx.CommitAsync(ct);
        }catch(DbUpdateException e)when(DocumentRules.IsConflict(e)){ModelState.AddModelError("","Dữ liệu bị trùng hoặc thay đổi khi nhập. Toàn bộ lượt nhập đã được hủy.");return View();}
        TempData["Success"]=$"Đã nhập {batch.Count} nhà cung cấp. Mã NCC được tự sinh.";return RedirectToAction(nameof(Index));
    }

    [HttpGet]
    public async Task<IActionResult> Export(string? search,int? groupId,string? status,string? origin,CancellationToken ct)
    {
        var result=await Index(search,groupId,status,origin,1,ct) as ViewResult;var filter=(SupplierList)result!.Model!;
        // Apply exactly the same list filters, but export up to 5000 rows rather than the first page.
        var q=db.Suppliers.AsNoTracking();if(!string.IsNullOrEmpty(filter.Search))q=q.Where(s=>s.SupplierCode.Contains(filter.Search)||s.SupplierName.Contains(filter.Search)||(s.TaxCode!=null&&s.TaxCode.Contains(filter.Search))||(s.Phone!=null&&s.Phone.Contains(filter.Search)));
        if(groupId.HasValue)q=q.Where(s=>s.SupplierGroupId==groupId);if(filter.Status!=null)q=q.Where(s=>s.IsActive==(filter.Status=="active"));if(filter.Origin!=null)q=q.Where(s=>db.ProductSuppliers.Any(ps=>ps.SupplierId==s.SupplierId&&ps.IsActive&&db.Products.Any(p=>p.ProductId==ps.ProductId&&p.OriginType==filter.Origin)));
        if(await q.CountAsync(ct)>5000)return BadRequest("Lọc xuống tối đa 5000 NCC để xuất Excel.");
        var data=await q.OrderBy(s=>s.SupplierCode).ToListAsync(ct);var groups=await db.SupplierGroups.ToDictionaryAsync(g=>g.SupplierGroupId,g=>g.GroupName,ct);
        var rows=new List<IReadOnlyList<string?>>{new[]{"Mã NCC","Tên NCC","Nhóm","Điện thoại","Email","Mã số thuế","Tên pháp lý","Trạng thái"}};
        rows.AddRange(data.Select(s=>(IReadOnlyList<string?>)new[]{s.SupplierCode,s.SupplierName,s.SupplierGroupId.HasValue?groups.GetValueOrDefault(s.SupplierGroupId.Value):null,s.Phone,s.Email,s.TaxCode,s.LegalName,s.IsActive?"Đang hợp tác":"Ngừng hợp tác"}));
        return File(SupplierWorkbook.Write(rows),ExcelType,"NhaCungCap_"+WarehouseTime.Today.ToString("yyyyMMdd")+".xlsx");
    }
}
