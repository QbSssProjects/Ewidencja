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
        {
            switch (args[i])
            {
                case "--pipe": pipe = args[i + 1]; break;
                case "--entry": entry = args[i + 1]; break;
                case "--id": id = args[i + 1]; break;
            }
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
    private readonly RpcOperations.RpcPeer _peer;
    private readonly TaskCompletionSource _exit = new();
    private IExtension? _extension;

    public WorkerHost(Stream stream, string entry, string id)
    {
        _entry = entry;
        _id = id;
        _peer = new RpcOperations.RpcPeer(stream, HandleAsync);
    }

    public async Task<int> RunAsync(string token)
    {
        _peer.Start();

        var hello = await _peer.CallAsync(_id, RpcOperations.SessionHello, new RpcOperations.HelloPayload(token), TimeSpan.FromSeconds(10));
        if (!hello.Success) return 2;

        // kod rozszerzenia wykona się dopiero po lifecycle.initialize, czyli po tym, jak host ustawi limity procesu
        await Task.WhenAny(_exit.Task, _peer.Completion);
        return 0;
    }

    private async Task<RpcOperations.RpcResponse> HandleAsync(RpcOperations.RpcRequest request, CancellationToken ct)
    {
        try
        {
            switch (request.Operation)
            {
                case RpcOperations.LifecycleInitialize:
                    _extension = Load();
                    _context = new WorkerContext(_peer, _id);
                    await _extension.InitializeAsync(_context, ct);
                    return new RpcOperations.RpcResponse(request.RequestId, true, null, null);

                case RpcOperations.ActionInvoke:
                {
                    var invocation = request.Payload?.Deserialize<ActionInvocation>(RpcOperations.RpcJson.Options);
                    if (invocation is null || _context is null)
                        return new RpcOperations.RpcResponse(request.RequestId, false, null, "Invalid invocation.", "invalid");

                    var result = await _context.Actions.InvokeAsync(invocation, ct);
                    return new RpcOperations.RpcResponse(request.RequestId, true, JsonSerializer.SerializeToElement(result, RpcOperations.RpcJson.Options), null);
                }

                case RpcOperations.LifecycleShutdown:
                    if (_extension is not null) await _extension.ShutdownAsync(ct);
                    _ = Task.Run(async () => { await Task.Delay(200); _exit.TrySetResult(); });
                    return new RpcOperations.RpcResponse(request.RequestId, true, null, null);
                

                default:
                    return new RpcOperations.RpcResponse(request.RequestId, false, null, "Unknown operation.", "unknown_operation");
            }
        }
        catch (Exception ex)
        {
            return new RpcOperations.RpcResponse(request.RequestId, false, null, ex.Message, "extension_error");
        }
    }

    private IExtension Load()
    {
        var assembly = new ExtensionLoadContext(_entry).LoadFromAssemblyPath(_entry);

        var types = assembly.GetTypes()
            .Where(t => !t.IsAbstract && typeof(IExtension).IsAssignableFrom(t) && t.GetConstructor(Type.EmptyTypes) is not null)
            .ToList();

        if (types.Count != 1) throw new InvalidOperationException("The package must contain exactly one IExtension implementation.");

        var extension = (IExtension)Activator.CreateInstance(types[0])!;
        if (extension.Id != _id) throw new InvalidOperationException("IExtension.Id does not match the manifest id.");

        return extension;
    }

    /// <summary>Izoluje zależności rozszerzenia. To NIE jest mechanizm bezpieczeństwa; bezpieczeństwo daje osobny proces.</summary>
    private sealed class ExtensionLoadContext : AssemblyLoadContext
    {
        private readonly AssemblyDependencyResolver _resolver;

        public ExtensionLoadContext(string entry) : base("extension", isCollectible: false) =>
            _resolver = new AssemblyDependencyResolver(entry);

        protected override Assembly? Load(AssemblyName name)
        {
            // SDK i kontrakty muszą być tymi samymi typami, które zna worker
            if (name.Name!.StartsWith("EwidencjaHomeLab.Extensions.", StringComparison.Ordinal)) return null;

            var path = _resolver.ResolveAssemblyToPath(name);
            return path is null ? null : LoadFromAssemblyPath(path);
        }
    }
}