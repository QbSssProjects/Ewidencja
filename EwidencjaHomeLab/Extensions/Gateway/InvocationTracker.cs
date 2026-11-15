using System.Collections.Concurrent;

namespace EwidencjaHomeLab.Extensions.Gateway;

/// <summary>
/// Trwające akcje wywołane przez użytkownika. Zapis pliku jest możliwy tylko w ich trakcie,
/// więc rozszerzenie nie może zapisywać w tle ani „na zapas”: każdy zapis ma za sobą kliknięcie.
/// </summary>
internal sealed class InvocationTracker
{
    internal sealed class Invocation
    {
        public required string Id { get; init; }
        public required string ExtensionId { get; init; }
        public int FilesSaved; // pole (nie właściwość): licznik zwiększany przez Interlocked
    }

    private readonly ConcurrentDictionary<string, Invocation> _active = new();

    public Invocation Start(string extensionId)
    {
        var invocation = new Invocation { Id = Guid.NewGuid().ToString("N"), ExtensionId = extensionId };
        _active[invocation.Id] = invocation;
        return invocation;
    }

    /// <summary>Tylko akcja należąca do tego rozszerzenia (cudzy identyfikator = null).</summary>
    public Invocation? Get(string extensionId, string invocationId) =>
        invocationId is not null && _active.TryGetValue(invocationId, out var i) && i.ExtensionId == extensionId ? i : null;

    public void End(string invocationId) => _active.TryRemove(invocationId, out _);
}