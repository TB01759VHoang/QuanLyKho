using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class AccountForm
{
    public int Id { get; set; }
    public int? SuccessorId {get;set;}
    [BindNever]public ReviewerOption[] Successors {get;set;}=[];
    [BindNever]public string[] Outstanding {get;set;}=[];
    [BindNever]public string[] EffectiveRoles {get;set;}=[];
    [BindNever]public string[] Reviews {get;set;}=[];
    [BindNever]public bool LastAdmin {get;set;}
    [BindNever]public ReviewShift[] Helpers {get;set;}=[];
    [BindNever]public bool ShiftEligible {get;set;}
    [BindNever]public ReviewShift[] Shifts {get;set;}=[];
    [Required, StringLength(50), Display(Name = "Tên đăng nhập")]
    [RegularExpression(@"[A-Za-z0-9][A-Za-z0-9._-]{2,49}", ErrorMessage = "Tên cần 3–50 ký tự Latin, số, dấu chấm, gạch dưới hoặc gạch ngang.")]
    public string UserName { get; set; } = "";
    [Required, StringLength(20), Display(Name = "Mã nhân viên")]
    [RegularExpression(@"[A-Za-z0-9._/-]+", ErrorMessage = "Mã dùng ký tự Latin và số.")]
    public string EmployeeCode { get; set; } = "";
    [Required, StringLength(120), Display(Name = "Họ tên")] public string FullName { get; set; } = "";
    [StringLength(256, MinimumLength = 12), DataType(DataType.Password), Display(Name = "Mật khẩu mới")]
    public string? Password { get; set; }
    [Display(Name = "Tài khoản hoạt động")] public bool IsActive { get; set; } = true;
    [Display(Name = "Nhân viên đang làm việc")] public bool EmployeeIsActive { get; set; } = true;
    public List<int> RoleIds { get; set; } = [];
    [Display(Name="Phòng ban")] public int? DepartmentId { get; set; }
    [BindNever] public IReadOnlyList<SelectListItem> Departments { get; set; } = [];
    public List<int> WarehouseIds { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Roles { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Warehouses { get; set; } = [];
}

public sealed record ReviewShift(int ShiftId,string WarehouseName,DateTime EndsAt,string Reason);
public sealed record AccountSummary(int Id, string UserName, string? Employee, bool Active);
public sealed class RoleForm
{
    public int Id { get; set; }
    [Required, StringLength(50), Display(Name = "Tên vai trò")] public string Name { get; set; } = "";
    public List<string> PermissionCodes { get; set; } = [];
    [BindNever] public IReadOnlyList<KeyValuePair<string, string>> Permissions { get; set; } = [];
}


