using YBNpgsql;

namespace EwidencjaHomeLab.Database.Connections;

/// <summary>Rozpoznany silnik, wersja i uprawnienia bieżącego konta. Odczyt wyłącznie z katalogów (bez zmian w bazie).</summary>
public sealed record DatabaseCapabilities(
    string ProviderName,
    string ServerVersion,
    int ServerVersionNum,
    string DatabaseName,
    string CurrentUser,
    bool IsSuperuser,
    bool CanReadCatalog,
    bool CanCreateSchema,
    bool CanCreateInPublic,
    bool MetaSchemaExists,
    bool SupportsTransactionalDdl)
{
    public bool IsYugabyte => ProviderName == DatabaseProviders.YugabyteDb;

    /// <summary>Czy to konto może wykonywać migracje (tworzyć schematy/obiekty).</summary>
    public bool CanMigrate => IsSuperuser || (CanCreateSchema && CanCreateInPublic);
}

public sealed record ConnectionTestResult(
    bool Success,
    DatabaseCapabilities? Capabilities,
    string? Error,
    bool? MigrationAccountOk = null,
    string? MigrationError = null,
    DatabaseCapabilities? MigrationCapabilities = null);

/// <summary>Database Capability Detector.</summary>
public static class DatabaseCapabilityDetector
{
    private const string Sql = """
                               SELECT version(),
                                      current_setting('server_version_num')::int,
                                      current_database(),
                                      current_user,
                                      COALESCE((SELECT rolsuper FROM pg_roles WHERE rolname = current_user), false),
                                      has_database_privilege(current_database(), 'CREATE'),
                                      has_schema_privilege('public', 'CREATE'),
                                      EXISTS (SELECT 1 FROM pg_namespace WHERE nspname = 'ehm_meta'),
                                      EXISTS (SELECT 1 FROM pg_proc WHERE proname = 'yb_servers'),
                                      (SELECT count(*) FROM pg_class) > 0
                               """;

    public static async Task<DatabaseCapabilities> DetectAsync(NpgsqlConnection conn, CancellationToken ct = default)
    {
        await using var cmd = new NpgsqlCommand(Sql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);

        var version = r.GetString(0);
        var yugabyte = r.GetBoolean(8) || version.Contains("-YB-", StringComparison.OrdinalIgnoreCase);

        return new DatabaseCapabilities(
            yugabyte ? DatabaseProviders.YugabyteDb : DatabaseProviders.PostgreSql,
            version,
            r.GetInt32(1),
            r.GetString(2),
            r.GetString(3),
            r.GetBoolean(4),
            r.GetBoolean(9),
            r.GetBoolean(5),
            r.GetBoolean(6),
            r.GetBoolean(7),
            // YSQL nie gwarantuje transakcyjnego DDL we wszystkich wersjach: zakładamy bezpieczniejszy wariant
            !yugabyte);
    }

    /// <summary>Test połączenia: nie modyfikuje schematu ani danych.</summary>
    public static async Task<ConnectionTestResult> TestAsync(
        ConnectionProfile profile, string? runtimePassword, string? migrationPassword, CancellationToken ct = default)
    {
        DatabaseCapabilities? caps;
        try
        {
            await using var conn =
                new NpgsqlConnection(ConnectionFactory.Build(profile, ConnectionPurpose.Runtime, runtimePassword));
            await conn.OpenAsync(ct);
            caps = await DetectAsync(conn, ct);
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(false, null,
                SecretRedactor.Describe(ex, runtimePassword, migrationPassword));
        }

        if (!profile.HasMigrationAccount) return new ConnectionTestResult(true, caps, null);

        try
        {
            await using var conn =
                new NpgsqlConnection(ConnectionFactory.Build(profile, ConnectionPurpose.Migration, migrationPassword));
            await conn.OpenAsync(ct);
            var mcaps = await DetectAsync(conn, ct);
            return new ConnectionTestResult(true, caps, null, mcaps.CanMigrate,
                mcaps.CanMigrate ? null : "no_ddl_privileges", mcaps);
        }
        catch (Exception ex)
        {
            return new ConnectionTestResult(true, caps, null, false,
                SecretRedactor.Describe(ex, runtimePassword, migrationPassword));
        }
    }
}