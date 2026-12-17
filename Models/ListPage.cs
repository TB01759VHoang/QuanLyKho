using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace QuanLyKho.Models;

public sealed class ListFilter : IValidatableObject
{
    [StringLength(150), Display(Name = "Tìm theo mã hoặc tên")] public string? Search { get; set; }
    [Display(Name = "Kho")] public int? WarehouseId { get; set; }
    [StringLength(20), Display(Name = "Trạng thái")] public string? Status { get; set; }
    [Display(Name = "Từ ngày (VN)")] public DateOnly? From { get; set; }
    [Display(Name = "Đến ngày (VN)")] public DateOnly? To { get; set; }
    public int Page { get; set; } = 1;
    [BindNever] public int PageCount { get; set; } = 1;
    [BindNever] public IReadOnlyList<SelectListItem> Warehouses { get; set; } = [];
    [BindNever] public IReadOnlyList<SelectListItem> Statuses { get; set; } = [];

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (From.HasValue && To.HasValue && From.Value > To.Value)
            yield return new ValidationResult("Ngày kết thúc cần bằng hoặc sau ngày bắt đầu.", [nameof(To)]);
    }
}
public sealed record ListPage<T>(IReadOnlyList<T> Items, ListFilter Filter);

