using System.ComponentModel.DataAnnotations;

namespace QuanLyKho.Models;

public sealed class LoginForm
{
    [Required(ErrorMessage = "Nhập tên đăng nhập.")]
    [StringLength(50, ErrorMessage = "Tên đăng nhập dài tối đa 50 ký tự.")]
    [Display(Name = "Tên đăng nhập")]
    public string UserName { get; set; } = "";

    [Required(ErrorMessage = "Nhập mật khẩu.")]
    [StringLength(256, ErrorMessage = "Mật khẩu dài tối đa 256 ký tự.")]
    [DataType(DataType.Password)]
    [Display(Name = "Mật khẩu")]
    public string Password { get; set; } = "";

    public string? ReturnUrl { get; set; }
}

public sealed record ProductRow(int ProductId, string Code, string Name, string Category, string Unit, bool IsActive, string Origin="UNKNOWN", string? Country=null, decimal? ListPrice=null);
public sealed record ProductList(string? Search, int Page, int PageCount, int Total, IReadOnlyList<ProductRow> Items, string? Origin=null);
