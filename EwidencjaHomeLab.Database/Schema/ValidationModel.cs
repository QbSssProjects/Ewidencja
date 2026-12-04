using EwidencjaHomeLab.Database.Connections;

namespace EwidencjaHomeLab.Database.Schema;

/// <summary>Klasy różnic z sekcji 6.5 dokumentacji.</summary>
public enum DifferenceClass
{
    /// <summary>Brak wymaganego obiektu – utworzenie przez migrację, jeśli zależności są spełnione.</summary>
    Missing,

    /// <summary>Dodatkowy element, który nie koliduje z aplikacją – ostrzeżenie/akceptacja.</summary>
    CompatibleDrift,

    /// <summary>Brak obiektu o znanej definicji (indeks, grant, trigger…) – automatyczne odtworzenie.</summary>
    SafeRepair,

    /// <summary>Zmiana wymagająca jawnej migracji/konwersji (np. NOT NULL, kolumna do przeglądu).</summary>
    MigrationRequired,

    /// <summary>Zmiana grożąca utratą danych – backup, plan, potwierdzenie; nigdy automatyczny DROP.</summary>
    DestructiveChange,

    /// <summary>Obiekt pozostawiony po odinstalowanym rozszerzeniu – celowo zachowany, nie jest błędem.</summary>
    Retained,

    /// <summary>Obiekt bez wpisu własności i bez definicji w manifeście – nie modyfikować automatycznie.</summary>
    Unknown,

    /// <summary>Inna definicja niż oczekiwana albo wielu właścicieli – wstrzymać naprawę, raport.</summary>
    Conflict
}

public enum FindingSeverity
{
    Info,
    Warning,
    Error
}

/// <summary>Akcja naprawcza z wersjonowanego manifestu (nie losowy DDL wyliczony z nazw).</summary>
/// <param name="Automatic">Bezpieczna i jednoznaczna: Repair Engine może ją wykonać bez dodatkowych pytań.</param>
/// <param name="Order">Kolejność zależności (typy → funkcje dla DEFAULT → tabele → kolumny → ograniczenia → indeksy → widoki → funkcje → triggery → granty).</param>
public sealed record RepairAction(
    string Id,
    IReadOnlyList<string> Statements,
    bool Automatic,
    int Order,
    bool RequiresConfirmation = false,
    bool RequiresBackup = false,
    bool Transactional = true);

public sealed record SchemaFinding(
    string Component,
    SchemaObjectType ObjectType,
    string Schema,
    string ObjectName,
    string? Parent,
    DifferenceClass Class,
    FindingSeverity Severity,
    string Code,
    string Message,
    string? Expected = null,
    string? Actual = null,
    RepairAction? Repair = null,
    string? Note = null)
{
    public string Path => Parent is null ? $"{Schema}.{ObjectName}" : $"{Schema}.{Parent}.{ObjectName}";

    public override string ToString()
    {
        return $"[{Severity}/{Class}] {ObjectType} {Path}: {Message}";
    }
}

public sealed class ValidationReport
{
    public required DateTimeOffset StartedAt { get; init; }
    public DatabaseCapabilities? Capabilities { get; init; }
    public List<SchemaFinding> Findings { get; } = new();

    /// <summary>Czy istnieje rejestr ehm_meta (bez niego: tryb diagnostyczny, tylko odczyt katalogów).</summary>
    public bool MetaAvailable { get; set; }

    public string? CoreSchemaVersion { get; set; }
    public bool CoreTablesPresent { get; set; }

    /// <summary>Komunikaty ogólne (np. brak uprawnień migracyjnych, baza nowsza niż aplikacja).</summary>
    public List<string> Notes { get; } = new();

    public IEnumerable<SchemaFinding> Problems => Findings.Where(f => f.Severity != FindingSeverity.Info);
    public bool HasErrors => Findings.Any(f => f.Severity == FindingSeverity.Error);

    public int Count(DifferenceClass c)
    {
        return Findings.Count(f => f.Class == c);
    }

    public IReadOnlyList<SchemaFinding> AutomaticRepairs =>
        Findings.Where(f => f.Repair is { Automatic: true }).OrderBy(f => f.Repair!.Order).ToList();

    public IReadOnlyList<SchemaFinding> ManualRepairs =>
        Findings.Where(f => f.Repair is { Automatic: false }).OrderBy(f => f.Repair!.Order).ToList();
}