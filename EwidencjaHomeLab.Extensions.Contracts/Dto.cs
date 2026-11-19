using System.Text.Json;
using System.Text.Json.Serialization;

namespace EwidencjaHomeLab.Extensions.Contracts;

// DTO są stabilnym kontraktem: zmiana modeli domenowych aplikacji (Urzadzenie, Zestaw) nie zmienia API rozszerzeń.

public sealed record DeviceDto(
    string Id, string Name, string? Manufacturer, string? Model, string? SerialNumber,
    string? SetId, long? KindId, string? KindName, long Version);
public sealed record CreateSetRequest(string Name, string? Description = null);
public sealed record UpdateSetRequest(string SetId, long ExpectedVersion, IReadOnlyDictionary<string, JsonElement> Changes);

public sealed record DeleteSetRequest(string SetId, long ExpectedVersion, string? Reason = null);


public sealed record SetDto(string Id, string Name, string? Description, long Version);


/// <summary>
/// Wartość jednego parametru. Values null lub puste = wyczyszczenie wartości. Zapis zależy od typu parametru:
/// Tekst: 1 wartość; Liczba: "12.5" (kropka) + opcjonalnie Unit, domyślnie jednostka domyślna parametru; Pojemnosc: liczba bajtów;
/// TakNie: "true"/"false"; Data: "yyyy-MM-dd"; Wybor: nazwy opcji (kilka tylko dla listy wielokrotnego wyboru).
/// </summary>
public sealed record ParameterValueInput(long ParameterId, IReadOnlyList<string>? Values = null, string? Unit = null);

/// <summary>Target: "device" albo "set". Zmieniane są tylko wskazane parametry, reszta zostaje. Parametry z rolą (np. status) są zablokowane.</summary>
public sealed record SetParameterValuesRequest(string Target, string ObjectId, IReadOnlyList<ParameterValueInput> Values);

// przy FileSaveRequest:
// przesyłanie dużych plików w kawałkach: begin -> append* (kolejne numery) -> commit (kontrola rozmiaru i SHA-256) albo abort
public sealed record FileBeginRequest(string InvocationId, string FileName, FileSaveMode Mode = FileSaveMode.Ask);
public sealed record FileAppendRequest(string UploadId, int Sequence, byte[] Chunk);
public sealed record FileCommitRequest(string UploadId, long TotalBytes, string? Sha256 = null);
public sealed record FileAbortRequest(string UploadId);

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

// ---------------------------------- datasety (dane tabelaryczne do eksportu) ----------------------------------

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DatasetColumnType { Text, Integer, Number, Boolean, Date, DateTime }

/// <summary>Kolumna datasetu. Id jest stabilne (nie zależy od języka), Header jest w języku aplikacji.</summary>
public sealed record DatasetColumnDto(string Id, string Header, DatasetColumnType Type);

/// <summary>Opis datasetu dostępnego dla rozszerzenia (tylko takie, do których ma wszystkie wymagane uprawnienia).</summary>
public sealed record DatasetInfoDto(string Name, IReadOnlyList<string> RequiredPermissions, IReadOnlyList<DatasetColumnDto> Columns);

/// <summary>Strona datasetu. Filters: SetId, KindId (dla datasetów urządzeń). Host sam skraca stronę, gdy jest za duża na jedną ramkę.</summary>
public sealed record DatasetRequest(string Name, int Offset = 0, int Limit = 500, IReadOnlyDictionary<string, string>? Filters = null);

/// <summary>
/// Wartości komórek w postaci kanonicznej (niezależnej od kultury): liczby "12.5", logiczne "true"/"false",
/// daty "yyyy-MM-dd". Typ kolumny mówi, jak je traktować. Pobieraj strony od Offset, aż Offset + liczba wierszy dojdzie do TotalRows.
/// </summary>
public sealed record DatasetPageDto(
    string Name, IReadOnlyList<DatasetColumnDto> Columns, IReadOnlyList<IReadOnlyList<string?>> Rows, int Offset, int TotalRows);

// ---------------------------------- akcje i pliki ----------------------------------

/// <summary>Miejsca na przyciski. "devices.report" = obok przycisku „Generuj PDF” urządzenia, "devices.toolbar" = pasek nad tabelą.</summary>
public static class ActionPlacements
{
    public const string DevicesReport = "devices.report";
    public const string DevicesToolbar = "devices.toolbar";

    public static bool IsSupported(string? placement) => placement is DevicesReport or DevicesToolbar;
}

/// <summary>Deklaracja przycisku. Rozszerzenie podaje tekst i miejsce, a przycisk rysuje host.</summary>
public sealed record ActionDefinition(
    string Id, string Label, string Placement, string? ToolTip = null, bool RequiresSelection = true);

public sealed record RegisterActionRequest(ActionDefinition Action);
public sealed record UnregisterActionRequest(string ActionId);

/// <summary>Kliknięcie użytkownika. Zawiera tylko identyfikatory; dane rozszerzenie pobiera przez własne uprawnienia.</summary>
public sealed record ActionInvocation(string InvocationId, string ActionId, string Placement, string? DeviceId);

/// <summary>Wynik akcji; Message trafia na pasek statusu (max 200 znaków).</summary>
public sealed record ActionResult(bool Success, string? Message = null);

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum FileSaveMode { Ask, ExportFolder }

/// <summary>Plik do zapisu. InvocationId musi należeć do trwającej akcji wywołanej przez użytkownika.</summary>
public sealed record FileSaveRequest(string InvocationId, string FileName, byte[] Content, FileSaveMode Mode = FileSaveMode.Ask);
