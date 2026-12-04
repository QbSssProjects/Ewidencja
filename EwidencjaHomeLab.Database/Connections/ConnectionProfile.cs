using System.Text.Json.Serialization;
using YBNpgsql;

namespace EwidencjaHomeLab.Database.Connections;

/// <summary>Obsługiwani dostawcy. Oba używają protokołu PostgreSQL (sterownik NpgsqlYugabyteDB).</summary>
public static class DatabaseProviders
{
    public const string PostgreSql = "PostgreSQL";
    public const string YugabyteDb = "YugabyteDB";

    public static readonly IReadOnlyList<string> All = new[] { PostgreSql, YugabyteDb };
}

/// <summary>
/// Profil połączenia: opis SPOSOBU połączenia z bazą (nie sama baza ani kopia danych).
/// Hasło nigdy nie jest polem profilu: <see cref="SecretReference"/> wskazuje wpis w systemowym magazynie poświadczeń.
/// </summary>
public sealed class ConnectionProfile
{
    /// <summary>Stabilny identyfikator, niezależny od nazwy wyświetlanej.</summary>
    public string Id { get; set; } = NewId();

    public string DisplayName { get; set; } = "";
    public string Provider { get; set; } = DatabaseProviders.PostgreSql;
    public string Host { get; set; } = "localhost";
    public int Port { get; set; } = 5432;
    public string DatabaseName { get; set; } = "";
    public string Username { get; set; } = "";

    /// <summary>Odwołanie do hasła konta runtime w magazynie sekretów; null = hasło nie jest zapamiętane.</summary>
    public string? SecretReference { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SslMode SslMode { get; set; } = SslMode.Prefer;

    /// <summary>Wygodny skrót dla UI i dokumentacji (UseSsl z DTO w specyfikacji).</summary>
    [JsonIgnore]
    public bool UseSsl => SslMode is not (SslMode.Disable or SslMode.Allow);

    /// <summary>Opcjonalne konto migracyjne (DDL). Brak = migracje próbują konta runtime albo kończą się skryptem dla administratora.</summary>
    public string? MigrationUsername { get; set; }

    public string? MigrationSecretReference { get; set; }

    public bool IsDefault { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastUsedAt { get; set; }
    public DateTimeOffset? LastSuccessfulConnectionAt { get; set; }

    [JsonIgnore] public string Description => $"{Username}@{Host}:{Port}/{DatabaseName}";

    [JsonIgnore] public bool HasMigrationAccount => !string.IsNullOrWhiteSpace(MigrationUsername);

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(DisplayName) ? Description : DisplayName;
    }

    public ConnectionProfile Clone()
    {
        return (ConnectionProfile)MemberwiseClone();
    }

    public static string NewId()
    {
        return "p-" + Guid.NewGuid().ToString("N")[..12];
    }

    public static string RuntimeSecretKey(string profileId)
    {
        return $"ehm/connection/{profileId}";
    }

    public static string MigrationSecretKey(string profileId)
    {
        return $"ehm/connection/{profileId}/migration";
    }

    /// <returns>Lista błędów walidacji (kody); pusta = profil poprawny.</returns>
    public IReadOnlyList<string> Validate()
    {
        var errors = new List<string>();
        if (string.IsNullOrWhiteSpace(DisplayName)) errors.Add("val_profile_name");
        if (!DatabaseProviders.All.Contains(Provider)) errors.Add("val_provider");
        if (string.IsNullOrWhiteSpace(Host)) errors.Add("val_host");
        if (Port is < 1 or > 65535) errors.Add("val_port");
        if (string.IsNullOrWhiteSpace(DatabaseName)) errors.Add("val_database");
        if (string.IsNullOrWhiteSpace(Username)) errors.Add("val_user");
        return errors;
    }
}

/// <summary>Zawartość pliku connection-profiles.json (bez sekretów).</summary>
public sealed class ConnectionProfilesDocument
{
    public int FormatVersion { get; set; } = 1;
    public List<ConnectionProfile> Profiles { get; set; } = new();
    public string? LastSelectedProfileId { get; set; }

    /// <summary>Domyślnie false: ostatni profil jest tylko zaznaczany, aplikacja nie łączy się bez decyzji użytkownika.</summary>
    public bool AutoConnectOnStartup { get; set; }
}