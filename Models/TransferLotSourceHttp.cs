using System.ComponentModel.DataAnnotations;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using QuanLyKho.Data;

namespace QuanLyKho.Models;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class TransferLotSourceSaveRequest
{
    public Guid RequestId { get; init; }
    [Required, RegularExpression("\\A[MS]\\z")] public string Mode { get; init; } = "";
    [Range(0, int.MaxValue - 1)] public int ExpectedRevision { get; init; }
    [Required, RegularExpression("\\A[0-9A-Fa-f]{64}\\z")] public string SourceVersion { get; init; } = "";
    [Required, RegularExpression("\\A[0-9A-Fa-f]{16}\\z")] public string PolicyVersion { get; init; } = "";
    public DateOnly WarehouseDate { get; init; }
    [Required, MinLength(1), MaxLength(500)] public List<TransferLotSourceHttpInput>? Lots { get; init; }

    internal TransferLotDraftMode DomainMode() => Mode switch
    {
        "M" => TransferLotDraftMode.Move, "S" => TransferLotDraftMode.Ship,
        _ => throw new TransferLotValidationException("REQUEST", "Loại chuyển phải là M hoặc S.")
    };
    internal TransferLotDraftInput[] DomainLots() => Lots!.Select(x => x is null ? null! :
        new TransferLotDraftInput(x.TransferDetailId, x.LotId, x.Quantity, x.ExpectedBalanceVersion)).ToArray();
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferLotSourceHttpInput(int TransferDetailId, int LotId,
    [property: JsonConverter(typeof(LotHttpPositiveBaseQuantityStringConverter))] decimal Quantity, string ExpectedBalanceVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TransferLotSourcePostRequest(Guid RequestId);

public sealed record TransferLotSourceHttpLine(int TransferDetailId, int ProductId, int FromLocationId, int ToLocationId,
    bool IsTracked, [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Quantity);
public sealed record TransferLotSourceHttpLocation(int LocationId, int WarehouseId, bool IsQuarantine, bool IsActive);
public sealed record TransferLotSourceHttpBalance(int ProductId, int LotId, int LocationId, string LotCode,
    DateOnly? ManufactureDate, DateOnly? ExpiryDate, bool IsVerified, bool IsActive,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Quantity,
    string BalanceVersion, DateTimeOffset? ReceivedAt, bool IsOpeningCohort);
public sealed record TransferLotSourceHttpProduct(int ProductId, bool ExpiryRequired,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal ProtectedHeld);
public sealed record TransferLotSourceHttpAllocation(int TransferDetailId, int LotId,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Quantity, string ExpectedBalanceVersion);
public sealed record TransferLotSourceHttpPick(int ProductId, int LotId, int WarehouseId, int LocationId,
    [property: JsonNumberHandling(JsonNumberHandling.WriteAsString)] decimal Quantity);
public sealed record TransferLotSourceHttpPreview(int TransferId, int FromWarehouseId, int ToWarehouseId, string Status, string Mode,
    int Revision, string SourceVersion, string PolicyVersion, DateOnly WarehouseDate, DateTimeOffset SnapshotAtUtc,
    string WindowsTimeZoneId, bool ExpiryDayInclusive, bool OpeningCohortFifoAllowed, bool CanPost,
    IReadOnlyList<TransferLotSourceHttpLine> Lines, IReadOnlyList<TransferLotSourceHttpLocation> Locations,
    IReadOnlyList<TransferLotSourceHttpBalance> Balances, IReadOnlyList<TransferLotSourceHttpProduct> Products,
    bool RequiresSourceReallocation, IReadOnlyList<TransferLotSourceHttpAllocation> Allocations,
    IReadOnlyList<TransferLotSourceHttpPick> SuggestedPicks, string CsrfToken);
public sealed record TransferLotSourceHttpSaved(Guid RequestId, int TransferId, string Mode, int Revision, bool AlreadySaved, string IntentHash);
public sealed record TransferLotSourceHttpPosted(Guid RequestId, int TransferId, string Mode,
    [property: JsonConverter(typeof(LotHttpPositiveInt64StringConverter))] long PostingId, bool AlreadyPosted);
public sealed record TransferLotSourceHttpStatus(Guid RequestId, int TransferId, string Mode, string State, int? Revision, string? PostingId, string? IntentHash);

/// <summary>Native base quantity, never a floating-point JSON number or a locale-formatted string.</summary>
public sealed partial class LotHttpPositiveBaseQuantityStringConverter : JsonConverter<decimal>
{
    [GeneratedRegex("\\A(?:0|[1-9][0-9]{0,15})(?:\\.[0-9]{1,2})?\\z", RegexOptions.CultureInvariant)]
    private static partial Regex Amount();
    public override decimal Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
        if (text is null || !Amount().IsMatch(text)
            || !decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
            || value <= 0 || !DocumentRules.IsAmount(value))
            throw new JsonException("Số lượng cơ sở phải là chuỗi thập phân dương chính xác, tối đa hai chữ số sau dấu chấm.");
        return value;
    }
    public override void Write(Utf8JsonWriter writer, decimal value, JsonSerializerOptions options) =>
        writer.WriteStringValue(value.ToString("0.############################", CultureInfo.InvariantCulture));
}
