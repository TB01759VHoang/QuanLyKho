using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
namespace QuanLyKho.Models;

public sealed class SupplierGroup { public int SupplierGroupId {get;set;} public string GroupName {get;set;}=""; }
public sealed class SupplierContact { public int SupplierContactId {get;set;} public int SupplierId {get;set;} public string ContactName {get;set;}=""; public string? Phone {get;set;} public string? Email {get;set;} public string? Position {get;set;} public bool IsPrimary {get;set;} }
public sealed class SupplierAddress { public int SupplierAddressId {get;set;} public int SupplierId {get;set;} public string Address {get;set;}=""; public string AddressType {get;set;}="OFFICE"; public bool IsPrimary {get;set;} }
public sealed class SupplierBankAccount { public int SupplierBankAccountId {get;set;} public int SupplierId {get;set;} public string BankName {get;set;}=""; public string? Branch {get;set;} public string AccountNumber {get;set;}=""; public string AccountHolder {get;set;}=""; public bool IsPrimary {get;set;} }
public sealed class ProductSupplier { public int ProductId {get;set;} public int SupplierId {get;set;} public string? SupplierProductCode {get;set;} public decimal? PurchasePrice {get;set;} public decimal MinOrderQuantity {get;set;}=1; public decimal OrderMultiple {get;set;}=1; public int LeadTimeDays {get;set;} public DateOnly? ValidFrom {get;set;} public DateOnly? ValidTo {get;set;} public bool IsActive {get;set;}=true; }

public sealed class SupplierForm {
 public int Id {get;set;}
 [Required,StringLength(20),Display(Name="Mã nhà cung cấp")] public string Code {get;set;}="";
 [Required,StringLength(150),Display(Name="Tên nhà cung cấp")] public string Name {get;set;}="";
 [Display(Name="Nhóm nhà cung cấp")] public int? GroupId {get;set;}
 [StringLength(200),Display(Name="Tên pháp lý")] public string? LegalName {get;set;}
 [StringLength(30),RegularExpression(@"[A-Za-z0-9-]+",ErrorMessage="Mã số thuế chỉ gồm chữ, số và dấu gạch ngang."),Display(Name="Mã số thuế")] public string? TaxCode {get;set;}
 [StringLength(20),Phone,Display(Name="Điện thoại")] public string? Phone {get;set;}
 [StringLength(120),EmailAddress,Display(Name="Email")] public string? Email {get;set;}
 [Range(0,3650),Display(Name="Kỳ hạn thanh toán (ngày)")] public int PaymentTermDays {get;set;}
 [Range(typeof(decimal),"0","9999999999999999.99"),Display(Name="Hạn mức công nợ thỏa thuận (VND)")] public decimal? CreditLimit {get;set;}
 [Range(typeof(decimal),"0","9999999999999999.99"),Display(Name="Giá trị đơn tối thiểu (VND)")] public decimal? MinimumOrderValue {get;set;}
 [Range(0,3650),Display(Name="Thời gian giao mặc định (ngày)")] public int DefaultLeadTimeDays {get;set;}
 [StringLength(1000),Display(Name="Chính sách đổi trả")] public string? ReturnPolicy {get;set;}
 [StringLength(1000),Display(Name="Chính sách bảo hành")] public string? WarrantyPolicy {get;set;}
 [StringLength(1000),Display(Name="Ghi chú")] public string? Notes {get;set;}
 [Display(Name="Đang hợp tác")] public bool IsActive {get;set;}=true;
 public string? Version {get;set;}
 [BindNever] public IReadOnlyList<SelectListItem> Groups {get;set;}=[];
}
public sealed record SupplierListRow(int Id,string Code,string Name,string? Group,string? Phone,string? Email,bool Active,int ProductCount);
public sealed record SupplierList(string? Search,int? GroupId,string? Status,string? Origin,int Page,int Pages,int Total,IReadOnlyList<SupplierListRow> Items,IReadOnlyList<SupplierGroup> Groups);
public sealed record SupplierOfferRow(ProductSupplier Offer,string Code,string Name,string Unit,string Origin,string? Country);
public sealed record SupplierRemove(int SupplierId,string Kind,int Id,string Version,string Label);
public sealed record SupplierHistoryRow(int Id,string Code,string Type,string Controller,string Date,string Status,string Warehouse,decimal? Amount);
public sealed record SupplierDetail(Supplier Supplier,string? Group,IReadOnlyList<SupplierContact> Contacts,IReadOnlyList<SupplierAddress> Addresses,IReadOnlyList<SupplierBankAccount> Banks,IReadOnlyList<SupplierOfferRow> Offers,IReadOnlyList<SupplierHistoryRow> History,string Tab,string? Origin,int HistoryPage,bool MoreHistory);
public sealed class SupplierItemForm {
 public int Id {get;set;} public int SupplierId {get;set;} public string? Version {get;set;}
 [BindNever] public string Kind {get;set;}=""; [BindNever] public string SupplierName {get;set;}="";
 [StringLength(100),Display(Name="Họ tên người liên hệ")] public string? ContactName {get;set;}
 [StringLength(80),Display(Name="Chức vụ")] public string? Position {get;set;}
 [StringLength(20),Phone,Display(Name="Điện thoại")] public string? Phone {get;set;}
 [StringLength(120),EmailAddress,Display(Name="Email")] public string? Email {get;set;}
 [StringLength(250),Display(Name="Địa chỉ")] public string? Address {get;set;}
 [StringLength(12),Display(Name="Loại địa chỉ")] public string AddressType {get;set;}="OFFICE";
 [StringLength(120),Display(Name="Tên ngân hàng")] public string? BankName {get;set;}
 [StringLength(120),Display(Name="Chi nhánh")] public string? Branch {get;set;}
 [StringLength(40),RegularExpression(@"[A-Za-z0-9 -]+",ErrorMessage="Số tài khoản không hợp lệ."),Display(Name="Số tài khoản")] public string? AccountNumber {get;set;}
 [StringLength(150),Display(Name="Chủ tài khoản")] public string? AccountHolder {get;set;}
 [Display(Name="Sản phẩm")] public int ProductId {get;set;}
 [StringLength(50),Display(Name="Mã hàng của NCC")] public string? SupplierProductCode {get;set;}
 [Range(typeof(decimal),"0","9999999999999999.99"),Display(Name="Giá mua thỏa thuận (VND / đơn vị cơ sở)")] public decimal? PurchasePrice {get;set;}
 [Range(typeof(decimal),"0.01","9999999999999999.99"),Display(Name="Số lượng đặt tối thiểu (MOQ)")] public decimal MinOrderQuantity {get;set;}=1;
 [Range(typeof(decimal),"0.01","9999999999999999.99"),Display(Name="Bội số đặt hàng")] public decimal OrderMultiple {get;set;}=1;
 [Range(0,3650),Display(Name="Thời gian giao (ngày)")] public int LeadTimeDays {get;set;}
 [DataType(DataType.Date),Display(Name="Giá có hiệu lực từ")] public DateOnly? ValidFrom {get;set;}
 [DataType(DataType.Date),Display(Name="Giá có hiệu lực đến")] public DateOnly? ValidTo {get;set;}
 [Display(Name="Ưu tiên liên hệ / sử dụng")] public bool IsPrimary {get;set;}
 [Display(Name="Đang cung cấp")] public bool IsActive {get;set;}=true;
 [BindNever] public IReadOnlyList<SelectListItem> Products {get;set;}=[];
}

