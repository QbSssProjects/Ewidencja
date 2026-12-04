using System.Text.Json;

namespace EwidencjaHomeLab.Extensions.Security;

public sealed record ExtensionAuditEntry(
    string ExtensionId,
    string Operation,
    string? TargetId,
    DateTimeOffset Timestamp,
    bool Success,
    string? Reason,
    string? RequestId = null,
    string? Permission = null,
    string? Details = null);

/// <summary>
/// Dziennik operacji rozszerzeń (plik JSON Lines, jeden na dzień) + ostatnie wpisy w pamięci.
/// Zapisy danych trafiają dodatkowo do RejestrZmian z identyfikatorem addonu.
/// </summary>
internal sealed class ExtensionAudit
{
    private const int MaxRecent = 500;

    private readonly object _lock = new();
    private readonly List<ExtensionAuditEntry> _recent = new();

    private readonly string _directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Inwentarz", "audit");

    public IReadOnlyList<ExtensionAuditEntry> Recent
    {
        get
        {
            lock (_lock)
            {
                return _recent.ToList();
            }
        }
    }

    public void Record(ExtensionAuditEntry entry)
    {
        lock (_lock)
        {
            _recent.Add(entry);
            if (_recent.Count > MaxRecent) _recent.RemoveRange(0, _recent.Count - MaxRecent);

            try
            {
                Directory.CreateDirectory(_directory);
                var file = Path.Combine(_directory, $"extensions-{entry.Timestamp:yyyyMMdd}.jsonl");
                File.AppendAllText(file, JsonSerializer.Serialize(entry) + Environment.NewLine);
            }
            catch
            {
                // audyt nie może wywrócić operacji; wpis zostaje w pamięci
            }
        }
    }
}