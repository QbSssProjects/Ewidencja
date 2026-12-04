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
        public int FilesSaved; // pola (nie właściwości): liczniki zwiększane przez Interlocked
        public int Writes;

        /// <summary>Użytkownik zgodził się na zmiany danych z TEJ akcji (jedno potwierdzenie zamiast jednego na rekord). Usuwanie nadal pyta za każdym razem.</summary>
        public volatile bool WritesApproved;

        /// <summary>Użytkownik odmówił: reszta zmian z tej akcji jest odrzucana bez ponownego pytania.</summary>
        public volatile bool WritesDenied;
    }

    private readonly ConcurrentDictionary<string, Invocation> _active = new();

    public Invocation Start(string extensionId)
    {
        var invocation = new Invocation { Id = Guid.NewGuid().ToString("N"), ExtensionId = extensionId };
        _active[invocation.Id] = invocation;
        return invocation;
    }

    /// <summary>Tylko akcja należąca do tego rozszerzenia (cudzy identyfikator = null).</summary>
    public Invocation? Get(string extensionId, string invocationId)
    {
        return invocationId is not null && _active.TryGetValue(invocationId, out var i) && i.ExtensionId == extensionId
            ? i
            : null;
    }

    public void End(string invocationId)
    {
        _active.TryRemove(invocationId, out _);
    }
}