namespace QuanLyKho.Models;

public sealed class TransferReceipt
{
    public int TransferReceiptId { get; set; }
    public int TransferId { get; set; }
    public string? Note { get; set; }
}

public sealed class TransferReceiptDetail
{
    public int TransferReceiptId { get; set; }
    public int TransferDetailId { get; set; }
    public decimal Quantity { get; set; }
    public decimal LostQuantity { get; set; }
}

public sealed class TransferLineProgress
{
    public int TransferDetailId { get; set; }
    public int TransferId { get; set; }
    public decimal Received { get; set; }
    public decimal Pending { get; set; }
    public decimal Lost { get; set; }
}

