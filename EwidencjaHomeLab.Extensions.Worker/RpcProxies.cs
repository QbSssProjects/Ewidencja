using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.SDK;
using System.Collections.Concurrent;

namespace EwidencjaHomeLab.Extensions.Worker;

/// <summary>Kontekst dla rozszerzenia: każde wywołanie to żądanie RPC do hosta, który decyduje o jego wykonaniu.</summary>
internal sealed class WorkerContext : IExtensionContext, IExtensionInformation
{
    public WorkerContext(RpcPeer peer, string extensionId)
    {
        ExtensionId = extensionId;
        var rpc = new HostRpc(peer, extensionId);
        Data = new DataProxy(rpc);
        Actions = new ActionsProxy(rpc);
        UI = new UiProxy(new GridProxy(rpc), Actions);
        Logger = new LoggerProxy(rpc);
    }

    public string ExtensionId { get; }
    internal ActionsProxy Actions { get; }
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
    public async Task<IReadOnlyList<DatasetInfoDto>> GetDatasetsAsync(CancellationToken ct = default) =>
        await _rpc.ReadAsync<List<DatasetInfoDto>>(RpcOperations.DatasetsList, null, ct);

    public Task<DatasetPageDto> GetDatasetPageAsync(DatasetRequest request, CancellationToken ct = default) =>
        _rpc.ReadAsync<DatasetPageDto>(RpcOperations.DatasetsGet, request, ct);

    public Task<OperationResult> CreateDeviceAsync(CreateDeviceRequest r, CancellationToken ct = default) =>
        _rpc.WriteAsync(RpcOperations.DevicesCreate, r, ct);

    public Task<OperationResult> UpdateDeviceAsync(UpdateDeviceRequest r, CancellationToken ct = default) =>
        _rpc.WriteAsync(RpcOperations.DevicesUpdate, r, ct);

    public Task<OperationResult> DeleteDeviceAsync(DeleteDeviceRequest r, CancellationToken ct = default) =>
        _rpc.WriteAsync(RpcOperations.DevicesDelete, r, ct);
}

internal sealed class UiProxy : IExtensionUiApi
{
    public UiProxy(IExtensionGridApi grid, IExtensionActionsApi actions)
    {
        Grid = grid;
        Actions = actions;
    }

    public IExtensionGridApi Grid { get; }
    public IExtensionActionsApi Actions { get; }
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

/// <summary>Rejestr przycisków rozszerzenia: deklaracja idzie do hosta, a procedura obsługi zostaje tutaj, w procesie rozszerzenia.</summary>
internal sealed class ActionsProxy : IExtensionActionsApi
{
    private readonly HostRpc _rpc;
    private readonly ConcurrentDictionary<string, ActionHandler> _handlers = new();

    public ActionsProxy(HostRpc rpc) => _rpc = rpc;

    public async Task RegisterAsync(ActionDefinition action, ActionHandler handler, CancellationToken ct = default)
    {
        _handlers[action.Id] = handler;

        var result = await _rpc.WriteAsync(RpcOperations.ActionRegister, new RegisterActionRequest(action), ct);
        if (!result.Success)
        {
            _handlers.TryRemove(action.Id, out _);
            throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Action rejected.");
        }
    }

    public async Task UnregisterAsync(string actionId, CancellationToken ct = default)
    {
        _handlers.TryRemove(actionId, out _);

        var result = await _rpc.WriteAsync(RpcOperations.ActionUnregister, new UnregisterActionRequest(actionId), ct);
        if (!result.Success) throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Request rejected.");
    }

    /// <summary>Wywołane przez hosta po kliknięciu. Wyjątek w kodzie rozszerzenia kończy się wynikiem „niepowodzenie”, nie awarią procesu.</summary>
    public async Task<ActionResult> InvokeAsync(ActionInvocation invocation, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(invocation.ActionId, out var handler))
            return new ActionResult(false, "Unknown action.");

        try
        {
            var context = new ActionInvocationContext(
                invocation.InvocationId, invocation.ActionId, invocation.DeviceId, new FilesProxy(_rpc, invocation.InvocationId));
            return await handler(context, ct);
        }
        catch (Exception ex)
        {
            return new ActionResult(false, ex.Message);
        }
    }
}

internal sealed class FilesProxy : IExtensionFilesApi
{
    private readonly HostRpc _rpc;
    private readonly string _invocationId;

    public FilesProxy(HostRpc rpc, string invocationId)
    {
        _rpc = rpc;
        _invocationId = invocationId;
    }

    public Task<OperationResult> SaveAsync(string fileName, byte[] content, FileSaveMode mode = FileSaveMode.Ask, CancellationToken ct = default) =>
        _rpc.WriteAsync(RpcOperations.FilesSave, new FileSaveRequest(_invocationId, fileName, content, mode), ct);
}

internal sealed class LoggerProxy : IExtensionLogger
{
    private readonly HostRpc _rpc;

    public LoggerProxy(HostRpc rpc) => _rpc = rpc;

    public void Information(string message) => _rpc.Fire(RpcOperations.LogWrite, new LogRequest("info", message));
    public void Warning(string message) => _rpc.Fire(RpcOperations.LogWrite, new LogRequest("warn", message));
    public void Error(string message) => _rpc.Fire(RpcOperations.LogWrite, new LogRequest("error", message));
}