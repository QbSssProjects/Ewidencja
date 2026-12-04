using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Data;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Extensions.Runtime;
using EwidencjaHomeLab.Extensions.Security;
using EwidencjaHomeLab.Extensions.UI;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Extensions.Gateway;

/// <summary>
/// Extension Gateway: JEDYNE wejście żądań z workerów do aplikacji. Każde żądanie przechodzi:
/// tożsamość → katalog operacji → uprawnienie → limity → walidacja i polityki → potwierdzenie → Application Service → audyt.
/// Brak operacji w katalogu = brak możliwości jej wykonania (nie istnieje ścieżka na SQL ani na kontrolki).
/// </summary>
internal sealed class ExtensionGateway
{
    private enum Category
    {
        Read,
        Write,
        Delete,
        Ui,
        Log,
        Transfer
    }

    private sealed record Op(string? Permission, Category Category);

    private sealed class CallInfo
    {
        public string? Target, Permission, Details, Reason;
        public bool Succeeded = true;
    }

    private sealed class InvalidPayloadException : Exception
    {
    }

    private static readonly IReadOnlyDictionary<string, Op> Catalog = new Dictionary<string, Op>
    {
        [RpcOperations.DevicesList] = new(Permissions.DevicesRead, Category.Read),
        [RpcOperations.DevicesGet] = new(Permissions.DevicesRead, Category.Read),
        [RpcOperations.SetsList] = new(Permissions.SetsRead, Category.Read),
        [RpcOperations.DevicesCreate] = new(Permissions.DevicesCreate, Category.Write),
        [RpcOperations.DevicesUpdate] = new(Permissions.DevicesUpdate, Category.Write),
        [RpcOperations.DevicesDelete] = new(Permissions.DevicesDelete, Category.Delete),
        [RpcOperations.GridGet] = new(Permissions.UiDevicesRowsRead, Category.Ui),
        [RpcOperations.GridRegisterColumn] = new(Permissions.UiDevicesColumnsRegister, Category.Ui),
        [RpcOperations.GridUnregisterColumn] = new(Permissions.UiDevicesColumnsRegister, Category.Ui),
        [RpcOperations.LogWrite] = new(null, Category.Log),

        // API 1.1: zakładki, własny schemat i własne dane (zawsze w obrębie obiektów zarejestrowanych dla rozszerzenia)
        [RpcOperations.TabsRegister] = new(Permissions.UiTabsRegister, Category.Ui),
        [RpcOperations.TabsUnregister] = new(Permissions.UiTabsRegister, Category.Ui),
        [RpcOperations.SchemaState] = new(Permissions.ExtensionSchemaRead, Category.Read),
        [RpcOperations.SchemaPreview] = new(Permissions.ExtensionSchemaRead, Category.Read),
        [RpcOperations.SchemaObjects] = new(Permissions.ExtensionSchemaRead, Category.Read),
        [RpcOperations.SchemaMigrate] = new(Permissions.ExtensionSchemaMigrate, Category.Write),
        [RpcOperations.ExtDataList] = new(Permissions.ExtensionDataRead, Category.Read),
        [RpcOperations.ExtDataInsert] = new(Permissions.ExtensionDataWrite, Category.Write),
        [RpcOperations.ExtDataUpdate] = new(Permissions.ExtensionDataWrite, Category.Write),
        [RpcOperations.ExtDataDelete] = new(Permissions.ExtensionDataWrite, Category.Delete),
        [RpcOperations.ExtDataQuery] = new(Permissions.ExtensionDataRead, Category.Read),
        [RpcOperations.ExtDataCount] = new(Permissions.ExtensionDataRead, Category.Read),
        [RpcOperations.ExtDataBatch] = new(Permissions.ExtensionDataWrite, Category.Write),
        [RpcOperations.FilesBegin] = new(Permissions.FilesWrite, Category.Transfer),
        [RpcOperations.FilesAppend] = new(Permissions.FilesWrite, Category.Transfer),
        [RpcOperations.FilesCommit] = new(Permissions.FilesWrite, Category.Write),
        [RpcOperations.FilesAbort] = new(Permissions.FilesWrite, Category.Transfer),
        [RpcOperations.FilesInfo] = new(Permissions.FilesRead, Category.Read),
        [RpcOperations.FilesRead] = new(Permissions.FilesRead, Category.Transfer),
        [RpcOperations.FilesDelete] = new(Permissions.FilesWrite, Category.Write)
    };

    private readonly PermissionManager _perms;
    private readonly PolicyEngine _policy;
    private readonly ExtensionDataService _data;
    private readonly ExtensionGrid _devicesGrid;
    private readonly ExtensionAudit _audit;
    private readonly RuntimeLimits _limits;
    private readonly ExtensionDatabaseBridge _db;
    private readonly ExtensionTabRegistry _tabs;

    private readonly object _rateLock = new();
    private readonly Dictionary<(string, Category), Queue<DateTime>> _rate = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _parallel = new();
    private readonly ExtensionFileStore _files;


    public ExtensionGateway(
        PermissionManager perms, PolicyEngine policy, ExtensionDataService data, ExtensionGrid devicesGrid,
        ExtensionAudit audit, RuntimeLimits limits, ExtensionDatabaseBridge db, ExtensionTabRegistry tabs,
        ExtensionFileStore files)
    {
        _db = db;
        _tabs = tabs;
        _perms = perms;
        _policy = policy;
        _data = data;
        _devicesGrid = devicesGrid;
        _audit = audit;
        _limits = limits;
        _files = files;
    }

    /// <summary>Okno Tak/Nie hosta. Brak = operacje wymagające zgody są odrzucane.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    public Action<string>? Log { get; set; }

    public async Task<RpcResponse> HandleAsync(InstalledExtension ext, RpcRequest req, CancellationToken ct)
    {
        var info = new CallInfo();
        RpcResponse response;

        try
        {
            response = await DispatchAsync(ext, req, info, ct);
        }
        catch (InvalidPayloadException)
        {
            response = Fail(req, "invalid", "Invalid request payload.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            response = Fail(req, "error", "Internal error.");
        }

        if (req.Operation is not (RpcOperations.LogWrite or RpcOperations.FilesAppend or RpcOperations.FilesRead))
        {
            var success = response.Success && info.Succeeded;
            _audit.Record(new ExtensionAuditEntry(
                ext.Id, req.Operation, info.Target, DateTimeOffset.UtcNow, success,
                success ? null : response.Error ?? info.Reason, req.RequestId, info.Permission, info.Details));
        }

        return response;
    }

    private async Task<RpcResponse> DispatchAsync(InstalledExtension ext, RpcRequest req, CallInfo info,
        CancellationToken ct)
    {
        // 1) tożsamość i operacja z katalogu
        if (!string.Equals(req.ExtensionId, ext.Id, StringComparison.Ordinal))
            return Fail(req, "denied", "Extension id mismatch.");

        if (!Catalog.TryGetValue(req.Operation ?? "", out var op))
            return Fail(req, "unknown_operation", "Unknown operation.");

        // 2) uprawnienie (sprawdzane przy każdym żądaniu: odebranie działa od razu)
        info.Permission = op.Permission;
        if (op.Permission is not null && !_perms.IsGranted(ext.Id, op.Permission))
            return Fail(req, "denied", $"Permission not granted: {op.Permission}.");

        // 3) limity: częstotliwość i równoległość
        if (!TryAcquireRate(ext.Id, op.Category)) return Fail(req, "rate_limited", "Too many requests.");

        var slots = _parallel.GetOrAdd(ext.Id, _ => new SemaphoreSlim(_limits.MaxParallelRequests));
        if (!await slots.WaitAsync(0, ct)) return Fail(req, "rate_limited", "Too many parallel requests.");

        try
        {
            return await ExecuteAsync(ext, req, info, ct);
        }
        finally
        {
            slots.Release();
        }
    }

    private async Task<RpcResponse> ExecuteAsync(InstalledExtension ext, RpcRequest req, CallInfo info,
        CancellationToken ct)
    {
        switch (req.Operation)
        {
            case RpcOperations.DevicesList:
                return Ok(req, await _data.ListDevicesAsync());

            case RpcOperations.SetsList:
                return Ok(req, await _data.ListSetsAsync());

            case RpcOperations.DevicesGet:
            {
                var p = Parse<IdPayload>(req);
                info.Target = p.Id;
                var device = await _data.GetDeviceAsync(p.Id);
                return device is null ? Fail(req, "not_found", "Device does not exist.") : Ok(req, device);
            }

            case RpcOperations.DevicesCreate:
            {
                var r = Parse<CreateDeviceRequest>(req);
                return await WriteAsync(ext, req, info, r, r.Name, "create",
                    $"• Name: {r.Name}\n• Manufacturer: {r.Manufacturer}\n• Model: {r.Model}\n• SerialNumber: {r.SerialNumber}",
                    () => _data.CreateDeviceAsync(r));
            }

            case RpcOperations.DevicesUpdate:
            {
                var r = Parse<UpdateDeviceRequest>(req);
                var changes = string.Join("\n",
                    (r.Changes ?? new Dictionary<string, JsonElement>()).Select(c => $"• {c.Key} → {c.Value}"));
                return await WriteAsync(ext, req, info, r, r.DeviceId, "update", changes,
                    () => _data.UpdateDeviceAsync(ext.Id, r));
            }

            case RpcOperations.DevicesDelete:
            {
                var r = Parse<DeleteDeviceRequest>(req);
                return await WriteAsync(ext, req, info, r, r.DeviceId, "delete", r.Reason ?? "",
                    () => _data.DeleteDeviceAsync(ext.Id, r));
            }

            case RpcOperations.GridGet:
            {
                var r = Parse<GridRequest>(req);
                return r.GridId == _devicesGrid.Id
                    ? Ok(req, _devicesGrid.Snapshot())
                    : Fail(req, "not_found", "Unknown grid.");
            }

            case RpcOperations.GridRegisterColumn:
            {
                var r = Parse<RegisterColumnRequest>(req);
                if (r.GridId != _devicesGrid.Id) return Fail(req, "not_found", "Unknown grid.");

                info.Target = r.Column?.Id;
                var error = _devicesGrid.Register(ext.Id, r.Column!, _limits.MaxColumnsPerExtension);
                info.Succeeded = error is null;
                info.Reason = error;
                return Ok(req,
                    error is null ? OperationResult.Ok(r.Column!.Id) : OperationResult.Failure("invalid", error));
            }

            case RpcOperations.GridUnregisterColumn:
            {
                var r = Parse<UnregisterColumnRequest>(req);
                if (r.GridId != _devicesGrid.Id) return Fail(req, "not_found", "Unknown grid.");

                info.Target = r.ColumnId;
                var removed = _devicesGrid.Unregister(ext.Id, r.ColumnId);
                info.Succeeded = removed;
                return Ok(req,
                    removed
                        ? OperationResult.Ok(r.ColumnId)
                        : OperationResult.Failure("not_found", "Column does not exist or is not yours."));
            }

            case RpcOperations.TabsRegister:
            {
                var r = Parse<RegisterTabRequest>(req);
                info.Target = r.Tab?.Id;
                var error = _tabs.Register(ext.Id, ext.Name, ext.Manifest!, r.Tab);
                info.Succeeded = error is null;
                info.Reason = error;
                return Ok(req,
                    error is null ? OperationResult.Ok(r.Tab!.Id) : OperationResult.Failure("invalid", error));
            }

            case RpcOperations.TabsUnregister:
            {
                var r = Parse<UnregisterTabRequest>(req);
                info.Target = r.TabId;
                var removed = _tabs.Unregister(ext.Id, r.TabId);
                info.Succeeded = removed;
                return Ok(req,
                    removed
                        ? OperationResult.Ok(r.TabId)
                        : OperationResult.Failure("not_found", "Tab does not exist or is not yours."));
            }

            case RpcOperations.SchemaState:
                return Ok(req, await _db.StateAsync(ext.Package!, ct));

            case RpcOperations.SchemaPreview:
                if (!_db.HasActive || ext.Manifest!.Database is null)
                    return Ok(req, new MigrationPlanDto(ext.Id, Array.Empty<MigrationStepDto>()));
                return Ok(req, await _db.PreviewAsync(ext.Package!, ct));

            case RpcOperations.SchemaObjects:
                if (!_db.HasActive) return Ok(req, Array.Empty<ExtensionSchemaObjectDto>());
                return Ok(req, await _db.OwnedObjectsAsync(ext.Id, ct));

            case RpcOperations.SchemaMigrate:
                return await MigrateAsync(ext, req, info, Parse<MigrationRequest>(req), ct);

            case RpcOperations.ExtDataList:
            {
                var r = Parse<ExtensionRowsRequest>(req);
                info.Target = r.Table;
                if (!_db.HasActive) return Fail(req, "no_database", "No active database.");
                var rows = await _db.ListAsync(ext.Id, r, ct);
                return rows is null
                    ? Fail(req, "not_found", "Table does not exist or is not owned by the extension.")
                    : Ok(req, rows);
            }

            case RpcOperations.ExtDataInsert:
            {
                var r = Parse<ExtensionInsertRequest>(req);
                return await OwnDataAsync(req, info, r.Table, $"insert {r.Values?.Count ?? 0} values",
                    () => _db.InsertAsync(ext.Id, r, ct));
            }

            case RpcOperations.ExtDataUpdate:
            {
                var r = Parse<ExtensionUpdateRequest>(req);
                return await OwnDataAsync(req, info, r.Table,
                    $"update key {string.Join(",", r.Key?.Keys ?? Enumerable.Empty<string>())}",
                    () => _db.UpdateAsync(ext.Id, r, ct));
            }

            case RpcOperations.ExtDataDelete:
            {
                var r = Parse<ExtensionDeleteRequest>(req);
                return await OwnDataAsync(req, info, r.Table,
                    $"delete key {string.Join(",", r.Key?.Keys ?? Enumerable.Empty<string>())}",
                    () => _db.DeleteAsync(ext.Id, r, ct));
            }

            case RpcOperations.ExtDataQuery:
            {
                var r = Parse<ExtensionQueryRequest>(req);
                info.Target = r.Table;
                if (!_db.HasActive) return Fail(req, "no_database", "No active database.");
                try
                {
                    var rows = await _db.QueryAsync(ext.Id, r, ct);
                    return rows is null
                        ? Fail(req, "not_found", "Table does not exist or is not owned by the extension.")
                        : Ok(req, rows);
                }
                catch (InvalidDataException ex)
                {
                    info.Succeeded = false;
                    info.Reason = ex.Message;
                    return Fail(req, "invalid", ex.Message);
                }
            }

            case RpcOperations.ExtDataCount:
            {
                var r = Parse<ExtensionCountRequest>(req);
                info.Target = r.Table;
                if (!_db.HasActive) return Fail(req, "no_database", "No active database.");
                try
                {
                    var count = await _db.CountAsync(ext.Id, r, ct);
                    return count is null
                        ? Fail(req, "not_found", "Table does not exist or is not owned by the extension.")
                        : Ok(req, count);
                }
                catch (InvalidDataException ex)
                {
                    info.Succeeded = false;
                    info.Reason = ex.Message;
                    return Fail(req, "invalid", ex.Message);
                }
            }

            case RpcOperations.ExtDataBatch:
            {
                var r = Parse<ExtensionBatchRequest>(req);
                info.Target = "batch";
                info.Details = $"{r.Operations?.Count ?? 0} operations";
                if (!_db.HasActive) return Fail(req, "no_database", "No active database.");

                var prefixes = ext.Manifest?.Ids?.ToDictionary(i => i.Key, i => i.Prefix);
                var result = await _db.BatchAsync(ext.Id, r, prefixes, ct);
                info.Succeeded = result.Success;
                info.Reason = result.Error;
                return Ok(req, result);
            }

            case RpcOperations.FilesBegin:
            {
                var r = Parse<BeginUploadRequest>(req);
                info.Target = r.FileName;
                return await FileCall(req, info, () => Task.FromResult<object>(_files.Begin(ext.Id, r)));
            }

            case RpcOperations.FilesAppend:
            {
                var r = Parse<AppendChunkRequest>(req);
                return await FileCall(req, info, async () =>
                {
                    await _files.AppendAsync(ext.Id, r, ct);
                    return OperationResult.Ok();
                });
            }

            case RpcOperations.FilesCommit:
            {
                var r = Parse<UploadIdRequest>(req);
                return await FileCall(req, info, async () =>
                {
                    var file = await _files.CommitAsync(ext.Id, r.UploadId, ct);
                    info.Target = file.FileId;
                    info.Details = $"{file.Name}, {file.Size} B";
                    return file;
                });
            }

            case RpcOperations.FilesAbort:
            {
                var r = Parse<UploadIdRequest>(req);
                return await FileCall(req, info, () =>
                {
                    _files.Abort(ext.Id, r.UploadId);
                    return Task.FromResult<object>(OperationResult.Ok());
                });
            }

            case RpcOperations.FilesInfo:
            {
                var r = Parse<FileIdRequest>(req);
                info.Target = r.FileId;
                return await FileCall(req, info, async () => await _files.InfoAsync(ext.Id, r.FileId, ct));
            }

            case RpcOperations.FilesRead:
            {
                var r = Parse<ReadChunkRequest>(req);
                return await FileCall(req, info, async () => await _files.ReadAsync(ext.Id, r, ct));
            }

            case RpcOperations.FilesDelete:
            {
                var r = Parse<FileIdRequest>(req);
                info.Target = r.FileId;
                return await FileCall(req, info, async () =>
                {
                    await _files.DeleteAsync(ext.Id, r.FileId, ct);
                    return OperationResult.Ok();
                });
            }


            case RpcOperations.LogWrite:
            {
                var r = Parse<LogRequest>(req);
                var text = r.Message ?? "";
                Log?.Invoke($"[{ext.Name}] {(text.Length > 300 ? text[..300] : text)}");
                return Ok(req, OperationResult.Ok());
            }

            default:
                return Fail(req, "unknown_operation", "Unknown operation.");
        }
    }

    private async Task<RpcResponse> FileCall(RpcRequest req, CallInfo info, Func<Task<object>> run)
    {
        try
        {
            return Ok(req, await run());
        }
        catch (FileStoreException ex)
        {
            info.Succeeded = false;
            info.Reason = ex.Message;
            return Fail(req, ex.Code, ex.Message);
        }
    }

    /// <summary>Wspólna ścieżka zapisów: polityki → potwierdzenie użytkownika → Application Service.</summary>
    private async Task<RpcResponse> WriteAsync(
        InstalledExtension ext, RpcRequest req, CallInfo info, object request, string? target, string verb,
        string details,
        Func<Task<OperationResult>> execute)
    {
        info.Target = target;
        info.Details = details.Length > 500 ? details[..500] : details;

        var decision = _policy.Evaluate(ext.Id, req.Operation, request);
        if (!decision.Allowed)
        {
            info.Succeeded = false;
            info.Reason = decision.Reason;
            return Fail(req, decision.Code!, decision.Reason!);
        }

        if (decision.NeedsConfirmation)
        {
            var text = verb == "delete"
                ? Loc.T("ext_confirm_delete", ext.Name, target)
                : Loc.T("ext_confirm_write", ext.Name, Loc.T("ext_op_" + verb), target) + "\n\n" + details;

            if (Confirm is null || !await Confirm(text))
            {
                info.Succeeded = false;
                info.Reason = "The user rejected the operation.";
                return Fail(req, "user_rejected", info.Reason);
            }
        }

        var result = await execute();
        info.Succeeded = result.Success;
        info.Reason = result.Error;
        return Ok(req, result);
    }

    /// <summary>Dane we własnym schemacie: bez potwierdzeń (to dane rozszerzenia), ale z audytem i limitami.</summary>
    private async Task<RpcResponse> OwnDataAsync(RpcRequest req, CallInfo info, string? table, string details,
        Func<Task<OperationResult>> execute)
    {
        info.Target = table;
        info.Details = details;
        if (!_db.HasActive) return Fail(req, "no_database", "No active database.");

        var result = await execute();
        info.Succeeded = result.Success;
        info.Reason = result.Error;
        return Ok(req, result);
    }

    /// <summary>
    /// Prośba rozszerzenia o migrację własnego schematu. Decyduje użytkownik (podgląd planu); migracje usuwające dane
    /// są odrzucane – wykonuje się je wyłącznie z Menedżera rozszerzeń, z potwierdzeniem kopii zapasowej.
    /// </summary>
    private async Task<RpcResponse> MigrateAsync(InstalledExtension ext, RpcRequest req, CallInfo info,
        MigrationRequest r, CancellationToken ct)
    {
        info.Target = r.MigrationId;
        if (ext.Manifest!.Database is null) return Fail(req, "invalid", "The extension declares no database schema.");
        if (!_db.HasActive) return Fail(req, "no_database", "No active database.");

        var plan = await _db.PreviewAsync(ext.Package!, ct);
        var idx = plan.Steps.ToList().FindIndex(s => s.Id == r.MigrationId);
        if (idx < 0)
        {
            var state = await _db.StateAsync(ext.Package!, ct);
            return Ok(req,
                new MigrationResultDto(true, r.MigrationId, null, null, state.InstalledVersion)); // już wykonana
        }

        var steps = plan.Steps.Take(idx + 1).ToList();
        if (steps.Any(s => s.Destructive))
            return Fail(req, "destructive_requires_manager",
                "Destructive migrations can only be run from the Extension Manager.");
        if (steps.Any(s => s.Operations.Any(o => o.StartsWith("ERROR:", StringComparison.Ordinal))))
            return Fail(req, "invalid",
                string.Join("; ", steps.SelectMany(s => s.Operations).Where(o => o.StartsWith("ERROR:"))));

        var text = Loc.T("ext_confirm_migration_request", ext.Name, ext.Manifest.Database.Schema,
            string.Join("\n", steps.Select(s => $"• {s.Id}: {string.Join("; ", s.Operations.Take(8))}")));
        info.Details = text.Length > 500 ? text[..500] : text;
        if (Confirm is null || !await Confirm(text))
        {
            info.Succeeded = false;
            info.Reason = "The user rejected the operation.";
            return Fail(req, "user_rejected", info.Reason);
        }

        var outcome = await _db.ApplyAsync(ext.Package!, r.MigrationId, false, ct);
        info.Succeeded = outcome.Success;
        info.Reason = outcome.Error;
        return Ok(req,
            new MigrationResultDto(outcome.Success, r.MigrationId, outcome.Error, outcome.ErrorCode,
                outcome.SchemaVersion));
    }

    private bool TryAcquireRate(string extensionId, Category category)
    {
        var limit = category switch
        {
            Category.Delete => _limits.DeletesPerMinute,
            Category.Write => _limits.WritesPerMinute,
            Category.Log => _limits.ReadsPerMinute * 2,
            Category.Transfer => _limits.TransfersPerMinute,
            _ => _limits.ReadsPerMinute
        };

        var now = DateTime.UtcNow;
        lock (_rateLock)
        {
            if (!_rate.TryGetValue((extensionId, category), out var queue))
                _rate[(extensionId, category)] = queue = new Queue<DateTime>();

            while (queue.Count > 0 && now - queue.Peek() > TimeSpan.FromMinutes(1)) queue.Dequeue();
            if (queue.Count >= limit) return false;

            queue.Enqueue(now);
            return true;
        }
    }

    private static T Parse<T>(RpcRequest request) where T : class
    {
        if (request.Payload is not { } payload) throw new InvalidPayloadException();

        try
        {
            return payload.Deserialize<T>(RpcJson.Options) ?? throw new InvalidPayloadException();
        }
        catch (JsonException)
        {
            throw new InvalidPayloadException();
        }
    }

    private static RpcResponse Ok(RpcRequest request, object data)
    {
        return new RpcResponse(request.RequestId, true,
            JsonSerializer.SerializeToElement(data, data.GetType(), RpcJson.Options),
            null);
    }

    private static RpcResponse Fail(RpcRequest request, string code, string message)
    {
        return new RpcResponse(request.RequestId, false, null, message, code);
    }
}