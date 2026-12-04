using System.IO.Pipes;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.SDK;

namespace EwidencjaHomeLab.Extensions.Worker;

internal static class Program
{
    /// <summary>Argumenty: --pipe nazwa --entry ścieżka.dll --id id-rozszerzenia. Token sesji przychodzi w zmiennej środowiskowej.</summary>
    public static async Task<int> Main(string[] args)
    {
        string? pipe = null, entry = null, id = null;
        for (var i = 0; i + 1 < args.Length; i += 2)
            switch (args[i])
            {
                case "--pipe": pipe = args[i + 1]; break;
                case "--entry": entry = args[i + 1]; break;
                case "--id": id = args[i + 1]; break;
            }

        var token = Environment.GetEnvironmentVariable("EWIDENCJA_EXT_TOKEN");
        Environment.SetEnvironmentVariable("EWIDENCJA_EXT_TOKEN", null);

        if (pipe is null || entry is null || id is null || string.IsNullOrEmpty(token)) return 64;

        await using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await client.ConnectAsync(10_000);

        return await new WorkerHost(client, entry, id).RunAsync(token);
    }
}

internal sealed class WorkerHost
{
    private WorkerContext? _context;
    private readonly string _entry;
    private readonly string _id;
    private readonly RpcPeer _peer;
    private readonly TaskCompletionSource _exit = new();
    private IExtension? _extension;


    public WorkerHost(Stream stream, string entry, string id)
    {
        _entry = entry;
        _id = id;
        _peer = new RpcPeer(stream, HandleAsync);
    }

    public async Task<int> RunAsync(string token)
    {
        _peer.Start();

        var hello = await _peer.CallAsync(_id, RpcOperations.SessionHello, new HelloPayload(token),
            TimeSpan.FromSeconds(10));
        if (!hello.Success) return 2;

        // kod rozszerzenia wykona się dopiero po lifecycle.initialize, czyli po tym, jak host ustawi limity procesu
        await Task.WhenAny(_exit.Task, _peer.Completion);
        return 0;
    }

    private async Task<RpcResponse> HandleAsync(RpcRequest request, CancellationToken ct)
    {
        try
        {
            switch (request.Operation)
            {
                case RpcOperations.LifecycleInitialize:
                    _extension = Load();
                    var context = new WorkerContext(_peer, _id, Path.GetDirectoryName(_entry) ?? "");
                    _context = context;
                    await _extension.InitializeAsync(context, ct);
                    return new RpcResponse(request.RequestId, true, null, null);

                case RpcOperations.LifecycleShutdown:
                    if (_extension is not null) await _extension.ShutdownAsync(ct);
                    _ = Task.Run(async () =>
                    {
                        await Task.Delay(200);
                        _exit.TrySetResult();
                    });
                    return new RpcResponse(request.RequestId, true, null, null);
                case RpcOperations.ActionInvoke:
                {
                    if (_context is null)
                        return new RpcResponse(request.RequestId, false, null, "Not initialized.", "unavailable");

                    var invocation = request.Payload?.Deserialize<ActionInvocation>(RpcJson.Options);
                    if (invocation is null)
                        return new RpcResponse(request.RequestId, false, null, "Invalid payload.", "invalid");

                    var result = await _context.ActionRegistry.InvokeAsync(invocation, ct);
                    return new RpcResponse(request.RequestId, true,
                        JsonSerializer.SerializeToElement(result, RpcJson.Options), null);
                }

                default:
                    return new RpcResponse(request.RequestId, false, null, "Unknown operation.", "unknown_operation");
            }
        }
        catch (Exception ex)
        {
            return new RpcResponse(request.RequestId, false, null, ex.Message, "extension_error");
        }
    }

    private IExtension Load()
    {
        var assembly = new ExtensionLoadContext(_entry).LoadFromAssemblyPath(_entry);

        var types = assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IExtension).IsAssignableFrom(t) &&
                        t.GetConstructor(Type.EmptyTypes) is not null)
            .ToList();

        if (types.Count != 1)
            throw new InvalidOperationException("The package must contain exactly one IExtension implementation.");

        var extension = (IExtension)Activator.CreateInstance(types[0])!;
        if (extension.Id != _id) throw new InvalidOperationException("IExtension.Id does not match the manifest id.");

        return extension;
    }

    /// <summary>Izoluje zależności rozszerzenia. To NIE jest mechanizm bezpieczeństwa; bezpieczeństwo daje osobny proces.</summary>
    private sealed class ExtensionLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public ExtensionLoadContext(string entry) : base("extension", false)
        {
            _resolver = new AssemblyDependencyResolver(entry);
        }

        protected override Assembly? Load(AssemblyName name)
        {
            // SDK i kontrakty muszą być tymi samymi typami, które zna worker
            if (name.Name!.StartsWith("EwidencjaHomeLab.Extensions.", StringComparison.Ordinal)) return null;

            var path = _resolver.ResolveAssemblyToPath(name);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}