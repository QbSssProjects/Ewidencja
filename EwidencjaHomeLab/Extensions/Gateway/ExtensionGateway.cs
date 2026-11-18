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
    private enum Category
    {
        Read,
        Write,
        Delete,
        Ui,
        File,
        Log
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
        [RpcOperations.ActionRegister] = new(Permissions.UiDevicesActionsRegister, Category.Ui),
        [RpcOperations.ActionUnregister] = new(Permissions.UiDevicesActionsRegister, Category.Ui),
        [RpcOperations.FilesSave] = new(Permissions.FilesExport, Category.File),
        [RpcOperations.DatasetsList] = new(null, Category.Read),   // uprawnienia zależą od datasetu: sprawdzane niżej
        [RpcOperations.DatasetsGet] = new(null, Category.Read),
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
    
    private readonly DatasetService _datasets;

    private readonly object _rateLock = new();
    private readonly Dictionary<(string, Category), Queue<DateTime>> _rate = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _parallel = new();
    
    

    public ExtensionGateway(
        PermissionManager perms, PolicyEngine policy, ExtensionDataService data, ExtensionGrid devicesGrid,
        ExtensionActions actions, FileExportService files, InvocationTracker invocations,
        DatasetService datasets, ExtensionAudit audit, RuntimeLimits limits)
    {
        _datasets = datasets;
        _actions = actions;
        _files = files;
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

        if (req.Operation != RpcOperations.LogWrite)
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

    private bool TryAcquireRate(string extensionId, Category category)
    {
        var limit = category switch
        {
            Category.Delete => _limits.DeletesPerMinute,
            Category.Write => _limits.WritesPerMinute,
            Category.Log => _limits.ReadsPerMinute * 2,
            Category.File => _limits.FilesPerMinute,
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

    private static RpcResponse Ok(RpcRequest request, object data) =>
        new(request.RequestId, true, JsonSerializer.SerializeToElement(data, data.GetType(), RpcJson.Options), null);

    private static RpcResponse Fail(RpcRequest request, string code, string message) =>
        new(request.RequestId, false, null, message, code);
}