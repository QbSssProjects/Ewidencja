using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Gateway;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Extensions.Security;

namespace EwidencjaHomeLab.Extensions.Runtime;

/// <summary>
/// Jeden proces ExtensionWorker.exe dla jednego rozszerzenia + kanał Named Pipe + monitor zdrowia.
/// Worker dostaje wyłącznie: nazwę pipe, ścieżkę dll, id i jednorazowy token sesji (nie dostaje connection stringa
/// ani konfiguracji aplikacji; środowisko jest czyszczone). Awaria workera kończy tylko to rozszerzenie.
/// </summary>
internal sealed class ExtensionProcess : IDisposable
{
    private static readonly string[] EnvironmentWhitelist = { "PATH", "SystemRoot", "windir", "DOTNET_ROOT" };

    private readonly InstalledExtension _extension;
    private readonly ExtensionGateway _gateway;
    private readonly RuntimeLimits _limits;
    private readonly string _workerPath;
    private readonly ExtensionAudit _audit;

    private readonly CancellationTokenSource _cts = new();
    private readonly TaskCompletionSource _hello = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly StringBuilder _stderr = new();

    private Process? _process;
    private NamedPipeServerStream? _pipe;
    private RpcPeer? _peer;
    private JobObject? _job;
    private string _token = "";
    private bool _authenticated;
    private int _stopped;


    /// <summary>Host → worker: wywołanie akcji zadeklarowanej w manifeście.</summary>
    public async Task<ActionResult> InvokeActionAsync(ActionInvocation invocation, TimeSpan timeout,
        CancellationToken ct = default)
    {
        if (_peer is null || _stopped == 1) return ActionResult.Fail("unavailable", "The extension is not running.");

        var response = await _peer.CallAsync(_extension.Id, RpcOperations.ActionInvoke, invocation, timeout, ct);
        if (!response.Success)
            return ActionResult.Fail(response.ErrorCode ?? "error", response.Error ?? "Action failed.");

        return response.Data?.Deserialize<ActionResult>(RpcJson.Options) ??
               ActionResult.Fail("error", "Empty response.");
    }

    public ExtensionProcess(
        InstalledExtension extension, ExtensionGateway gateway, RuntimeLimits limits, string workerPath,
        ExtensionAudit audit)
    {
        _extension = extension;
        _gateway = gateway;
        _limits = limits;
        _workerPath = workerPath;
        _audit = audit;
    }

    /// <summary>Proces się zakończył (powód). Zgłaszane dokładnie raz, także po zwykłym wyłączeniu.</summary>
    public event Action<string>? Exited;

    public async Task StartAsync()
    {
        try
        {
            var pipeName = "ewidencja-ext-" + Guid.NewGuid().ToString("N");
            _token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

            _pipe = new NamedPipeServerStream(
                pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

            var workDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Inwentarz", "ext-work",
                _extension.Id);
            Directory.CreateDirectory(workDir);

            var psi = new ProcessStartInfo(_workerPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                WorkingDirectory = workDir
            };
            psi.ArgumentList.Add("--pipe");
            psi.ArgumentList.Add(pipeName);
            psi.ArgumentList.Add("--entry");
            psi.ArgumentList.Add(_extension.EntryPointPath);
            psi.ArgumentList.Add("--id");
            psi.ArgumentList.Add(_extension.Id);

            // czyste środowisko: bez zmiennych aplikacji i użytkownika (np. parametrów połączeń)
            var inherited = EnvironmentWhitelist.Select(k => (k, v: Environment.GetEnvironmentVariable(k))).ToList();
            psi.Environment.Clear();
            foreach (var (k, v) in inherited)
                if (v is not null)
                    psi.Environment[k] = v;
            psi.Environment["TEMP"] = workDir;
            psi.Environment["TMP"] = workDir;
            psi.Environment["HOME"] = workDir;
            psi.Environment["EWIDENCJA_EXT_TOKEN"] = _token;

            _process = Process.Start(psi) ?? throw new InvalidOperationException("The worker did not start.");
            _process.EnableRaisingEvents = true;
            _process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is null) return;
                lock (_stderr)
                {
                    _stderr.AppendLine(e.Data);
                    if (_stderr.Length > 4000) _stderr.Remove(0, _stderr.Length - 4000);
                }
            };
            _process.BeginErrorReadLine();

            // limity przed uruchomieniem kodu rozszerzenia (ten rusza dopiero po lifecycle.initialize)
            _job = JobObject.TryCreate(_limits.MemoryLimitMb);
            _job?.Assign(_process);

            using var connect = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
            connect.CancelAfter(_limits.ConnectTimeout);

            await _pipe.WaitForConnectionAsync(connect.Token);
            _peer = new RpcPeer(_pipe, HandleAsync, _limits.MaxMessageBytes);
            _peer.Start();
            await _hello.Task.WaitAsync(connect.Token);

            var init = await _peer.CallAsync(
                _extension.Id, RpcOperations.LifecycleInitialize,
                new InitializePayload(ManifestValidator.SupportedApiVersion), _limits.InitializeTimeout, _cts.Token);

            if (!init.Success) throw new InvalidOperationException(init.Error ?? "Initialization failed.");

            _ = Task.Run(MonitorAsync);
        }
        catch (Exception ex)
        {
            Kill("start failed: " + ex.Message);
            throw;
        }
    }

    /// <summary>Uwierzytelnia kanał (token sesji), a potem przekazuje żądania do bramy.</summary>
    private async Task<RpcResponse> HandleAsync(RpcRequest request, CancellationToken ct)
    {
        if (!_authenticated)
        {
            var ok = request.Operation == RpcOperations.SessionHello && TokenMatches(request);
            if (!ok)
            {
                _ = Task.Run(() => Kill("authentication failed"));
                return new RpcResponse(request.RequestId, false, null, "Unauthenticated.", "denied");
            }

            _authenticated = true;
            _hello.TrySetResult();
            return new RpcResponse(request.RequestId, true, null, null);
        }

        return await _gateway.HandleAsync(_extension, request, ct);
    }

    private bool TokenMatches(RpcRequest request)
    {
        try
        {
            var hello = request.Payload?.Deserialize<HelloPayload>(RpcJson.Options);
            if (hello is null) return false;

            return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hello.Token),
                Encoding.UTF8.GetBytes(_token));
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Health monitor: martwy proces, zamknięty kanał lub przekroczona pamięć kończą rozszerzenie.</summary>
    private async Task MonitorAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), _cts.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (_process is null || _process.HasExited)
            {
                string tail;
                lock (_stderr)
                {
                    tail = _stderr.ToString().Trim();
                }

                Kill($"process exited (code {_process?.ExitCode}){(tail.Length > 0 ? ": " + tail : "")}");
                return;
            }

            if (_peer is { Completion.IsCompleted: true })
            {
                Kill("communication channel closed" + (_peer.Fault is { } f ? ": " + f.Message : ""));
                return;
            }

            _process.Refresh();
            if (_process.WorkingSet64 > (long)_limits.MemoryLimitMb * 1024 * 1024)
            {
                Kill("memory limit exceeded");
                return;
            }
        }
    }

    /// <summary>Wyłączenie: najpierw prośba o zamknięcie, po limicie czasu wymuszone zakończenie (kill switch).</summary>
    public async Task StopAsync()
    {
        try
        {
            if (_peer is not null && _process is { HasExited: false })
                await _peer.CallAsync(_extension.Id, RpcOperations.LifecycleShutdown, null, _limits.ShutdownTimeout);
        }
        catch
        {
            // zawieszony lub martwy worker: i tak go kończymy
        }

        Kill("stopped");
    }

    /// <summary>Natychmiastowe zakończenie procesu, także gdy worker jest zawieszony.</summary>
    public void Kill(string reason)
    {
        if (Interlocked.Exchange(ref _stopped, 1) == 1) return;

        _cts.Cancel();

        try
        {
            if (_process is { HasExited: false }) _process.Kill(true);
        }
        catch
        {
            /* już zakończony */
        }

        try
        {
            _peer?.Dispose();
        }
        catch
        {
        }

        try
        {
            _pipe?.Dispose();
        }
        catch
        {
        }

        _job?.Dispose();

        _audit.Record(new ExtensionAuditEntry(
            _extension.Id, "process.exit", null, DateTimeOffset.UtcNow, reason == "stopped", reason));

        Exited?.Invoke(reason);
    }

    public void Dispose()
    {
        Kill("disposed");
    }
}