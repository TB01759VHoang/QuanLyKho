using System.ComponentModel.DataAnnotations;
using QuanLyKho.Data;

namespace QuanLyKho.Models;

[AttributeUsage(AttributeTargets.Property | AttributeTargets.Parameter)]
public sealed class QuantityAttribute(bool positive = false) : ValidationAttribute
{
    public bool Positive => positive;
    protected override ValidationResult? IsValid(object? value, ValidationContext context)
    {
        if (value is null) return ValidationResult.Success;
        if (value is decimal amount && InputNumbers.IsWhole(amount) && (!positive || amount > 0))
            return ValidationResult.Success;
        string minimum = positive ? "lớn hơn 0" : "từ 0 trở lên";
        return new ValidationResult($"{context.DisplayName} phải là số nguyên {minimum}, tối đa 16 chữ số.",
            context.MemberName is null ? [] : [context.MemberName]);
    }
}
