using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.SDK;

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
    IExtensionDataApi Data { get; }
    IExtensionUiApi UI { get; }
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
    public ExtensionApiException(string code, string message) : base(message) => Code = code;

    public string Code { get; }
}

public interface IExtensionDataApi
{
    Task<IReadOnlyList<DeviceDto>> GetDevicesAsync(CancellationToken cancellationToken = default);
    Task<DeviceDto?> GetDeviceAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<SetDto>> GetSetsAsync(CancellationToken cancellationToken = default);
    
    /// <summary>Datasety dostępne dla tego rozszerzenia (zależnie od przyznanych uprawnień).</summary>
    Task<IReadOnlyList<DatasetInfoDto>> GetDatasetsAsync(CancellationToken cancellationToken = default);

    /// <summary>Jedna strona datasetu. Do pobrania całości użyj <c>GetTableAsync</c> (SDK.Export), które składa strony w tabelę.</summary>
    Task<DatasetPageDto> GetDatasetPageAsync(DatasetRequest request, CancellationToken cancellationToken = default);

    Task<OperationResult> CreateDeviceAsync(CreateDeviceRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateDeviceAsync(UpdateDeviceRequest request, CancellationToken cancellationToken = default);
    
    Task<OperationResult> CreateSetAsync(CreateSetRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateSetAsync(UpdateSetRequest request, CancellationToken cancellationToken = default);

    /// <summary>Usuwa PUSTY zestaw z archiwizacją. Zawsze wymaga potwierdzenia użytkownika.</summary>
    Task<OperationResult> DeleteSetAsync(DeleteSetRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// Ustawia wartości parametrów urządzenia lub zestawu (wymaga database.parameters.write oraz *.update obiektu).
    /// Zmieniane są tylko wskazane parametry. Wszystkie wartości są walidowane przed zapisem (wszystko albo nic).
    /// </summary>
    Task<OperationResult> SetParameterValuesAsync(SetParameterValuesRequest request, CancellationToken cancellationToken = default);

    /// <summary>Usunięcie z archiwizacją poprzedniego stanu. Zawsze wymaga potwierdzenia użytkownika.</summary>
    Task<OperationResult> DeleteDeviceAsync(DeleteDeviceRequest request, CancellationToken cancellationToken = default);
}

public interface IExtensionUiApi
{
    IExtensionGridApi Grid { get; }
    IExtensionActionsApi Actions { get; }
}
/// <summary>Kontekst jednego kliknięcia przycisku. Pliki można zapisywać TYLKO przez <see cref="Files"/> i tylko, dopóki akcja trwa.</summary>
public sealed class ActionInvocationContext
{
    public ActionInvocationContext(string invocationId, string actionId, string? deviceId, IExtensionFilesApi files)
    {
        InvocationId = invocationId;
        ActionId = actionId;
        DeviceId = deviceId;
        Files = files;
    }

    public string InvocationId { get; }
    public string ActionId { get; }

    /// <summary>Zaznaczone urządzenie (null dla akcji bez wymogu zaznaczenia). Dane urządzenia pobierz przez <see cref="IExtensionDataApi"/>.</summary>
    public string? DeviceId { get; }

    public IExtensionFilesApi Files { get; }
}

public delegate Task<ActionResult> ActionHandler(ActionInvocationContext context, CancellationToken cancellationToken);

public interface IExtensionActionsApi
{
    /// <summary>
    /// Dodaje przycisk (wymaga ui.devices.actions.register). Przycisk rysuje host; kliknięcie wywołuje <paramref name="handler"/>
    /// w procesie rozszerzenia. Przycisk znika po wyłączeniu rozszerzenia.
    /// </summary>
    Task RegisterAsync(ActionDefinition action, ActionHandler handler, CancellationToken cancellationToken = default);

    Task UnregisterAsync(string actionId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Zapis plików przez hosta. Rozszerzenie nie dostaje ścieżek ani uchwytów: podaje nazwę i bajty,
/// a host decyduje o miejscu (okno zapisu albo folder eksportów) i zwraca tylko nazwę zapisanego pliku.
/// Dozwolone rozszerzenia: .csv .tsv .txt .json .xml .md .pdf; limit 512 KB na plik, 3 pliki na akcję.
/// </summary>
public interface IExtensionFilesApi
{
    /// <summary>Ask: okno zapisu (files.export). ExportFolder: zapis bez pytania do folderu rozszerzenia (files.export.folder).</summary>
    Task<OperationResult> SaveAsync(string fileName, byte[] content, FileSaveMode mode = FileSaveMode.Ask, CancellationToken cancellationToken = default);
    
    /// <summary>
    /// Zapis dużego pliku w kawałkach (do 50 MB). Zapisuj strumieniowo przez WriteAsync i zakończ CommitAsync;
    /// zwolnienie bez commitu przerywa zapis i usuwa dane tymczasowe.
    /// </summary>
    Task<IExtensionFileWriter> OpenWriteAsync(string fileName, FileSaveMode mode = FileSaveMode.Ask, CancellationToken cancellationToken = default);
}

public interface IExtensionFileWriter : IAsyncDisposable
{
    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default);

    /// <summary>Kończy zapis. Host sprawdza rozmiar i SHA-256, po czym zapisuje plik (okno zapisu albo folder eksportów).</summary>
    Task<OperationResult> CommitAsync(CancellationToken cancellationToken = default);

    Task AbortAsync(CancellationToken cancellationToken = default);
}


public static class FilesApiExtensions
{
    /// <summary>Zapisuje tekst jako UTF-8. Domyślnie z BOM, żeby Excel poprawnie czytał polskie znaki w CSV.</summary>
    public static Task<OperationResult> SaveTextAsync(
        this IExtensionFilesApi files, string fileName, string text, FileSaveMode mode = FileSaveMode.Ask,
        bool utf8Bom = true, CancellationToken cancellationToken = default) =>
        files.SaveAsync(fileName, new System.Text.UTF8Encoding(utf8Bom).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(text)).ToArray(),
            mode, cancellationToken);
}

public interface IExtensionGridApi
{
    /// <summary>Migawka tabeli (wymaga ui.devices.rows.read). GridId: "devices".</summary>
    Task<GridSnapshot> GetGridAsync(string gridId, CancellationToken cancellationToken = default);

    /// <summary>Rejestruje kolumnę deklaratywnie (wymaga ui.devices.columns.register).</summary>
    Task RegisterColumnAsync(GridColumnDefinition column, CancellationToken cancellationToken = default);

    Task UnregisterColumnAsync(string columnId, CancellationToken cancellationToken = default);
}