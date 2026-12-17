using System.ComponentModel.DataAnnotations;
namespace QuanLyKho.Models;

public sealed class CountedInput
{
    public int Id { get; set; }
    [Quantity, Display(Name = "Số thực tế")] public decimal? ActualQuantity { get; set; }
}

