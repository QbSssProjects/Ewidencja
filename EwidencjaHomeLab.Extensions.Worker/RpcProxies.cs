using System.Collections.Concurrent;
using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.SDK;

namespace EwidencjaHomeLab.Extensions.Worker;

/// <summary>Kontekst dla rozszerzenia: każde wywołanie to żądanie RPC do hosta, który decyduje o jego wykonaniu.</summary>
internal sealed class WorkerContext : IExtensionContext, IExtensionInformation
{
    public WorkerContext(RpcPeer peer, string extensionId, string directory)
    {
        ExtensionId = extensionId;
        var rpc = new HostRpc(peer, extensionId);
        Data = new DataProxy(rpc);
        ActionRegistry = new ActionsProxy(ExtensionLocalizer.FromDirectory(directory));
        UI = new UiProxy(new GridProxy(rpc), new TabsProxy(rpc), ActionRegistry);
        Logger = new LoggerProxy(rpc);
        Schema = new SchemaProxy(rpc);
        Storage = new StorageProxy(rpc);
        Files = new FilesProxy(rpc);
    }

    public string ExtensionId { get; }
    public string ApiVersion => ManifestValidator.SupportedApiVersion;
    public IExtensionDataApi Data { get; }
    public IExtensionUiApi UI { get; }
    public IExtensionLogger Logger { get; }
    public IExtensionSchemaApi Schema { get; }
    public IExtensionStorageApi Storage { get; }
    public IExtensionFilesApi Files { get; }
    public IExtensionInformation Information => this;
    internal ActionsProxy ActionRegistry { get; }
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

    public async Task<T> ReadAsync<T>(string operation, object? payload, CancellationToken ct, bool write = false)
    {
        var r = await _peer.CallAsync(_id, operation, payload, write ? WriteTimeout : ReadTimeout, ct);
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

    public void Fire(string operation, object payload)
    {
        _ = _peer.CallAsync(_id, operation, payload, ReadTimeout).ContinueWith(_ => { });
    }
}

internal sealed class DataProxy : IExtensionDataApi
{
    private readonly HostRpc _rpc;

    public DataProxy(HostRpc rpc)
    {
        _rpc = rpc;
    }

    public async Task<IReadOnlyList<DeviceDto>> GetDevicesAsync(CancellationToken ct = default)
    {
        return await _rpc.ReadAsync<List<DeviceDto>>(RpcOperations.DevicesList, null, ct);
    }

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

    public async Task<IReadOnlyList<SetDto>> GetSetsAsync(CancellationToken ct = default)
    {
        return await _rpc.ReadAsync<List<SetDto>>(RpcOperations.SetsList, null, ct);
    }

    public Task<OperationResult> CreateDeviceAsync(CreateDeviceRequest r, CancellationToken ct = default)
    {
        return _rpc.WriteAsync(RpcOperations.DevicesCreate, r, ct);
    }

    public Task<OperationResult> UpdateDeviceAsync(UpdateDeviceRequest r, CancellationToken ct = default)
    {
        return _rpc.WriteAsync(RpcOperations.DevicesUpdate, r, ct);
    }

    public Task<OperationResult> DeleteDeviceAsync(DeleteDeviceRequest r, CancellationToken ct = default)
    {
        return _rpc.WriteAsync(RpcOperations.DevicesDelete, r, ct);
    }
}

internal sealed class UiProxy : IExtensionUiApi
{
    public UiProxy(IExtensionGridApi grid, IExtensionTabsApi tabs, IExtensionActionsApi actions)
    {
        Grid = grid;
        Tabs = tabs;
        Actions = actions;
    }

    public IExtensionGridApi Grid { get; }
    public IExtensionTabsApi Tabs { get; }
    public IExtensionActionsApi Actions { get; }
}

internal sealed class TabsProxy : IExtensionTabsApi
{
    private readonly HostRpc _rpc;

    public TabsProxy(HostRpc rpc)
    {
        _rpc = rpc;
    }

    public async Task RegisterTabAsync(ExtensionTabDefinition definition, CancellationToken ct = default)
    {
        var result = await _rpc.WriteAsync(RpcOperations.TabsRegister, new RegisterTabRequest(definition), ct);
        if (!result.Success)
            throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Tab rejected.");
    }

    public async Task UnregisterTabAsync(string tabId, CancellationToken ct = default)
    {
        var result = await _rpc.WriteAsync(RpcOperations.TabsUnregister, new UnregisterTabRequest(tabId), ct);
        if (!result.Success)
            throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Request rejected.");
    }
}

internal sealed class SchemaProxy : IExtensionSchemaApi
{
    private readonly HostRpc _rpc;

    public SchemaProxy(HostRpc rpc)
    {
        _rpc = rpc;
    }

    public Task<ExtensionSchemaStateDto> GetSchemaStateAsync(CancellationToken ct = default)
    {
        return _rpc.ReadAsync<ExtensionSchemaStateDto>(RpcOperations.SchemaState, null, ct);
    }

    public Task<MigrationPlanDto> PreviewMigrationsAsync(CancellationToken ct = default)
    {
        return _rpc.ReadAsync<MigrationPlanDto>(RpcOperations.SchemaPreview, null, ct);
    }

    // migracja może czekać na decyzję użytkownika w oknie hosta, więc limit czasu jak dla zapisów
    public Task<MigrationResultDto> RequestMigrationAsync(string migrationId, CancellationToken ct = default)
    {
        return _rpc.ReadAsync<MigrationResultDto>(RpcOperations.SchemaMigrate, new MigrationRequest(migrationId), ct,
            true);
    }

    public async Task<IReadOnlyList<ExtensionSchemaObjectDto>> GetOwnedObjectsAsync(CancellationToken ct = default)
    {
        return await _rpc.ReadAsync<List<ExtensionSchemaObjectDto>>(RpcOperations.SchemaObjects, null, ct);
    }
}

internal sealed class StorageProxy : IExtensionStorageApi
{
    public Task<ExtensionRowsDto> QueryAsync(ExtensionQueryRequest query, CancellationToken ct = default)
    {
        return _rpc.ReadAsync<ExtensionRowsDto>(RpcOperations.ExtDataQuery, query, ct);
    }

    public async Task<long> CountAsync(string table, IReadOnlyList<QueryFilter>? where = null,
        CancellationToken ct = default)
    {
        return (await _rpc.ReadAsync<CountDto>(RpcOperations.ExtDataCount, new ExtensionCountRequest(table, where), ct))
            .Count;
    }

    public async Task<BatchResultDto> BatchAsync(IReadOnlyList<BatchOperation> operations,
        CancellationToken ct = default)
    {
        try
        {
            return await _rpc.ReadAsync<BatchResultDto>(RpcOperations.ExtDataBatch,
                new ExtensionBatchRequest(operations), ct, true);
        }
        catch (ExtensionApiException ex)
        {
            return new BatchResultDto(false, Array.Empty<string?>(), ex.Message, ex.Code,
                null); // np. rate_limited, denied
        }
    }

    public Task<OperationResult> UpdateAsync(string table, IReadOnlyDictionary<string, JsonElement> key,
        IReadOnlyDictionary<string, JsonElement> values, long expectedVersion, CancellationToken ct = default)
    {
        return _rpc.WriteAsync(RpcOperations.ExtDataUpdate,
            new ExtensionUpdateRequest(table, key, values, expectedVersion), ct);
    }

    private readonly HostRpc _rpc;

    public StorageProxy(HostRpc rpc)
    {
        _rpc = rpc;
    }

    public Task<ExtensionRowsDto> ListAsync(string table, int limit = 100, int offset = 0,
        CancellationToken ct = default)
    {
        return _rpc.ReadAsync<ExtensionRowsDto>(RpcOperations.ExtDataList,
            new ExtensionRowsRequest(table, limit, offset), ct);
    }

    public Task<OperationResult> InsertAsync(string table, IReadOnlyDictionary<string, JsonElement> values,
        CancellationToken ct = default)
    {
        return _rpc.WriteAsync(RpcOperations.ExtDataInsert, new ExtensionInsertRequest(table, values), ct);
    }

    public Task<OperationResult> UpdateAsync(string table, IReadOnlyDictionary<string, JsonElement> key,
        IReadOnlyDictionary<string, JsonElement> values, CancellationToken ct = default)
    {
        return _rpc.WriteAsync(RpcOperations.ExtDataUpdate, new ExtensionUpdateRequest(table, key, values), ct);
    }

    public Task<OperationResult> DeleteAsync(string table, IReadOnlyDictionary<string, JsonElement> key,
        CancellationToken ct = default)
    {
        return _rpc.WriteAsync(RpcOperations.ExtDataDelete, new ExtensionDeleteRequest(table, key), ct);
    }
}

internal sealed class GridProxy : IExtensionGridApi
{
    private readonly HostRpc _rpc;

    public GridProxy(HostRpc rpc)
    {
        _rpc = rpc;
    }

    public Task<GridSnapshot> GetGridAsync(string gridId, CancellationToken ct = default)
    {
        return _rpc.ReadAsync<GridSnapshot>(RpcOperations.GridGet, new GridRequest(gridId), ct);
    }

    public async Task RegisterColumnAsync(GridColumnDefinition column, CancellationToken ct = default)
    {
        var result = await _rpc.WriteAsync(RpcOperations.GridRegisterColumn,
            new RegisterColumnRequest("devices", column), ct);
        if (!result.Success)
            throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Column rejected.");
    }

    public async Task UnregisterColumnAsync(string columnId, CancellationToken ct = default)
    {
        var result = await _rpc.WriteAsync(RpcOperations.GridUnregisterColumn,
            new UnregisterColumnRequest("devices", columnId), ct);
        if (!result.Success)
            throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Request rejected.");
    }
}

internal sealed class LoggerProxy : IExtensionLogger
{
    private readonly HostRpc _rpc;

    public LoggerProxy(HostRpc rpc)
    {
        _rpc = rpc;
    }

    public void Information(string message)
    {
        _rpc.Fire(RpcOperations.LogWrite, new LogRequest("info", message));
    }

    public void Warning(string message)
    {
        _rpc.Fire(RpcOperations.LogWrite, new LogRequest("warn", message));
    }

    public void Error(string message)
    {
        _rpc.Fire(RpcOperations.LogWrite, new LogRequest("error", message));
    }
}

internal sealed class ActionsProxy : IExtensionActionsApi
{
    private readonly IExtensionLocalizer _localizer;

    public ActionsProxy(IExtensionLocalizer localizer)
    {
        _localizer = localizer;
    }

    private readonly ConcurrentDictionary<string, ActionHandler> _handlers = new(StringComparer.Ordinal);

    public void Register(string actionId, ActionHandler handler)
    {
        ArgumentNullException.ThrowIfNull(handler);
        _handlers[actionId] = handler;
    }

    public async Task<ActionResult> InvokeAsync(ActionInvocation invocation, CancellationToken ct)
    {
        if (!_handlers.TryGetValue(invocation.ActionId, out var handler))
            return ActionResult.Fail("not_found", $"No handler registered for action {invocation.ActionId}.");

        try
        {
            var context = new ActionContext(invocation.ActionId, invocation.TabId, invocation.RowKey,
                invocation.Values ?? new Dictionary<string, JsonElement>(), invocation.Language, _localizer);
            return await handler(context, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ExtensionApiException ex)
        {
            return ActionResult.Fail(ex.Code, ex.Message);
        }
        catch (Exception ex)
        {
            return ActionResult.Fail("error", ex.Message);
        }
    }
}

internal sealed class FilesProxy : IExtensionFilesApi
{
    private readonly HostRpc _rpc;

    public FilesProxy(HostRpc rpc)
    {
        _rpc = rpc;
    }

    public Task<StoredFileDto> GetInfoAsync(string fileId, CancellationToken ct = default)
    {
        return _rpc.ReadAsync<StoredFileDto>(RpcOperations.FilesInfo, new FileIdRequest(fileId), ct);
    }

    public async Task<Stream> OpenReadAsync(string fileId, CancellationToken ct = default)
    {
        return new ChunkedReadStream(_rpc, await GetInfoAsync(fileId, ct));
    }

    public async Task<StoredFileDto> WriteAsync(string fileName, Stream content, CancellationToken ct = default)
    {
        var begin = await _rpc.ReadAsync<BeginUploadDto>(
            RpcOperations.FilesBegin,
            new BeginUploadRequest(fileName, content.CanSeek ? content.Length - content.Position : null), ct);

        try
        {
            var buffer = new byte[Math.Min(begin.MaxChunkBytes, FileLimits.MaxChunkBytes)];
            long offset = 0;
            int read;
            while ((read = await ReadFullAsync(content, buffer, ct)) > 0)
            {
                var result = await _rpc.WriteAsync(
                    RpcOperations.FilesAppend,
                    new AppendChunkRequest(begin.UploadId, offset, Convert.ToBase64String(buffer, 0, read)), ct);
                if (!result.Success)
                    throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Upload failed.");
                offset += read;
            }

            return await _rpc.ReadAsync<StoredFileDto>(RpcOperations.FilesCommit, new UploadIdRequest(begin.UploadId),
                ct, true);
        }
        catch
        {
            await _rpc.WriteAsync(RpcOperations.FilesAbort, new UploadIdRequest(begin.UploadId),
                CancellationToken.None);
            throw;
        }
    }

    public Task<StoredFileDto> WriteAllBytesAsync(string fileName, ReadOnlyMemory<byte> content,
        CancellationToken ct = default)
    {
        return WriteAsync(fileName, new MemoryStream(content.ToArray(), false), ct);
    }

    public async Task DeleteAsync(string fileId, CancellationToken ct = default)
    {
        var result = await _rpc.WriteAsync(RpcOperations.FilesDelete, new FileIdRequest(fileId), ct);
        if (!result.Success)
            throw new ExtensionApiException(result.ErrorCode ?? "error", result.Error ?? "Delete failed.");
    }

    private static async Task<int> ReadFullAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var n = await stream.ReadAsync(buffer.AsMemory(total), ct);
            if (n == 0) break;
            total += n;
        }

        return total;
    }
}

/// <summary>Strumień do odczytu z Seek: pobiera z hosta bloki do 512 KB i trzyma ostatni w pamięci.</summary>
internal sealed class ChunkedReadStream : Stream
{
    private readonly HostRpc _rpc;
    private readonly string _fileId;
    private readonly long _length;
    private byte[] _block = Array.Empty<byte>();
    private long _blockStart = -1;
    private long _position;

    public ChunkedReadStream(HostRpc rpc, StoredFileDto info)
    {
        _rpc = rpc;
        _fileId = info.FileId;
        _length = info.Size;
    }

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => _length;

    public override long Position
    {
        get => _position;
        set => _position = Math.Clamp(value, 0, _length);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken ct = default)
    {
        if (_position >= _length || destination.Length == 0) return 0;

        if (_position < _blockStart || _position >= _blockStart + _block.Length) await LoadBlockAsync(_position, ct);

        var offset = (int)(_position - _blockStart);
        var n = Math.Min(destination.Length, _block.Length - offset);
        _block.AsMemory(offset, n).CopyTo(destination);
        _position += n;
        return n;
    }

    private async Task LoadBlockAsync(long start, CancellationToken ct)
    {
        var chunk = await _rpc.ReadAsync<FileChunkDto>(
            RpcOperations.FilesRead, new ReadChunkRequest(_fileId, start, FileLimits.MaxChunkBytes), ct);
        _block = Convert.FromBase64String(chunk.Data);
        _blockStart = start;
        if (_block.Length == 0) throw new EndOfStreamException("The host returned an empty chunk.");
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        return ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        Position = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _length + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        return _position;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value)
    {
        throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        throw new NotSupportedException();
    }
}