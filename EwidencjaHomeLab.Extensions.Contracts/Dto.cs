using System.Text.Json;
using System.Text.Json.Serialization;

namespace EwidencjaHomeLab.Extensions.Contracts;

// DTO są stabilnym kontraktem: zmiana modeli domenowych aplikacji (Urzadzenie, Zestaw) nie zmienia API rozszerzeń.

public sealed record DeviceDto(
    string Id,
    string Name,
    string? Manufacturer,
    string? Model,
    string? SerialNumber,
    string? SetId,
    long? KindId,
    string? KindName,
    long Version);

public sealed record SetDto(string Id, string Name, string? Description);

public sealed record CreateDeviceRequest(
    string Name,
    string? Manufacturer = null,
    string? Model = null,
    string? SerialNumber = null,
    string? SetId = null,
    long? KindId = null);

/// <summary>Pola w Changes: Name, Manufacturer, Model, SerialNumber, SetId, KindId. Inne pola host odrzuca.</summary>
public sealed record UpdateDeviceRequest(
    string DeviceId,
    long ExpectedVersion,
    IReadOnlyDictionary<string, JsonElement> Changes);

public sealed record DeleteDeviceRequest(string DeviceId, long ExpectedVersion, string? Reason = null);

/// <summary>Kody błędów: denied, conflict, invalid, not_found, rate_limited, user_rejected, db_error, error.</summary>
public sealed record OperationResult(bool Success, string? Id = null, string? Error = null, string? ErrorCode = null)
{
    public static OperationResult Ok(string? id = null)
    {
        return new OperationResult(true, id);
    }

    public static OperationResult Failure(string code, string message)
    {
        return new OperationResult(false, null, message, code);
    }
}

// ---------------------------------- siatka / UI ----------------------------------

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CellRenderer
{
    Text,
    Image,
    Barcode,
    Date,
    Number,
    Boolean
}

/// <summary>Źródło wartości komórki. Type = "property"; Name: Id, Name, Manufacturer, Model, SerialNumber, SetId, KindName.</summary>
public sealed record ColumnSource(string Type, string Name);

public sealed record ColumnRenderer(
    CellRenderer Type,
    string? Format = null,
    int? Height = null,
    bool ShowText = false);

/// <summary>Deklaracja kolumny. Rozszerzenie niczego nie rysuje: host tworzy kontrolkę na podstawie tej deklaracji.</summary>
public sealed record GridColumnDefinition(
    string Id,
    string Header,
    string Position,
    double Width,
    ColumnSource Source,
    ColumnRenderer Renderer);

public sealed record GridRequest(string GridId);

public sealed record UnregisterColumnRequest(string GridId, string ColumnId);

public sealed record RegisterColumnRequest(string GridId, GridColumnDefinition Column);

public sealed record GridColumnInfo(string Id, string Header, double Width, int Position, string? OwnerExtensionId);

public sealed record GridRowDto(string Id, IReadOnlyDictionary<string, string?> Values);

public sealed record GridSnapshot(string GridId, IReadOnlyList<GridColumnInfo> Columns, IReadOnlyList<GridRowDto> Rows);

public sealed record LogRequest(string Level, string Message);
// ---------------------------------- API 1.1: zakładki ----------------------------------

/// <summary>
/// Deklaracja zakładki. Host sam tworzy kontrolki Avalonii i zarządza jej cyklem życia; rozszerzenie nie przekazuje XAML,
/// kontrolek ani delegatów. ViewType "data-table" + DataSourceId "table:&lt;nazwa&gt;" = tabela z własnego schematu rozszerzenia.
/// Icon: nazwa z katalogu ikon hosta (np. "puzzle", "barcode", "printer", "table").
/// </summary>
public sealed record ExtensionTabDefinition(
    string Id,
    string Title,
    string Icon,
    int Order,
    string ViewType,
    string DataSourceId,
    IReadOnlyList<ExtensionTabColumn>? Columns = null);

public sealed record RegisterTabRequest(ExtensionTabDefinition Tab);

public sealed record UnregisterTabRequest(string TabId);

// ---------------------------------- API 1.1: schemat rozszerzenia ----------------------------------

/// <param name="State">UpToDate, MigrationRequired, NotInstalled, Retained, NoDatabase, Unavailable.</param>
public sealed record ExtensionSchemaStateDto(
    string? Schema,
    string InstalledVersion,
    string TargetVersion,
    IReadOnlyList<string> PendingMigrations,
    string State);

public sealed record MigrationStepDto(
    string Id,
    string From,
    string To,
    string? Description,
    IReadOnlyList<string> Operations,
    bool Destructive);

public sealed record MigrationPlanDto(string ExtensionId, IReadOnlyList<MigrationStepDto> Steps);

public sealed record MigrationRequest(string MigrationId);

public sealed record MigrationResultDto(
    bool Success,
    string? MigrationId,
    string? Error,
    string? ErrorCode,
    string SchemaVersion);

public sealed record ExtensionSchemaObjectDto(
    string ObjectType,
    string Schema,
    string Name,
    string? Parent,
    string Ownership,
    string State);

// ---------------------------------- API 1.1: dane własne rozszerzenia ----------------------------------

/// <summary>Tabela = nazwa tabeli z własnego schematu (bez prefiksu schematu). Kolumny i typy weryfikuje host.</summary>
public sealed record ExtensionRowsRequest(
    string Table,
    int Limit = 100,
    int Offset = 0,
    IReadOnlyList<QueryOrder>? OrderBy = null);

public sealed record ExtensionRowsDto(
    string Table,
    IReadOnlyList<string> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, JsonElement>> Rows,
    IReadOnlyList<string>? PrimaryKey = null);

public sealed record ExtensionInsertRequest(string Table, IReadOnlyDictionary<string, JsonElement> Values);

public sealed record ExtensionUpdateRequest(
    string Table,
    IReadOnlyDictionary<string, JsonElement> Key,
    IReadOnlyDictionary<string, JsonElement> Values,
    long? ExpectedVersion = null);

public sealed record ExtensionDeleteRequest(string Table, IReadOnlyDictionary<string, JsonElement> Key);