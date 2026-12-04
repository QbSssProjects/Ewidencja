using System.Text.Json;
using YBNpgsql;

namespace EwidencjaHomeLab.Database.Schema;

public enum OwnershipMode
{
    Exclusive,
    SharedContribution
}

public enum ObjectState
{
    Active,
    Retained,
    PendingDelete,
    Unknown,
    Conflict
}

public enum InstallState
{
    Installed,
    Disabled,
    Retained,
    Uninstalled
}

public enum UninstallPolicy
{
    KeepData,
    DeleteData
}

public enum MigrationStatus
{
    Started,
    Completed,
    Failed,
    Baselined
}

/// <summary>Wpis Schema Ownership Registry. Kolumny i inne elementy identyfikuje pełna ścieżka: schemat + rodzic + nazwa.</summary>
public sealed record RegistryObject(
    long ObjectId,
    string ExtensionId,
    string MigrationId,
    SchemaObjectType ObjectType,
    string SchemaName,
    string ObjectName,
    string ParentObjectName,
    OwnershipMode Mode,
    ObjectState State,
    string? DefinitionHash,
    DateTimeOffset CreatedAt = default,
    DateTimeOffset? LastVerifiedAt = null)
{
    public string Path => string.IsNullOrEmpty(ParentObjectName)
        ? $"{SchemaName}.{ObjectName}"
        : $"{SchemaName}.{ParentObjectName}.{ObjectName}";
}

public sealed record ExtensionInstallation(
    string ExtensionId,
    string Version,
    string ApiVersion,
    string? SchemaName,
    string SchemaVersion,
    InstallState State,
    bool Enabled,
    DateTimeOffset InstalledAt,
    DateTimeOffset UpdatedAt,
    UninstallPolicy? Policy);

public sealed record MigrationRecord(
    string MigrationId,
    string ComponentId,
    string? FromVersion,
    string? ToVersion,
    string Checksum,
    DateTimeOffset AppliedAt,
    string AppliedBy,
    MigrationStatus Status,
    string? Details);

public sealed record SchemaInfo(
    string ApplicationId,
    string SchemaVersion,
    string? Fingerprint,
    string? Provider,
    string? ProviderVersion,
    DateTimeOffset UpdatedAt);

/// <summary>Dostęp do tabel ehm_meta. Wszystkie zapytania parametryzowane; nazwy obiektów nigdy nie są doklejane do SQL.</summary>
public static class MetaRepository
{
    private static NpgsqlCommand Cmd(NpgsqlConnection c, string sql, NpgsqlTransaction? tx,
        params (string, object?)[] ps)
    {
        var cmd = new NpgsqlCommand(sql, c, tx);
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
        return cmd;
    }

    public static async Task<bool> ExistsAsync(NpgsqlConnection c, CancellationToken ct = default)
    {
        await using var cmd = Cmd(c,
            "SELECT to_regclass('ehm_meta.schema_migrations') IS NOT NULL AND to_regclass('ehm_meta.extension_schema_objects') IS NOT NULL",
            null);
        return (bool)(await cmd.ExecuteScalarAsync(ct))!;
    }

    // ---------- schema_info ----------

    public static async Task<SchemaInfo?> ReadSchemaInfoAsync(NpgsqlConnection c, CancellationToken ct = default)
    {
        await using var cmd = Cmd(c,
            "SELECT application_id, schema_version, schema_fingerprint, provider_name, provider_version, updated_at FROM ehm_meta.schema_info WHERE application_id = @a",
            null, ("a", CoreSchemaManifest.ApplicationId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        if (!await r.ReadAsync(ct)) return null;
        return new SchemaInfo(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
            r.IsDBNull(3) ? null : r.GetString(3),
            r.IsDBNull(4) ? null : r.GetString(4), r.GetFieldValue<DateTimeOffset>(5));
    }

    public static async Task WriteSchemaInfoAsync(NpgsqlConnection c, string version, string fingerprint,
        string provider, string providerVersion,
        NpgsqlTransaction? tx = null, CancellationToken ct = default)
    {
        await using var cmd = Cmd(c, """
                                     INSERT INTO ehm_meta.schema_info (application_id, schema_version, schema_fingerprint, provider_name, provider_version, updated_at)
                                     VALUES (@a, @v, @f, @p, @pv, now())
                                     ON CONFLICT (application_id) DO UPDATE
                                     SET schema_version = EXCLUDED.schema_version, schema_fingerprint = EXCLUDED.schema_fingerprint,
                                         provider_name = EXCLUDED.provider_name, provider_version = EXCLUDED.provider_version, updated_at = now()
                                     """, tx, ("a", CoreSchemaManifest.ApplicationId), ("v", version),
            ("f", fingerprint), ("p", provider),
            ("pv", providerVersion.Length > 200 ? providerVersion[..200] : providerVersion));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------- schema_migrations ----------

    public static async Task<List<MigrationRecord>> ReadMigrationsAsync(NpgsqlConnection c, string? componentId = null,
        CancellationToken ct = default)
    {
        var list = new List<MigrationRecord>();
        await using var cmd = Cmd(c, """
                                     SELECT migration_id, component_id, from_version, to_version, checksum, applied_at, applied_by, execution_status, execution_details
                                     FROM ehm_meta.schema_migrations WHERE (@c::text IS NULL OR component_id = @c) ORDER BY applied_at, migration_id
                                     """, null, ("c", componentId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new MigrationRecord(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), r.GetFieldValue<DateTimeOffset>(5), r.GetString(6),
                Enum.Parse<MigrationStatus>(r.GetString(7)),
                r.IsDBNull(8) ? null : r.GetString(8)));
        return list;
    }

    public static async Task UpsertMigrationAsync(NpgsqlConnection c, MigrationRecord m, NpgsqlTransaction? tx = null,
        CancellationToken ct = default)
    {
        await using var cmd = Cmd(c, """
                                     INSERT INTO ehm_meta.schema_migrations
                                         (migration_id, component_id, from_version, to_version, checksum, applied_at, applied_by, execution_status, execution_details)
                                     VALUES (@m, @c, @f, @t, @k, now(), @b, @s, @d)
                                     ON CONFLICT (component_id, migration_id) DO UPDATE
                                     SET checksum = EXCLUDED.checksum, applied_at = now(), applied_by = EXCLUDED.applied_by,
                                         execution_status = EXCLUDED.execution_status, execution_details = EXCLUDED.execution_details
                                     """, tx, ("m", m.MigrationId), ("c", m.ComponentId), ("f", m.FromVersion),
            ("t", m.ToVersion), ("k", m.Checksum),
            ("b", m.AppliedBy), ("s", m.Status.ToString()), ("d", m.Details));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------- extension_installations ----------

    public static async Task<List<ExtensionInstallation>> ReadInstallationsAsync(NpgsqlConnection c,
        CancellationToken ct = default)
    {
        var list = new List<ExtensionInstallation>();
        await using var cmd = Cmd(c, """
                                     SELECT extension_id, version, api_version, schema_name, schema_version, install_state, enabled, installed_at, updated_at, uninstall_policy
                                     FROM ehm_meta.extension_installations ORDER BY extension_id
                                     """, null);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new ExtensionInstallation(r.GetString(0), r.GetString(1), r.GetString(2),
                r.IsDBNull(3) ? null : r.GetString(3),
                r.GetString(4), Enum.Parse<InstallState>(r.GetString(5)), r.GetBoolean(6),
                r.GetFieldValue<DateTimeOffset>(7),
                r.GetFieldValue<DateTimeOffset>(8),
                r.IsDBNull(9) ? null : Enum.Parse<UninstallPolicy>(r.GetString(9))));
        return list;
    }

    public static async Task UpsertInstallationAsync(NpgsqlConnection c, ExtensionInstallation i,
        NpgsqlTransaction? tx = null, CancellationToken ct = default)
    {
        await using var cmd = Cmd(c, """
                                     INSERT INTO ehm_meta.extension_installations
                                         (extension_id, version, api_version, schema_name, schema_version, install_state, enabled, installed_at, updated_at, uninstall_policy)
                                     VALUES (@e, @v, @a, @s, @sv, @st, @en, now(), now(), @p)
                                     ON CONFLICT (extension_id) DO UPDATE
                                     SET version = EXCLUDED.version, api_version = EXCLUDED.api_version, schema_name = EXCLUDED.schema_name,
                                         schema_version = EXCLUDED.schema_version, install_state = EXCLUDED.install_state, enabled = EXCLUDED.enabled,
                                         updated_at = now(), uninstall_policy = EXCLUDED.uninstall_policy
                                     """, tx, ("e", i.ExtensionId), ("v", i.Version), ("a", i.ApiVersion),
            ("s", i.SchemaName), ("sv", i.SchemaVersion),
            ("st", i.State.ToString()), ("en", i.Enabled), ("p", i.Policy?.ToString()));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------- extension_schema_objects ----------

    public static async Task<List<RegistryObject>> ReadRegistryAsync(NpgsqlConnection c, string? extensionId = null,
        CancellationToken ct = default)
    {
        var list = new List<RegistryObject>();
        await using var cmd = Cmd(c, """
                                     SELECT object_id, extension_id, migration_id, object_type, schema_name, object_name, parent_object_name,
                                            ownership_mode, object_state, definition_hash, created_at, last_verified_at
                                     FROM ehm_meta.extension_schema_objects
                                     WHERE (@e::text IS NULL OR extension_id = @e)
                                     ORDER BY object_id
                                     """, null, ("e", extensionId));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new RegistryObject(r.GetInt64(0), r.GetString(1), r.GetString(2),
                Enum.Parse<SchemaObjectType>(r.GetString(3)),
                r.GetString(4), r.GetString(5), r.GetString(6), Enum.Parse<OwnershipMode>(r.GetString(7)),
                Enum.Parse<ObjectState>(r.GetString(8)),
                r.IsDBNull(9) ? null : r.GetString(9), r.GetFieldValue<DateTimeOffset>(10),
                r.IsDBNull(11) ? null : r.GetFieldValue<DateTimeOffset>(11)));
        return list;
    }

    public static async Task RegisterAsync(NpgsqlConnection c, RegistryObject o, NpgsqlTransaction? tx = null,
        CancellationToken ct = default)
    {
        await using var cmd = Cmd(c, """
                                     INSERT INTO ehm_meta.extension_schema_objects
                                         (extension_id, migration_id, object_type, schema_name, object_name, parent_object_name, ownership_mode,
                                          object_state, definition_hash, last_verified_at)
                                     VALUES (@e, @m, @t, @s, @n, @p, @o, @st, @h, now())
                                     ON CONFLICT (extension_id, object_type, schema_name, parent_object_name, object_name) DO UPDATE
                                     SET migration_id = EXCLUDED.migration_id, ownership_mode = EXCLUDED.ownership_mode, object_state = EXCLUDED.object_state,
                                         definition_hash = EXCLUDED.definition_hash, last_verified_at = now()
                                     """, tx, ("e", o.ExtensionId), ("m", o.MigrationId),
            ("t", o.ObjectType.ToString()), ("s", o.SchemaName), ("n", o.ObjectName),
            ("p", o.ParentObjectName ?? ""), ("o", o.Mode.ToString()), ("st", o.State.ToString()),
            ("h", o.DefinitionHash));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task<int> SetStateAsync(NpgsqlConnection c, string extensionId, ObjectState from,
        ObjectState to,
        NpgsqlTransaction? tx = null, CancellationToken ct = default)
    {
        await using var cmd = Cmd(c,
            "UPDATE ehm_meta.extension_schema_objects SET object_state = @to, last_verified_at = now() WHERE extension_id = @e AND object_state = @from",
            tx, ("e", extensionId), ("from", from.ToString()), ("to", to.ToString()));
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task SetObjectStateAsync(NpgsqlConnection c, long objectId, ObjectState state,
        string? hash = null,
        NpgsqlTransaction? tx = null, CancellationToken ct = default)
    {
        await using var cmd = Cmd(c,
            "UPDATE ehm_meta.extension_schema_objects SET object_state = @s, definition_hash = COALESCE(@h, definition_hash), last_verified_at = now() WHERE object_id = @id",
            tx, ("id", objectId), ("s", state.ToString()), ("h", hash));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public static async Task DeleteObjectAsync(NpgsqlConnection c, long objectId, NpgsqlTransaction? tx = null,
        CancellationToken ct = default)
    {
        await using var cmd = Cmd(c, "DELETE FROM ehm_meta.extension_schema_objects WHERE object_id = @id", tx,
            ("id", objectId));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------- schema_repair_history ----------

    public static async Task AddHistoryAsync(NpgsqlConnection c, string operation, string result,
        object? findings = null, object? plan = null,
        string? profileId = null, string? extensionId = null, string? backupInfo = null, string? details = null,
        CancellationToken ct = default)
    {
        await using var cmd = Cmd(c, """
                                     INSERT INTO ehm_meta.schema_repair_history
                                         (connection_profile_id, operation, findings, plan, result, backup_info, request_id, extension_id, details)
                                     VALUES (@p, @o, @f::jsonb, @pl::jsonb, @r, @b, @q, @e, @d)
                                     """, null, ("p", profileId), ("o", operation),
            ("f", findings is null ? null : JsonSerializer.Serialize(findings)),
            ("pl", plan is null ? null : JsonSerializer.Serialize(plan)), ("r", result), ("b", backupInfo),
            ("q", Guid.NewGuid().ToString("N")),
            ("e", extensionId), ("d", details));
        await cmd.ExecuteNonQueryAsync(ct);
    }
}