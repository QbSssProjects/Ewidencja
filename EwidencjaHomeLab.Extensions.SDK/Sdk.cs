using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.SDK;

/// <summary>Rozszerzenie: jedna klasa z publicznym konstruktorem bezparametrowym. Id musi być równe id z manifest.json.</summary>
public interface IExtension
{
    string Id { get; }

    Task InitializeAsync(IExtensionContext context, CancellationToken cancellationToken);

    Task ShutdownAsync(CancellationToken cancellationToken);
}

/// <summary>Wszystko, co rozszerzenie dostaje od hosta. To lokalne proxy RPC, a nie obiekty aplikacji.</summary>
public interface IExtensionContext
{
    /// <summary>Pliki rozszerzenia w magazynie hosta (API 1.2; files.read / files.write).</summary>
    IExtensionFilesApi Files { get; }

    IExtensionDataApi Data { get; }
    IExtensionUiApi UI { get; }

    /// <summary>Stan i migracje własnego schematu (API 1.1). DDL wykonuje host, nie worker.</summary>
    IExtensionSchemaApi Schema { get; }

    /// <summary>Dane we własnych tabelach rozszerzenia (API 1.1).</summary>
    IExtensionStorageApi Storage { get; }

    IExtensionLogger Logger { get; }
    IExtensionInformation Information { get; }
}

public interface IExtensionInformation
{
    string ExtensionId { get; }
    string ApiVersion { get; }
}

public interface IExtensionLogger
{
    void Information(string message);
    void Warning(string message);
    void Error(string message);
}

/// <summary>Brak uprawnienia, limit lub błąd operacji odczytu. Operacje zapisu zwracają <see cref="OperationResult"/>.</summary>
public sealed class ExtensionApiException : Exception
{
    public ExtensionApiException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public interface IExtensionDataApi
{
    Task<IReadOnlyList<DeviceDto>> GetDevicesAsync(CancellationToken cancellationToken = default);
    Task<DeviceDto?> GetDeviceAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SetDto>> GetSetsAsync(CancellationToken cancellationToken = default);

    Task<OperationResult> CreateDeviceAsync(CreateDeviceRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateDeviceAsync(UpdateDeviceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Usunięcie z archiwizacją poprzedniego stanu. Zawsze wymaga potwierdzenia użytkownika.</summary>
    Task<OperationResult> DeleteDeviceAsync(DeleteDeviceRequest request, CancellationToken cancellationToken = default);
}

public interface IExtensionUiApi
{
    /// <summary>Obsługa akcji deklarowanych w manifeście (API 1.2).</summary>
    IExtensionActionsApi Actions { get; }

    IExtensionGridApi Grid { get; }

    /// <summary>Własne zakładki (wymaga ui.tabs.register).</summary>
    IExtensionTabsApi Tabs { get; }
}

/// <summary>Rejestracja zakładek. Host tworzy kontrolki; rozszerzenie podaje wyłącznie deklarację.</summary>
public interface IExtensionTabsApi
{
    Task RegisterTabAsync(ExtensionTabDefinition definition, CancellationToken cancellationToken = default);

    Task UnregisterTabAsync(string tabId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Kontrolowane API schematu rozszerzenia. Migracje są zadeklarowane w manifeście (pliki migrations/*.json w pakiecie);
/// rozszerzenie może jedynie poprosić o wykonanie zadeklarowanej migracji – host sprawdza uprawnienia, manifest,
/// checksum, zakres obiektów i pyta użytkownika o zgodę.
/// </summary>
public interface IExtensionSchemaApi
{
    Task<ExtensionSchemaStateDto> GetSchemaStateAsync(CancellationToken cancellationToken = default);

    Task<MigrationPlanDto> PreviewMigrationsAsync(CancellationToken cancellationToken = default);

    Task<MigrationResultDto> RequestMigrationAsync(string migrationId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ExtensionSchemaObjectDto>> GetOwnedObjectsAsync(CancellationToken cancellationToken = default);
}

/// <summary>Dane we własnych tabelach (database.extension-data.read / .write). Brak dostępu do tabel Core i innych rozszerzeń.</summary>
public interface IExtensionStorageApi
{
    Task<ExtensionRowsDto> QueryAsync(ExtensionQueryRequest query, CancellationToken cancellationToken = default);

    Task<long> CountAsync(string table, IReadOnlyList<QueryFilter>? where = null,
        CancellationToken cancellationToken = default);

    /// <summary>Wszystko albo nic, jedna transakcja, jeden zapis w limicie. Błędy zwraca w wyniku (nie wyjątkiem).</summary>
    Task<BatchResultDto> BatchAsync(IReadOnlyList<BatchOperation> operations,
        CancellationToken cancellationToken = default);

    /// <summary>Aktualizacja z kontrolą wersji: tabela musi mieć kolumnę bigint „version”. Niezgodność = ErrorCode "conflict".</summary>
    Task<OperationResult> UpdateAsync(string table, IReadOnlyDictionary<string, System.Text.Json.JsonElement> key,
        IReadOnlyDictionary<string, System.Text.Json.JsonElement> values, long expectedVersion,
        CancellationToken cancellationToken = default);

    Task<ExtensionRowsDto> ListAsync(string table, int limit = 100, int offset = 0,
        CancellationToken cancellationToken = default);

    Task<OperationResult> InsertAsync(string table, IReadOnlyDictionary<string, System.Text.Json.JsonElement> values,
        CancellationToken cancellationToken = default);

    Task<OperationResult> UpdateAsync(string table, IReadOnlyDictionary<string, System.Text.Json.JsonElement> key,
        IReadOnlyDictionary<string, System.Text.Json.JsonElement> values,
        CancellationToken cancellationToken = default);

    Task<OperationResult> DeleteAsync(string table, IReadOnlyDictionary<string, System.Text.Json.JsonElement> key,
        CancellationToken cancellationToken = default);
}

public interface IExtensionGridApi
{
    /// <summary>Migawka tabeli (wymaga ui.devices.rows.read). GridId: "devices".</summary>
    Task<GridSnapshot> GetGridAsync(string gridId, CancellationToken cancellationToken = default);

    /// <summary>Rejestruje kolumnę deklaratywnie (wymaga ui.devices.columns.register).</summary>
    Task RegisterColumnAsync(GridColumnDefinition column, CancellationToken cancellationToken = default);

    Task UnregisterColumnAsync(string columnId, CancellationToken cancellationToken = default);
}