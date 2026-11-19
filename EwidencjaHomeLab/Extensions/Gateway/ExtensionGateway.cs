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
using EwidencjaHomeLab.Extensions.Files;

namespace EwidencjaHomeLab.Extensions.Gateway;

/// <summary>
/// Extension Gateway: JEDYNE wejście żądań z workerów do aplikacji. Każde żądanie przechodzi:
/// tożsamość → katalog operacji → uprawnienie → limity → walidacja i polityki → potwierdzenie → Application Service → audyt.
/// Brak operacji w katalogu = brak możliwości jej wykonania (nie istnieje ścieżka na SQL ani na kontrolki).
/// </summary>
internal sealed class ExtensionGateway
{
    private enum Category { Read, Write, Delete, Ui, File, FileChunk, Log }

    private sealed record Op(string? Permission, Category Category);

    private sealed class CallInfo
    {
        public string? Target, Permission, Details, Reason;
        public bool Succeeded = true;
        public InvocationTracker.Invocation? Invocation;   // akcja użytkownika, w ramach której przyszło żądanie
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
        [RpcOperations.ActionRegister] = new(Permissions.UiDevicesActionsRegister, Category.Ui),
        [RpcOperations.ActionUnregister] = new(Permissions.UiDevicesActionsRegister, Category.Ui),
        [RpcOperations.FilesSave] = new(Permissions.FilesExport, Category.File),
        [RpcOperations.DatasetsList] = new(null, Category.Read),   // uprawnienia zależą od datasetu: sprawdzane niżej
        [RpcOperations.DatasetsGet] = new(null, Category.Read),
        [RpcOperations.SetsCreate] = new(Permissions.SetsCreate, Category.Write),
        [RpcOperations.SetsUpdate] = new(Permissions.SetsUpdate, Category.Write),
        [RpcOperations.SetsDelete] = new(Permissions.SetsDelete, Category.Delete),
        [RpcOperations.ParametersSetValues] = new(Permissions.ParametersWrite, Category.Write),
        [RpcOperations.FilesBegin] = new(Permissions.FilesExport, Category.File),
        [RpcOperations.FilesAppend] = new(Permissions.FilesExport, Category.FileChunk),
        [RpcOperations.FilesCommit] = new(Permissions.FilesExport, Category.FileChunk),
        [RpcOperations.FilesAbort] = new(Permissions.FilesExport, Category.FileChunk),

    };

    private readonly PermissionManager _perms;
    private readonly PolicyEngine _policy;
    private readonly ExtensionDataService _data;
    private readonly ExtensionGrid _devicesGrid;
    private readonly ExtensionAudit _audit;
    private readonly RuntimeLimits _limits;
    private readonly ExtensionActions _actions;
    private readonly FileExportService _files;
    private readonly InvocationTracker _invocations;
    private readonly FileUploadService _uploads;
    
    private readonly DatasetService _datasets;

    private readonly object _rateLock = new();
    private readonly Dictionary<(string, Category), Queue<DateTime>> _rate = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _parallel = new();
    
    

    public ExtensionGateway(
        PermissionManager perms, PolicyEngine policy, ExtensionDataService data, ExtensionGrid devicesGrid,
        ExtensionActions actions, FileExportService files, FileUploadService uploads, InvocationTracker invocations,
        DatasetService datasets, ExtensionAudit audit, RuntimeLimits limits)
    {
        _datasets = datasets;
        _actions = actions;
        _files = files;
        _uploads = uploads;                          // <-- brakowało
        _invocations = invocations;
        _perms = perms;
        _policy = policy;
        _data = data;
        _devicesGrid = devicesGrid;
        _audit = audit;
        _limits = limits;
    }

    /// <summary>Okno Tak/Nie hosta. Brak = operacje wymagające zgody są odrzucane.</summary>
    public Func<string, Task<bool>>? Confirm { get; set; }

    public Action<string>? Log { get; set; }

    public async Task<RpcOperations.RpcResponse> HandleAsync(InstalledExtension ext, RpcOperations.RpcRequest req, CancellationToken ct)
    {
        var info = new CallInfo();
        RpcOperations.RpcResponse response;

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

        if (req.Operation != RpcOperations.LogWrite)
        {
            var success = response.Success && info.Succeeded;
            _audit.Record(new ExtensionAuditEntry(
                ext.Id, req.Operation, info.Target, DateTimeOffset.UtcNow, success,
                success ? null : response.Error ?? info.Reason, req.RequestId, info.Permission, info.Details));
        }

        return response;
    }

    private async Task<RpcOperations.RpcResponse> DispatchAsync(InstalledExtension ext, RpcOperations.RpcRequest req, CallInfo info,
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

        // 3) limity: częstotliwość i równoległość. Zmiany danych w akcji, na którą użytkownik się zgodził, mają własny limit (na akcję)
        info.Invocation = req.InvocationId is null ? null : _invocations.Get(ext.Id, req.InvocationId);

        var coveredByApproval = op.Category == Category.Write && info.Invocation is { WritesApproved: true };
        if (!coveredByApproval && !TryAcquireRate(ext.Id, op.Category)) return Fail(req, "rate_limited", "Too many requests.");
        return await ExecuteAsync(ext, req, info, ct);
        
        
    }

    private async Task<RpcOperations.RpcResponse> ExecuteAsync(InstalledExtension ext, RpcOperations.RpcRequest req, CallInfo info,
        CancellationToken ct)
    {
        switch (req.Operation)
        {
            case RpcOperations.DevicesList:
                return Ok(req, await _data.ListDevicesAsync());

            case RpcOperations.SetsList:
                return Ok(req, await _data.ListSetsAsync());
            
            case RpcOperations.DatasetsList:
                return Ok(req, _datasets.Describe(p => _perms.IsGranted(ext.Id, p)));

            case RpcOperations.DatasetsGet:
            {
                var r = Parse<DatasetRequest>(req);
                info.Target = r.Name;

                // dataset złożony z kilku źródeł wymaga WSZYSTKICH ich uprawnień (np. devices-wide: urządzenia i parametry)
                var required = DatasetService.RequiredPermissions(r.Name ?? "");
                if (required is null) return Fail(req, "not_found", "Unknown dataset.");

                info.Permission = string.Join(",", required);
                var missing = required.FirstOrDefault(p => !_perms.IsGranted(ext.Id, p));
                if (missing is not null) return Fail(req, "denied", $"Permission not granted: {missing}.");

                var (page, code, error) = await _datasets.GetPageAsync(r);
                if (page is null)
                {
                    info.Succeeded = false;
                    info.Reason = error;
                    return Fail(req, code!, error!);
                }

                info.Details = $"offset={page.Offset}; rows={page.Rows.Count}; total={page.TotalRows}";
                return Ok(req, page);
            }
            

            case RpcOperations.DevicesGet:
            {
                var p = Parse<RpcOperations.IdPayload>(req);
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
            
            case RpcOperations.SetsCreate:
{
    var r = Parse<CreateSetRequest>(req);
    return await WriteAsync(ext, req, info, r, r.Name, "create-set",
        $"• Name: {r.Name}\n• Description: {r.Description}", () => _data.CreateSetAsync(r));
}

case RpcOperations.SetsUpdate:
{
    var r = Parse<UpdateSetRequest>(req);
    var changes = string.Join("\n", (r.Changes ?? new Dictionary<string, JsonElement>()).Select(c => $"• {c.Key} → {c.Value}"));
    return await WriteAsync(ext, req, info, r, r.SetId, "update-set", changes, () => _data.UpdateSetAsync(ext.Id, r));
}

case RpcOperations.SetsDelete:
{
    var r = Parse<DeleteSetRequest>(req);
    return await WriteAsync(ext, req, info, r, r.SetId, "delete-set", r.Reason ?? "", () => _data.DeleteSetAsync(ext.Id, r));
}

case RpcOperations.ParametersSetValues:
{
    var r = Parse<SetParameterValuesRequest>(req);

    // zmiana parametrów obiektu wymaga także prawa do zmiany samego obiektu
    var objectPermission = r.Target == "set" ? Permissions.SetsUpdate : Permissions.DevicesUpdate;
    if (!_perms.IsGranted(ext.Id, objectPermission))
        return Fail(req, "denied", $"Permission not granted: {objectPermission}.");

    var lines = string.Join("\n", r.Values.Select(v => $"• #{v.ParameterId}: {(v.Values is { Count: > 0 } ? string.Join(", ", v.Values) : "∅")}{(v.Unit is null ? "" : " " + v.Unit)}"));
    return await WriteAsync(ext, req, info, r, $"{r.Target}:{r.ObjectId}", "set-parameters", lines, () => _data.SetParameterValuesAsync(ext.Id, r));
}

case RpcOperations.FilesBegin:
{
    var r = Parse<FileBeginRequest>(req);
    info.Target = r.FileName;

    var invocation = _invocations.Get(ext.Id, r.InvocationId);
    if (invocation is null) return Fail(req, "denied", "Files can only be saved while a user-initiated action is running.");

    if (r.Mode == FileSaveMode.ExportFolder && !_perms.IsGranted(ext.Id, Permissions.FilesExportFolder))
        return Fail(req, "denied", $"Permission not granted: {Permissions.FilesExportFolder}.");

    if (Interlocked.Increment(ref invocation.FilesSaved) > _limits.MaxFilesPerInvocation)
        return Fail(req, "rate_limited", "Too many files in one action.");

    var result = _uploads.Begin(ext.Id, ext.Name, invocation.Id, r);
    info.Succeeded = result.Success;
    info.Reason = result.Error;
    info.Details = $"mode={r.Mode}; chunked";
    return Ok(req, result);
}

case RpcOperations.FilesAppend:
{
    var r = Parse<FileAppendRequest>(req);
    info.Target = r.UploadId;
    var result = await _uploads.AppendAsync(ext.Id, r, _limits);
    info.Succeeded = result.Success;
    info.Reason = result.Error;
    return Ok(req, result);
}

case RpcOperations.FilesCommit:
{
    var r = Parse<FileCommitRequest>(req);
    info.Target = r.UploadId;

    var (result, path, sha) = await _uploads.CommitAsync(ext.Id, r);
    info.Succeeded = result.Success;
    info.Reason = result.Error;
    info.Details = $"size={r.TotalBytes}; sha256={sha}; path={path}";

    if (result.Success) Log?.Invoke(Loc.T("ext_file_saved", ext.Name, result.Id));
    return Ok(req, result);
}

case RpcOperations.FilesAbort:
{
    var r = Parse<FileAbortRequest>(req);
    info.Target = r.UploadId;
    return Ok(req, _uploads.Abort(ext.Id, r.UploadId));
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
            
            case RpcOperations.ActionRegister:
            {
                var r = Parse<RegisterActionRequest>(req);
                info.Target = r.Action?.Id;
                var error = _actions.Register(ext.Id, r.Action!, _limits.MaxActionsPerExtension);
                info.Succeeded = error is null;
                info.Reason = error;
                return Ok(req, error is null ? OperationResult.Ok(r.Action!.Id) : OperationResult.Failure("invalid", error));
            }

            case RpcOperations.ActionUnregister:
            {
                var r = Parse<UnregisterActionRequest>(req);
                info.Target = r.ActionId;
                var removed = _actions.Unregister(ext.Id, r.ActionId);
                info.Succeeded = removed;
                return Ok(req, removed ? OperationResult.Ok(r.ActionId) : OperationResult.Failure("not_found", "Action does not exist or is not yours."));
            }

            case RpcOperations.FilesSave:
            {
                var r = Parse<FileSaveRequest>(req);
                info.Target = r.FileName;

                // zapis tylko w trakcie akcji wywołanej kliknięciem tego użytkownika
                var invocation = _invocations.Get(ext.Id, r.InvocationId);
                if (invocation is null)
                    return Fail(req, "denied", "Files can only be saved while a user-initiated action is running.");

                if (r.Mode == FileSaveMode.ExportFolder && !_perms.IsGranted(ext.Id, Permissions.FilesExportFolder))
                    return Fail(req, "denied", $"Permission not granted: {Permissions.FilesExportFolder}.");

                if (Interlocked.Increment(ref invocation.FilesSaved) > _limits.MaxFilesPerInvocation)
                    return Fail(req, "rate_limited", "Too many files in one action.");

                var (result, path) = r.Mode == FileSaveMode.ExportFolder
                    ? await _files.SaveToFolderAsync(ext.Id, r.FileName, r.Content, _limits.MaxFileBytes)
                    : await _files.SaveWithDialogAsync(ext.Name, r.FileName, r.Content, _limits.MaxFileBytes);

                info.Succeeded = result.Success;
                info.Reason = result.Error;
                info.Details = $"mode={r.Mode}; size={r.Content?.Length ?? 0}; path={path}";

                if (result.Success) Log?.Invoke(Loc.T("ext_file_saved", ext.Name, result.Id));
                return Ok(req, result);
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

    /// <summary>Wspólna ścieżka zapisów: polityki → potwierdzenie użytkownika → Application Service.</summary>
    private async Task<RpcOperations.RpcResponse> WriteAsync(
        InstalledExtension ext, RpcOperations.RpcRequest req, CallInfo info, object request, string? target, string verb,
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
            var destructive = verb is "delete" or "delete-set";
            var invocation = info.Invocation;

            if (!destructive && invocation is { WritesDenied: true })
            {
                info.Succeeded = false;
                info.Reason = "The user rejected changes from this action.";
                return Fail(req, "user_rejected", info.Reason);
            }

            if (!destructive && invocation is { WritesApproved: true })
            {
                // jedno potwierdzenie na akcję, ale z limitem liczby zmian
                if (Interlocked.Increment(ref invocation.Writes) > _limits.MaxWritesPerInvocation)
                    return Fail(req, "rate_limited", "Too many changes in one action.");
            }
            else
            {
                var text = verb switch
                {
                    "delete" => Loc.T("ext_confirm_delete", ext.Name, target),
                    "delete-set" => Loc.T("ext_confirm_delete_set", ext.Name, target),
                    _ => Loc.T("ext_confirm_write", ext.Name, Loc.T("ext_op_" + verb.Replace('-', '_')), target) + "\n\n" + details
                };

                // zmiana danych z akcji kliknięcia: użytkownik zatwierdza od razu wszystkie zmiany z tej akcji (do limitu)
                if (!destructive && invocation is not null)
                    text += "\n\n" + Loc.T("ext_confirm_bulk", _limits.MaxWritesPerInvocation);

                if (Confirm is null || !await Confirm(text))
                {
                    if (!destructive && invocation is not null) invocation.WritesDenied = true;

                    info.Succeeded = false;
                    info.Reason = "The user rejected the operation.";
                    return Fail(req, "user_rejected", info.Reason);
                }

                if (!destructive && invocation is not null)
                {
                    invocation.WritesApproved = true;
                    Interlocked.Increment(ref invocation.Writes);
                }
            }
        }

        var result = await execute();
        info.Succeeded = result.Success;
        info.Reason = result.Error;
        return Ok(req, result);
    }

    private bool TryAcquireRate(string extensionId, Category category)
    {
        var limit = category switch
        {
            Category.Delete => _limits.DeletesPerMinute,
            Category.Write => _limits.WritesPerMinute,
            Category.Log => _limits.ReadsPerMinute * 2,
            Category.File => _limits.FilesPerMinute,
            Category.FileChunk => _limits.ChunksPerMinute,
            _ => _limits.ReadsPerMinute,
            
            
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

    private static T Parse<T>(RpcOperations.RpcRequest request) where T : class
    {
        if (request.Payload is not { } payload) throw new InvalidPayloadException();

        try
        {
            return payload.Deserialize<T>(RpcOperations.RpcJson.Options) ?? throw new InvalidPayloadException();
        }
        catch (JsonException)
        {
            throw new InvalidPayloadException();
        }
    }

    private static RpcOperations.RpcResponse Ok(RpcOperations.RpcRequest request, object data) =>
        new(request.RequestId, true, JsonSerializer.SerializeToElement(data, data.GetType(), RpcOperations.RpcJson.Options), null);

    private static RpcOperations.RpcResponse Fail(RpcOperations.RpcRequest request, string code, string message) =>
        new(request.RequestId, false, null, message, code);
}