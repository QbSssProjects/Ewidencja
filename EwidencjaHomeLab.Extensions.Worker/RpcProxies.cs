using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.SDK;

namespace EwidencjaHomeLab.Extensions.Worker;

/// <summary>Kontekst dla rozszerzenia: każde wywołanie to żądanie RPC do hosta, który decyduje o jego wykonaniu.</summary>
internal sealed class WorkerContext : IExtensionContext, IExtensionInformation
{
    public WorkerContext(RpcPeer peer, string extensionId)
    {
        ExtensionId = extensionId;
        var rpc = new HostRpc(peer, extensionId);
        Data = new DataProxy(rpc);
        UI = new UiProxy(new GridProxy(rpc));
        Logger = new LoggerProxy(rpc);
    }

    public string ExtensionId { get; }
    public string ApiVersion => ManifestValidator.SupportedApiVersion;
    public IExtensionDataApi Data { get; }
    public IExtensionUiApi UI { get; }
    public IExtensionLogger Logger { get; }
    public IExtensionInformation Information => this;
}

internal sealed class HostRpc
{
    // odczyty: krótki limit; zapisy mogą czekać na potwierdzenie użytkownika w oknie hosta
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromMinutes(10);

    private readonly RpcPeer _peer;
    private readonly string _id;

    public HostRpc(RpcPeer peer, string id)
    {
        _peer = peer;
        _id = id;
    }

    public async Task<T> ReadAsync<T>(string operation, object? payload, CancellationToken ct)
    {
        var r = await _peer.CallAsync(_id, operation, payload, ReadTimeout, ct);
        if (!r.Success) throw new ExtensionApiException(r.ErrorCode ?? "error", r.Error ?? "Request failed.");

        return r.Data is { } d
            ? d.Deserialize<T>(RpcJson.Options) ?? throw new ExtensionApiException("error", "Empty response.")
            : throw new ExtensionApiException("error", "Missing response data.");
    }

    public async Task<OperationResult> WriteAsync(string operation, object? payload, CancellationToken ct)
    {
        var r = await _peer.CallAsync(_id, operation, payload, WriteTimeout, ct);
        if (!r.Success) return OperationResult.Failure(r.ErrorCode ?? "error", r.Error ?? "Request failed.");

        return r.Data?.Deserialize<OperationResult>(RpcJson.Options) ?? OperationResult.Ok();
    }

    public void Fire(string operation, object payload) =>
        _ = _peer.CallAsync(_id, operation, payload, ReadTimeout).ContinueWith(_ => { });
}

internal sealed class DataProxy : IExtensionDataApi
{
    private readonly HostRpc _rpc;

    public DataProxy(HostRpc rpc) => _rpc = rpc;

    public async Task<IReadOnlyList<DeviceDto>> GetDevicesAsync(CancellationToken ct = default) =>
        await _rpc.ReadAsync<List<DeviceDto>>(RpcOperations.DevicesList, null, ct);

    public async Task<DeviceDto?> GetDeviceAsync(string id, CancellationToken ct = default)
    {
        try
        {
            return await _rpc.ReadAsync<DeviceDto>(RpcOperations.DevicesGet, new IdPayload(id), ct);
        }
        catch (ExtensionApiException ex) when (ex.Code == "not_found")
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<SetDto>> GetSetsAsync(CancellationToken ct = default) =>
        await _rpc.ReadAsync<List<SetDto>>(RpcOperations.SetsList, null, ct);

    public Task<OperationResult> CreateDeviceAsync(CreateDeviceRequest r, CancellationToken ct = default) =>
        _rpc.WriteAsync(RpcOperations.DevicesCreate, r, ct);

    public Task<OperationResult> UpdateDeviceAsync(UpdateDeviceRequest r, CancellationToken ct = default) =>
        _rpc.WriteAsync(RpcOperations.DevicesUpdate, r, ct);

    public Task<OperationResult> DeleteDeviceAsync(DeleteDeviceRequest r, CancellationToken ct = default) =>
        _rpc.WriteAsync(RpcOperations.DevicesDelete, r, ct);
}

internal sealed class UiProxy : IExtensionUiApi
{
    public UiProxy(IExtensionGridApi grid) => Grid = grid;

    public IExtensionGridApi Grid { get; }
}

internal sealed class GridProxy : IExtensionGridApi
{
    private readonly HostRpc _rpc;

    public GridProxy(HostRpc rpc) => _rpc = rpc;

    public Task<GridSnapshot> GetGridAsync(string gridId, CancellationToken ct = default) =>
        _rpc.ReadAsync<GridSnapshot>(RpcOperations.GridGet, new GridRequest(gridId), ct);

    public async Task RegisterColumnAsync(GridColumnDefinition column, CancellationToken ct = default)
    {
        var result = await _rpc.WriteAsync(RpcOperations.GridRegisterColumn, new RegisterColumnRequest("devices", column), ct);
        if (!result.Success) throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Column rejected.");
    }

    public async Task UnregisterColumnAsync(string columnId, CancellationToken ct = default)
    {
        var result = await _rpc.WriteAsync(RpcOperations.GridUnregisterColumn, new UnregisterColumnRequest("devices", columnId), ct);
        if (!result.Success) throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Request rejected.");
    }
}

internal sealed class LoggerProxy : IExtensionLogger
{
    private readonly HostRpc _rpc;

    public LoggerProxy(HostRpc rpc) => _rpc = rpc;

    public void Information(string message) => _rpc.Fire(RpcOperations.LogWrite, new LogRequest("info", message));
    public void Warning(string message) => _rpc.Fire(RpcOperations.LogWrite, new LogRequest("warn", message));
    public void Error(string message) => _rpc.Fire(RpcOperations.LogWrite, new LogRequest("error", message));
}