using EwidencjaHomeLab.Database;
using EwidencjaHomeLab.Database.Audit;
using EwidencjaHomeLab.Database.Connections;

namespace EwidencjaHomeLab.Data;

/// <summary>
/// Kontekst bazy po stronie hosta: profile połączeń, magazyn sekretów, audyt i cykl życia schematu.
/// Jedyny właściciel informacji o aktywnym profilu – rozszerzenia nie mogą go zmienić ani odczytać sekretów.
/// </summary>
public sealed class HostDatabase
{
    /// <param name="secrets">Magazyn sekretów; domyślnie systemowy (Credential Manager / libsecret) albo sesyjny.</param>
    /// <param name="directory">Katalog profili; domyślnie katalog ustawień użytkownika.</param>
    /// <param name="persistAudit">Zapis audytu cyklu życia do pliku JSONL.</param>
    public HostDatabase(ISecretStore? secrets = null, string? directory = null, bool persistAudit = true)
    {
        Profiles = new ConnectionProfileStore(secrets ?? SecretStoreFactory.CreateDefault(), directory);
        Factory = new ConnectionFactory(Profiles);
        Audit = new LifecycleAudit(persist: persistAudit);
        Lifecycle = new DatabaseLifecycleService(Factory, Audit);
        Document = Profiles.Load();
    }

    public ConnectionProfileStore Profiles { get; }
    public ConnectionFactory Factory { get; }
    public LifecycleAudit Audit { get; }
    public DatabaseLifecycleService Lifecycle { get; }

    public ConnectionProfilesDocument Document { get; private set; }

    /// <summary>Profil aktywnej bazy; null = brak aktywnego kontekstu.</summary>
    public ConnectionProfile? Active { get; private set; }

    /// <summary>Wynik ostatniej kontroli aktywnej bazy (dla panelu diagnostycznego i Extension Managera).</summary>
    public LifecycleCheck? LastCheck { get; internal set; }

    public event Action? ActiveChanged;

    public void Save()
    {
        Profiles.Save(Document);
    }

    public void Reload()
    {
        Document = Profiles.Load();
    }

    public ConnectionProfile? Find(string? id)
    {
        return Document.Profiles.FirstOrDefault(p => p.Id == id);
    }

    /// <summary>Profil do zaznaczenia w liście: ostatnio wybrany, inaczej domyślny, inaczej pierwszy.</summary>
    public ConnectionProfile? Preferred =>
        Find(Document.LastSelectedProfileId) ??
        Document.Profiles.FirstOrDefault(p => p.IsDefault) ?? Document.Profiles.FirstOrDefault();

    public bool HasStoredSecret(ConnectionProfile p)
    {
        return Factory.ResolvePassword(p, ConnectionPurpose.Runtime) is not null;
    }

    internal void SetActive(ConnectionProfile? p, LifecycleCheck? check)
    {
        Active = p;
        LastCheck = check;
        ActiveChanged?.Invoke();
    }
}