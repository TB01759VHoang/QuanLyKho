using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuanLyKho.Models;

/// <summary>Client intent only. Actor, warehouse scope, snapshots and posting identifiers are server owned.</summary>
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TransferLotReceiveSaveRequest
{
    public Guid RequestId { get; init; }
    [Range(0, int.MaxValue - 1)] public int ExpectedRevision { get; init; }
    [Required, RegularExpression("^[0-9A-Fa-f]{64}$")] public string SourceVersion { get; init; } = "";
    [Required, RegularExpression("^[0-9A-Fa-f]{16}$")] public string PolicyVersion { get; init; } = "";
    public DateOnly WarehouseDate { get; init; }
    [Required, MinLength(1), MaxLength(50)] public List<TransferLotReceiveHttpNativeInput>? NativeLines { get; init; }
    [Required, MaxLength(500)] public List<TransferLotReceiveHttpLotInput>? Lots { get; init; }
    [StringLength(250)] public string? Note { get; init; }

    internal TransferLotNativeReceiveInput[] DomainNative() => NativeLines!.Select(x => x is null ? null! : new TransferLotNativeReceiveInput(x.TransferDetailId, x.Quantity, x.LostQuantity)).ToArray();
    internal TransferLotReceiveInput[] DomainLots() => Lots!.Select(x => x is null ? null! : new TransferLotReceiveInput(x.ShipmentItemId, x.Quantity, x.LostQuantity)).ToArray();
}

public sealed record TransferLotReceiveHttpNativeInput(int TransferDetailId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal LostQuantity);
public sealed record TransferLotReceiveHttpLotInput(
    [property: JsonConverter(typeof(LotHttpPositiveInt64StringConverter))] long ShipmentItemId,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal Quantity,
    [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] decimal LostQuantity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferLotReceivePostRequest(Guid RequestId);

public sealed record TransferLotReceiveHttpLine(int TransferDetailId, int ProductId, int ToLocationId, bool IsTracked,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Shipped,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Received,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Lost,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Pending);
public sealed record TransferLotReceiveHttpOrigin([property: JsonConverter(typeof(LotHttpPositiveInt64StringConverter))] long ShipmentItemId, int TransferDetailId, int LotId, string LotCode,
    DateOnly? ManufactureDate, DateOnly? ExpiryDate,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Shipped,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Received,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Lost,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Pending);
public sealed record TransferLotReceiveHttpPreview(int TransferId, int ToWarehouseId, string Status, int Revision,
    string SourceVersion, string PolicyVersion, DateOnly WarehouseDate, bool CanConfirmLoss,
    IReadOnlyList<TransferLotReceiveHttpLine> Lines, IReadOnlyList<TransferLotReceiveHttpOrigin> Origins, string CsrfToken);
public sealed record TransferLotReceiveHttpPostingResult(Guid RequestId, int TransferId,
    [property: JsonConverter(typeof(LotHttpPositiveInt64StringConverter))] long PostingId, int TransferReceiptId, bool AlreadyPosted);
public sealed record TransferLotReceiveHttpRequestStatus(Guid RequestId, int TransferId, string State, int? Revision, string? PostingId, int? TransferReceiptId);

/// <summary>Opaque SQL bigint identities stay exact in JavaScript. Numeric JSON tokens are deliberately rejected.</summary>
public sealed class LotHttpPositiveInt64StringConverter : JsonConverter<long>
{
    public override long Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String) throw new JsonException("Mã nguồn lô phải là chuỗi số nguyên dương chính xác.");
        string? text = reader.GetString();
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value <= 0 || text != value.ToString(CultureInfo.InvariantCulture))
            throw new JsonException("Mã nguồn lô không hợp lệ.");
        return value;
    }
    public override void Write(Utf8JsonWriter writer, long value, JsonSerializerOptions options)
    {
        if (value <= 0) throw new JsonException("Mã lô/bút toán máy chủ không hợp lệ.");
        writer.WriteStringValue(value.ToString(CultureInfo.InvariantCulture));
    }
}
