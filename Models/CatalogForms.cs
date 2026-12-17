using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class ProductForm
{
    [Required, RegularExpression("DOMESTIC|IMPORTED", ErrorMessage="Chọn hàng nội địa hoặc hàng nhập khẩu."), Display(Name="Nguồn hàng")]
    public string OriginType { get; set; } = "";
    [StringLength(80), Display(Name="Nước sản xuất")] public string? CountryOfOrigin { get; set; }
    public int Id { get; set; }
    [Required, StringLength(30), Display(Name = "Mã SKU")]
    [RegularExpression(@"[A-Za-z0-9._/-]+", ErrorMessage = "Mã dùng chữ Latin, số và dấu . _ / -.")]
    public string Code { get; set; } = "";
    [Required, StringLength(150), Display(Name = "Tên sản phẩm")]
    public string Name { get; set; } = "";
    [Range(1, int.MaxValue), Display(Name = "Danh mục")] public int CategoryId { get; set; }
    [Range(1, int.MaxValue), Display(Name = "Đơn vị cơ sở")] public int UnitId { get; set; }
    [StringLength(500), Display(Name = "Mô tả")] public string? Description { get; set; }
    [Range(typeof(decimal), "0", "9999999999999999.99"), Display(Name = "Tồn tối thiểu")]
    public decimal MinStock { get; set; }
    [Display(Name = "Giá niêm yết")] public decimal? ListPrice { get; set; }
    [Display(Name = "Đang hoạt động")] public bool IsActive { get; set; } = true;
    [BindNever] public IReadOnlyList<SelectListItem> Categories { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Units { get; set; } = [];
    [BindNever] public IReadOnlyList<ProductBarcode> Barcodes { get; set; } = [];
}

public class CustomerContactForm
{
    [Required(ErrorMessage = "Nhập tên khách hàng."), StringLength(150, ErrorMessage = "Tên tối đa 150 ký tự.")]
    [Display(Name = "Tên đối tác")] public string Name { get; set; } = "";
    [StringLength(20, ErrorMessage = "Điện thoại tối đa 20 ký tự."), Phone(ErrorMessage = "Điện thoại không hợp lệ.")]
    [Display(Name = "Điện thoại")] public string? Phone { get; set; }
    [StringLength(120, ErrorMessage = "Email tối đa 120 ký tự."), EmailAddress(ErrorMessage = "Email không hợp lệ.")]
    [Display(Name = "Email")] public string? Email { get; set; }
}

public sealed class PartnerForm : CustomerContactForm
{
    public int Id { get; set; }
    [Required, StringLength(20), Display(Name = "Mã đối tác")]
    [RegularExpression(@"[A-Za-z0-9._/-]+", ErrorMessage = "Mã dùng chữ Latin, số và dấu . _ / -.")]
    public string Code { get; set; } = "";
    [Display(Name = "Đang hoạt động")] public bool IsActive { get; set; } = true;
    [BindNever] public string Kind { get; set; } = "";
}

public sealed class PartnerRow
{
    public int Id { get; set; }
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public string? Phone { get; set; }
    public bool IsActive { get; set; }
}
public sealed record PartnerList(string Kind, string Title, string? Search, int Page, int PageCount, IReadOnlyList<PartnerRow> Items);

public sealed class WarehouseForm
{
    public int Id { get; set; }
    [Required, StringLength(20), Display(Name = "Mã kho")]
    [RegularExpression(@"[A-Za-z0-9._/-]+", ErrorMessage = "Mã dùng chữ Latin, số và dấu . _ / -.")]
    public string Code { get; set; } = "";
    [Required, StringLength(120), Display(Name = "Tên kho")] public string Name { get; set; } = "";
    [StringLength(250), Display(Name = "Địa chỉ")] public string? Address { get; set; }
    [StringLength(20), Phone, Display(Name = "Điện thoại")] public string? Phone { get; set; }
    [Display(Name = "Đang hoạt động")] public bool IsActive { get; set; } = true;
}

public sealed class LocationForm
{
    public int Id { get; set; }
    public int WarehouseId { get; set; }
    [Range(1, int.MaxValue), Display(Name = "Kệ")] public int ShelfId { get; set; }
    [Required, StringLength(30), Display(Name = "Mã ô")]
    [RegularExpression(@"[A-Za-z0-9._/-]+", ErrorMessage = "Mã dùng chữ Latin, số và dấu . _ / -.")]
    public string Code { get; set; } = "";
    [Display(Name = "Ô cách ly")] public bool IsQuarantine { get; set; }
    [Display(Name = "Đang hoạt động")] public bool IsActive { get; set; } = true;
    [BindNever] public IReadOnlyList<SelectListItem> Shelves { get; set; } = [];
}

public sealed record LocationRow(int Id, string Code, string Area, string Shelf, bool IsQuarantine, bool IsActive);
public sealed record WarehouseDetails(Warehouse Warehouse, IReadOnlyList<WarehouseArea> Areas,
    IReadOnlyList<WarehouseShelf> Shelves, IReadOnlyList<LocationRow> Locations);
public sealed record LookupList(string Kind, IReadOnlyList<LookupRow> Items, ListFilter Filter);
public sealed record LookupRow(int Id, string Name);



