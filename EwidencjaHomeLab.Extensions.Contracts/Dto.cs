using System.Text.Json;
using System.Text.Json.Serialization;

namespace EwidencjaHomeLab.Extensions.Contracts;

// DTO są stabilnym kontraktem: zmiana modeli domenowych aplikacji (Urzadzenie, Zestaw) nie zmienia API rozszerzeń.

public sealed record DeviceDto(
    string Id, string Name, string? Manufacturer, string? Model, string? SerialNumber,
    string? SetId, long? KindId, string? KindName, long Version);

public sealed record SetDto(string Id, string Name, string? Description);

public sealed record CreateDeviceRequest(
    string Name, string? Manufacturer = null, string? Model = null, string? SerialNumber = null,
    string? SetId = null, long? KindId = null);

/// <summary>Pola w Changes: Name, Manufacturer, Model, SerialNumber, SetId, KindId. Inne pola host odrzuca.</summary>
public sealed record UpdateDeviceRequest(
    string DeviceId, long ExpectedVersion, IReadOnlyDictionary<string, JsonElement> Changes);

public sealed record DeleteDeviceRequest(string DeviceId, long ExpectedVersion, string? Reason = null);

/// <summary>Kody błędów: denied, conflict, invalid, not_found, rate_limited, user_rejected, db_error, error.</summary>
public sealed record OperationResult(bool Success, string? Id = null, string? Error = null, string? ErrorCode = null)
{
    public static OperationResult Ok(string? id = null) => new(true, id);
    public static OperationResult Failure(string code, string message) => new(false, null, message, code);
}

// ---------------------------------- siatka / UI ----------------------------------

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CellRenderer { Text, Image, Barcode, Date, Number, Boolean }

/// <summary>Źródło wartości komórki. Type = "property"; Name: Id, Name, Manufacturer, Model, SerialNumber, SetId, KindName.</summary>
public sealed record ColumnSource(string Type, string Name);

public sealed record ColumnRenderer(CellRenderer Type, string? Format = null, int? Height = null, bool ShowText = false);

/// <summary>Deklaracja kolumny. Rozszerzenie niczego nie rysuje: host tworzy kontrolkę na podstawie tej deklaracji.</summary>
public sealed record GridColumnDefinition(
    string Id, string Header, string Position, double Width, ColumnSource Source, ColumnRenderer Renderer);

public sealed record GridRequest(string GridId);
public sealed record UnregisterColumnRequest(string GridId, string ColumnId);
public sealed record RegisterColumnRequest(string GridId, GridColumnDefinition Column);

public sealed record GridColumnInfo(string Id, string Header, double Width, int Position, string? OwnerExtensionId);
public sealed record GridRowDto(string Id, IReadOnlyDictionary<string, string?> Values);
public sealed record GridSnapshot(string GridId, IReadOnlyList<GridColumnInfo> Columns, IReadOnlyList<GridRowDto> Rows);

public sealed record LogRequest(string Level, string Message);