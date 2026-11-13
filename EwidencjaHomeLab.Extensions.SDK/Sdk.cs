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

    Task<OperationResult> CreateDeviceAsync(CreateDeviceRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> UpdateDeviceAsync(UpdateDeviceRequest request, CancellationToken cancellationToken = default);

    /// <summary>Usunięcie z archiwizacją poprzedniego stanu. Zawsze wymaga potwierdzenia użytkownika.</summary>
    Task<OperationResult> DeleteDeviceAsync(DeleteDeviceRequest request, CancellationToken cancellationToken = default);
}

public interface IExtensionUiApi
{
    IExtensionGridApi Grid { get; }
}

public interface IExtensionGridApi
{
    /// <summary>Migawka tabeli (wymaga ui.devices.rows.read). GridId: "devices".</summary>
    Task<GridSnapshot> GetGridAsync(string gridId, CancellationToken cancellationToken = default);

    /// <summary>Rejestruje kolumnę deklaratywnie (wymaga ui.devices.columns.register).</summary>
    Task RegisterColumnAsync(GridColumnDefinition column, CancellationToken cancellationToken = default);

    Task UnregisterColumnAsync(string columnId, CancellationToken cancellationToken = default);
}