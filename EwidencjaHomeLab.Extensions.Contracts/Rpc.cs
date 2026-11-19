using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EwidencjaHomeLab.Extensions.Contracts;

public static class RpcOperations
{
    public const string SessionHello = "session.hello";
    public const string LifecycleInitialize = "lifecycle.initialize";
    public const string LifecycleShutdown = "lifecycle.shutdown";

    public const string DevicesList = "devices.list";
    public const string DevicesGet = "devices.get";
    public const string DevicesCreate = "devices.create";
    public const string DevicesUpdate = "devices.update";
    public const string DevicesDelete = "devices.delete";
    public const string SetsList = "sets.list";
    public const string GridGet = "ui.grid.get";
    public const string GridRegisterColumn = "ui.grid.registerColumn";
    public const string GridUnregisterColumn = "ui.grid.unregisterColumn";
    public const string LogWrite = "log.write";
    public const string ActionInvoke = "action.invoke"; // host -> worker: użytkownik kliknął przycisk
    public const string ActionRegister = "ui.actions.register";
    public const string ActionUnregister = "ui.actions.unregister";
    public const string FilesSave = "files.save";
    public const string DatasetsList = "datasets.list";
    public const string DatasetsGet = "datasets.get";
    public const string SetsCreate = "sets.create";
    public const string SetsUpdate = "sets.update";
    public const string SetsDelete = "sets.delete";
    public const string ParametersSetValues = "parameters.setValues";
    public const string FilesBegin = "files.begin";
    public const string FilesAppend = "files.append";
    public const string FilesCommit = "files.commit";
    public const string FilesAbort = "files.abort";

    public sealed record HelloPayload(string Token);

    public sealed record InitializePayload(string ApiVersion);

    public sealed record IdPayload(string Id);

    public sealed record RpcRequest(
        string RequestId,
        string ExtensionId,
        string Operation,
        JsonElement? Payload,
        string? InvocationId = null);

    public sealed record RpcResponse(
        string RequestId,
        bool Success,
        JsonElement? Data,
        string? Error,
        string? ErrorCode = null);

    /// <summary>Jedna ramka protokołu: dokładnie jedno z pól jest ustawione.</summary>
    public sealed class RpcEnvelope
    {
        public RpcRequest? Request { get; set; }
        public RpcResponse? Response { get; set; }
    }

    public static class RpcJson
    {
        /// <summary>Ścisły JSON: nieznane pola są odrzucane (UnmappedMemberHandling.Disallow).</summary>
        public static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Converters = { new JsonStringEnumConverter() }
        };
    }

    /// <summary>
    /// Dwukierunkowy kanał RPC na dowolnym strumieniu (Named Pipe). Ramka = 4 bajty długości (LE) + JSON UTF-8.
    /// Długość jest sprawdzana PRZED alokacją bufora (limit rozmiaru żądania). Błędne ramki są odrzucane,
    /// a po kilku naruszeniach kanał jest zamykany.
    /// </summary>
    public sealed class RpcPeer : IDisposable
    {
        private const int MaxViolations = 5;

        private readonly Stream _stream;
        private readonly Func<RpcRequest, CancellationToken, Task<RpcResponse>> _handler;
        private readonly int _maxBytes;
        private readonly SemaphoreSlim _writeLock = new(1, 1);
        private readonly ConcurrentDictionary<string, TaskCompletionSource<RpcResponse>> _pending = new();
        private readonly CancellationTokenSource _cts = new();

        public RpcPeer(Stream stream, Func<RpcRequest, CancellationToken, Task<RpcResponse>> handler,
            int maxMessageBytes = 1 << 20)
        {
            _stream = stream;
            _handler = handler;
            _maxBytes = maxMessageBytes;
        }

        /// <summary>Kończy się, gdy kanał się zamknie (koniec strumienia, błąd protokołu lub Dispose).</summary>
        public Task Completion { get; private set; } = Task.CompletedTask;

        public Exception? Fault { get; private set; }

        public void Start() => Completion = Task.Run(ReadLoopAsync);

        public async Task<RpcResponse> CallAsync(
            string extensionId, string operation, object? payload, TimeSpan timeout, CancellationToken ct = default,
            string? invocationId = null)
        {
            var id = Guid.NewGuid().ToString("N");
            var tcs = new TaskCompletionSource<RpcResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending[id] = tcs;

            try
            {
                var element = payload is null
                    ? (JsonElement?)null
                    : JsonSerializer.SerializeToElement(payload, RpcJson.Options);
                await SendAsync(new RpcEnvelope
                    { Request = new RpcRequest(id, extensionId, operation, element, invocationId) });

                using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _cts.Token);
                linked.CancelAfter(timeout);
                return await tcs.Task.WaitAsync(linked.Token);
            }
            finally
            {
                _pending.TryRemove(id, out _);
            }
        }

        private async Task SendAsync(RpcEnvelope envelope)
        {
            var json = JsonSerializer.SerializeToUtf8Bytes(envelope, RpcJson.Options);
            if (json.Length > _maxBytes) throw new InvalidOperationException("Message exceeds the size limit.");

            var frame = new byte[4 + json.Length];
            BinaryPrimitives.WriteInt32LittleEndian(frame, json.Length);
            json.CopyTo(frame, 4);

            await _writeLock.WaitAsync(_cts.Token);
            try
            {
                await _stream.WriteAsync(frame, _cts.Token);
                await _stream.FlushAsync(_cts.Token);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        private async Task<bool> ReadExactAsync(byte[] buffer, int count)
        {
            var read = 0;
            while (read < count)
            {
                var n = await _stream.ReadAsync(buffer.AsMemory(read, count - read), _cts.Token);
                if (n == 0) return false; // koniec strumienia
                read += n;
            }

            return true;
        }

        private async Task ReadLoopAsync()
        {
            var violations = 0;
            var header = new byte[4];

            try
            {
                while (!_cts.IsCancellationRequested)
                {
                    if (!await ReadExactAsync(header, 4)) break;

                    var length = BinaryPrimitives.ReadInt32LittleEndian(header);
                    if (length <= 0 || length > _maxBytes)
                        throw new InvalidDataException(
                            "Frame size out of range."); // nie da się zsynchronizować strumienia: zamykamy

                    var body = new byte[length];
                    if (!await ReadExactAsync(body, length)) break;

                    RpcEnvelope? envelope;
                    try
                    {
                        envelope = JsonSerializer.Deserialize<RpcEnvelope>(body, RpcJson.Options);
                    }
                    catch (JsonException)
                    {
                        envelope = null;
                    }

                    if (envelope?.Response is { } response)
                    {
                        if (_pending.TryGetValue(response.RequestId ?? "", out var tcs)) tcs.TrySetResult(response);
                    }
                    else if (envelope?.Request is { } request)
                    {
                        _ = Task.Run(() => HandleAsync(request));
                    }
                    else if (++violations >= MaxViolations)
                    {
                        throw new InvalidDataException("Too many malformed messages.");
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Fault = ex;
            }
            finally
            {
                foreach (var tcs in _pending.Values) tcs.TrySetCanceled();
            }
        }

        private async Task HandleAsync(RpcRequest request)
        {
            RpcResponse response;
            try
            {
                response = await _handler(request, _cts.Token);
            }
            catch (Exception ex)
            {
                response = new RpcResponse(request.RequestId, false, null, ex.Message, "error");
            }

            try
            {
                await SendAsync(new RpcEnvelope { Response = response });
            }
            catch
            {
                // kanał już zamknięty: nie ma komu odpowiedzieć
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            _stream.Dispose();
        }
    }
}