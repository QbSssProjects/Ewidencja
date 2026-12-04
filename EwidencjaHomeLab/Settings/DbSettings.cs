using System.Text.Json;
using System.Text.Json.Serialization;
using YBNpgsql;

namespace EwidencjaHomeLab.Settings;

/// <summary>Dane połączenia z bazą. Żadnych wartości domyślnych poza hostem i portem.</summary>
public sealed class DbSettings
{
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5432;
    public string Database { get; set; } = "";
    public string Username { get; set; } = "";
    public string? Password { get; set; }
    public bool ZapamietajHaslo { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SslMode TrybSsl { get; set; } = SslMode.Prefer;

    /// <summary>Aplikacja łączy się sama przy starcie tylko wtedy, gdy hasło jest zapamiętane.</summary>
    [JsonIgnore]
    public bool MoznaPolaczycAutomatycznie =>
        ZapamietajHaslo
        && !string.IsNullOrWhiteSpace(Host)
        && !string.IsNullOrWhiteSpace(Database)
        && !string.IsNullOrWhiteSpace(Username);

    [JsonIgnore] public string Opis => $"{Username}@{Host}:{Port}/{Database}";

    public DbSettings Kopia()
    {
        return (DbSettings)MemberwiseClone();
    }

    public string BuildConnectionString()
    {
        var b = new NpgsqlConnectionStringBuilder
        {
            Host = Host.Trim(),
            Port = Port,
            Database = Database.Trim(),
            Username = Username.Trim(),
            SslMode = TrybSsl,
            Timeout = 10
        };

        if (!string.IsNullOrEmpty(Password))
            b.Password = Password;

        return b.ConnectionString;
    }
}

/// <summary>Zapis/odczyt ustawień z pliku w profilu użytkownika (nie w repozytorium).</summary>
public sealed class DbSettingsStore
{
    private static readonly JsonSerializerOptions Opcje = new() { WriteIndented = true };

    /// <summary>Windows: %APPDATA%\Inwentarz\settings.json, Linux: ~/.config/Inwentarz/settings.json.</summary>
    public string Sciezka { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Inwentarz", "settings.json");

    public DbSettings Load()
    {
        try
        {
            if (File.Exists(Sciezka))
                return JsonSerializer.Deserialize<DbSettings>(File.ReadAllText(Sciezka)) ?? new DbSettings();
        }
        catch
        {
            // uszkodzony plik -> zaczynamy od pustych ustawień
        }

        return new DbSettings();
    }

    public void Save(DbSettings ustawienia)
    {
        var doZapisu = ustawienia.Kopia();
        if (!ustawienia.ZapamietajHaslo)
            doZapisu.Password = null; // hasła nie zapisujemy, jeśli użytkownik tego nie chce

        Directory.CreateDirectory(Path.GetDirectoryName(Sciezka)!);

        // Najpierw tworzymy pusty plik i ograniczamy uprawnienia (Linux/macOS), dopiero potem zapisujemy dane.
        if (!File.Exists(Sciezka))
            File.WriteAllText(Sciezka, "");
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Sciezka, UnixFileMode.UserRead | UnixFileMode.UserWrite);

        File.WriteAllText(Sciezka, JsonSerializer.Serialize(doZapisu, Opcje));
    }
}