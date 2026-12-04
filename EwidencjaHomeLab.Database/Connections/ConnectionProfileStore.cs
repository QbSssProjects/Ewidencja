using System.Text.Json;
using System.Text.Json.Nodes;

namespace EwidencjaHomeLab.Database.Connections;

/// <summary>
/// Lokalny zapis profili (poza bazą, więc lista przetrwa niedostępność bazy lub uszkodzony schemat).
/// Windows: %APPDATA%\Inwentarz\connection-profiles.json, Linux: ~/.config/Inwentarz/connection-profiles.json.
/// Plik zawiera wyłącznie odwołania do sekretów, nigdy hasła.
/// </summary>
public sealed class ConnectionProfileStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _lock = new();

    public ConnectionProfileStore(ISecretStore secrets, string? directory = null)
    {
        Secrets = secrets;
        Directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Inwentarz");
    }

    public ISecretStore Secrets { get; }

    /// <summary>Hasła wpisane bez zapamiętywania: żyją do końca sesji aplikacji.</summary>
    public SessionSecretStore SessionSecrets { get; } = new();

    public string Directory { get; }
    public string FilePath => Path.Combine(Directory, "connection-profiles.json");
    public string LegacySettingsPath => Path.Combine(Directory, "settings.json");

    public ConnectionProfilesDocument Load()
    {
        lock (_lock)
        {
            try
            {
                if (File.Exists(FilePath))
                    return Normalize(
                        JsonSerializer.Deserialize<ConnectionProfilesDocument>(File.ReadAllText(FilePath), Json)
                        ?? new ConnectionProfilesDocument());
            }
            catch
            {
                // uszkodzony plik: zachowujemy go obok, żeby nie zgubić danych, i zaczynamy od pustej listy
                TryBackupCorrupted();
                return new ConnectionProfilesDocument();
            }

            return ImportLegacy() ?? new ConnectionProfilesDocument();
        }
    }

    public void Save(ConnectionProfilesDocument doc)
    {
        lock (_lock)
        {
            Normalize(doc);
            System.IO.Directory.CreateDirectory(Directory);
            var tmp = FilePath + ".tmp";

            File.WriteAllText(tmp, "");
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite);

            File.WriteAllText(tmp, JsonSerializer.Serialize(doc, Json));
            File.Move(tmp, FilePath, true); // podmiana atomowa: przerwany zapis nie psuje pliku
        }
    }

    /// <summary>Eksport profili do udostępnienia: bez sekretów i bez odwołań do nich.</summary>
    public string Export(ConnectionProfilesDocument doc)
    {
        var copy = new ConnectionProfilesDocument
        {
            Profiles = doc.Profiles.Select(p =>
            {
                var c = p.Clone();
                c.SecretReference = null;
                c.MigrationSecretReference = null;
                return c;
            }).ToList()
        };
        return JsonSerializer.Serialize(copy, Json);
    }

    // ---------- sekrety ----------

    /// <summary>Zapisuje hasło: trwale (remember=true, gdy magazyn systemowy jest dostępny) albo tylko na sesję.</summary>
    /// <returns>Odwołanie zapisane w profilu albo null, gdy hasło żyje wyłącznie w pamięci sesji.</returns>
    public string? StoreSecret(string reference, string secret, bool remember, out string? warning)
    {
        warning = null;
        SessionSecrets.TrySave(reference, secret, out _);

        if (!remember)
        {
            Secrets.Delete(reference);
            return null;
        }

        if (!Secrets.IsPersistent)
        {
            warning = "secret_store_unavailable";
            return null;
        }

        if (Secrets.TrySave(reference, secret, out var error)) return reference;

        warning = "secret_store_failed:" + error;
        return null;
    }

    public string? ResolveSecret(string? reference, string fallbackKey)
    {
        return SessionSecrets.TryRead(reference ?? fallbackKey)
               ?? (reference is null ? null : Secrets.TryRead(reference));
    }

    public void DeleteSecrets(ConnectionProfile p)
    {
        foreach (var key in new[]
                     { ConnectionProfile.RuntimeSecretKey(p.Id), ConnectionProfile.MigrationSecretKey(p.Id) })
        {
            Secrets.Delete(key);
            SessionSecrets.Delete(key);
        }
    }

    // ---------- pomocnicze ----------

    private static ConnectionProfilesDocument Normalize(ConnectionProfilesDocument doc)
    {
        doc.Profiles ??= new List<ConnectionProfile>();
        // dokładnie jeden profil domyślny (albo żaden), unikalne identyfikatory
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var p in doc.Profiles)
            if (string.IsNullOrWhiteSpace(p.Id) || !seen.Add(p.Id))
            {
                p.Id = ConnectionProfile.NewId();
                seen.Add(p.Id);
            }

        var defaults = doc.Profiles.Where(p => p.IsDefault).ToList();
        foreach (var extra in defaults.Skip(1)) extra.IsDefault = false;

        if (doc.LastSelectedProfileId is not null && doc.Profiles.All(p => p.Id != doc.LastSelectedProfileId))
            doc.LastSelectedProfileId = null;
        return doc;
    }

    private void TryBackupCorrupted()
    {
        try
        {
            File.Copy(FilePath, FilePath + $".corrupt-{DateTime.Now:yyyyMMddHHmmss}", false);
        }
        catch
        {
        }
    }

    /// <summary>
    /// Jednorazowy import starego settings.json (jedno połączenie, hasło jawnie w pliku). Hasło trafia do magazynu
    /// sekretów, a ze starego pliku jest usuwane, żeby nie zostało na dysku w postaci jawnej.
    /// </summary>
    private ConnectionProfilesDocument? ImportLegacy()
    {
        if (!File.Exists(LegacySettingsPath)) return null;

        try
        {
            var node = JsonNode.Parse(File.ReadAllText(LegacySettingsPath))?.AsObject();
            if (node is null) return null;

            var profile = new ConnectionProfile
            {
                DisplayName = "Domyślne (zaimportowane)",
                Host = (string?)node["Host"] ?? "localhost",
                Port = (int?)node["Port"] ?? 5432,
                DatabaseName = (string?)node["Database"] ?? "",
                Username = (string?)node["Username"] ?? "",
                IsDefault = true
            };
            if (Enum.TryParse<YBNpgsql.SslMode>((string?)node["TrybSsl"], out var ssl)) profile.SslMode = ssl;

            var password = (string?)node["Password"];
            var remember = (bool?)node["ZapamietajHaslo"] ?? false;
            if (!string.IsNullOrEmpty(password))
                profile.SecretReference = StoreSecret(ConnectionProfile.RuntimeSecretKey(profile.Id), password,
                    remember, out _);

            var doc = new ConnectionProfilesDocument
            {
                Profiles = { profile },
                LastSelectedProfileId = profile.Id,
                // stary program łączył się sam, gdy hasło było zapamiętane: zachowujemy to zachowanie tylko wtedy
                AutoConnectOnStartup = remember && profile.SecretReference is not null
            };
            Save(doc);

            if (node.ContainsKey("Password"))
            {
                node.Remove("Password");
                node["ZapamietajHaslo"] = false;
                node["MigratedToProfiles"] = true;
                File.WriteAllText(LegacySettingsPath, node.ToJsonString(Json));
            }

            return doc;
        }
        catch
        {
            return null;
        }
    }
}