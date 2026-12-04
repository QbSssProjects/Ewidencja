using YBNpgsql;

namespace EwidencjaHomeLab.Database.Connections;

/// <summary>Którym kontem łączymy się z bazą.</summary>
public enum ConnectionPurpose
{
    /// <summary>Codzienna praca aplikacji (DML).</summary>
    Runtime,

    /// <summary>Migration Manager (ograniczone DDL). Brak osobnego konta = konto runtime.</summary>
    Migration
}

/// <summary>
/// Database Connection Factory: buduje connection string dla wybranego profilu. Sekret jest pobierany wyłącznie
/// na czas tworzenia połączenia; connection string nigdy nie trafia do logów (zob. <see cref="SecretRedactor"/>).
/// </summary>
public sealed class ConnectionFactory
{
    private readonly ConnectionProfileStore _store;

    public ConnectionFactory(ConnectionProfileStore store)
    {
        _store = store;
    }

    public string? ResolvePassword(ConnectionProfile p, ConnectionPurpose purpose)
    {
        return purpose == ConnectionPurpose.Migration && p.HasMigrationAccount
            ? _store.ResolveSecret(p.MigrationSecretReference, ConnectionProfile.MigrationSecretKey(p.Id))
            : _store.ResolveSecret(p.SecretReference, ConnectionProfile.RuntimeSecretKey(p.Id));
    }

    public string Build(ConnectionProfile p, ConnectionPurpose purpose = ConnectionPurpose.Runtime)
    {
        return Build(p, purpose, ResolvePassword(p, purpose));
    }

    public static string Build(ConnectionProfile p, ConnectionPurpose purpose, string? password)
    {
        var useMigration = purpose == ConnectionPurpose.Migration && p.HasMigrationAccount;
        var b = new NpgsqlConnectionStringBuilder
        {
            Host = p.Host.Trim(),
            Port = p.Port,
            Database = p.DatabaseName.Trim(),
            Username = (useMigration ? p.MigrationUsername! : p.Username).Trim(),
            SslMode = p.SslMode,
            Timeout = 10, // logowanie musi mieć limit czasu
            CommandTimeout = 120,
            ApplicationName = useMigration ? "EwidencjaHomeLab (migrations)" : "EwidencjaHomeLab",
            // osobne pule dla runtime i migracji: blokada doradcza trzyma jedno połączenie
            Pooling = !useMigration
        };

        if (!string.IsNullOrEmpty(password)) b.Password = password;
        return b.ConnectionString;
    }
}