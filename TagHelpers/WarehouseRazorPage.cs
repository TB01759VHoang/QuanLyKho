using Microsoft.AspNetCore.Mvc.Razor;
using QuanLyKho.Data;

namespace QuanLyKho.TagHelpers;

public abstract class WarehouseRazorPage<TModel> : RazorPage<TModel>
{
    public override void Write(object? value) => base.Write(value is decimal amount ? InputNumbers.Display(amount) : value);
}
