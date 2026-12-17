namespace QuanLyKho.Models;

public sealed class ReceiptAllocation
{
    public int ImportDetailId { get; set; }
    public int? OrderDetailId { get; set; }
    public int ImportId { get; set; }
    public decimal GoodQuantity { get; set; }
    public decimal BadQuantity { get; set; }
    public int? QuarantineLocationId { get; set; }
    public decimal Returned { get; set; }
}

