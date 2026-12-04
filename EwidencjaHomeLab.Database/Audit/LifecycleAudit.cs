using System.Text.Json;
using EwidencjaHomeLab.Database.Connections;

namespace EwidencjaHomeLab.Database.Audit;

/// <summary>Wpis audytu cyklu życia bazy. Nigdy nie zawiera haseł, tokenów ani pełnych connection stringów.</summary>
public sealed record DatabaseLifecycleAuditEntry(
    string OperationId,
    string? ConnectionProfileId,
    string? ExtensionId,
    string Operation,
    DateTimeOffset Timestamp,
    bool Success,
    string? ResultCode,
    string? Details);

public interface ILifecycleAudit
{
    void Record(string operation, bool success, string? resultCode = null, string? details = null,
        string? profileId = null, string? extensionId = null);

    IReadOnlyList<DatabaseLifecycleAuditEntry> Recent { get; }
}

/// <summary>Audit Manager: plik JSON Lines (jeden na dzień) + ostatnie wpisy w pamięci. Szczegóły przechodzą przez filtr sekretów.</summary>
public sealed class LifecycleAudit : ILifecycleAudit
{
    private const int MaxRecent = 500;
    private readonly object _lock = new();
    private readonly List<DatabaseLifecycleAuditEntry> _recent = new();
    private readonly string? _directory;

    public LifecycleAudit(string? directory = null, bool persist = true)
    {
        _directory = persist
            ? directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Inwentarz", "audit")
            : null;
    }

    public IReadOnlyList<DatabaseLifecycleAuditEntry> Recent
    {
        get
        {
            lock (_lock)
            {
                return _recent.ToList();
            }
        }
    }

    public void Record(string operation, bool success, string? resultCode = null, string? details = null,
        string? profileId = null, string? extensionId = null)
    {
        var entry = new DatabaseLifecycleAuditEntry(
            Guid.NewGuid().ToString("N"), profileId, extensionId, operation, DateTimeOffset.UtcNow, success,
            resultCode, details is null ? null : Truncate(SecretRedactor.Redact(details), 4000));

        lock (_lock)
        {
            _recent.Add(entry);
            if (_recent.Count > MaxRecent) _recent.RemoveRange(0, _recent.Count - MaxRecent);
            if (_directory is null) return;

            try
            {
                Directory.CreateDirectory(_directory);
                File.AppendAllText(Path.Combine(_directory, $"database-{entry.Timestamp:yyyyMMdd}.jsonl"),
                    JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
            catch
            {
                // audyt nie może wywrócić operacji; wpis zostaje w pamięci
            }
        }
    }

    private static string Truncate(string s, int max)
    {
        return s.Length > max ? s[..max] : s;
    }
}