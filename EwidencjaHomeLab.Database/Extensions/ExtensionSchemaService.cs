using System.Text.Json;
using EwidencjaHomeLab.Database.Audit;
using EwidencjaHomeLab.Database.Connections;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Contracts;
using YBNpgsql;

namespace EwidencjaHomeLab.Database.Extensions;

/// <summary>Pakiet rozszerzenia widziany przez warstwę bazy: manifest + katalog z plikami migracji.</summary>
public sealed record ExtensionPackageInfo(ExtensionManifest Manifest, string Directory);

public sealed record ExtensionMigrationOutcome(
    bool Success,
    string SchemaVersion,
    IReadOnlyList<MigrationResult> Results,
    string? Error,
    string? ErrorCode);

public sealed record TakeoverPlan(
    string ExtensionId,
    bool Possible,
    IReadOnlyList<RegistryObject> Objects,
    IReadOnlyList<string> Problems,
    string RecordedSchemaVersion);

public sealed record UninstallOutcome(bool Success, int Dropped, IReadOnlyList<string> Remaining, string? Error);

/// <summary>
/// Extension Storage + Schema Ownership Registry dla rozszerzeń: stan schematu, migracje deklaratywne, rejestracja
/// każdego obiektu (właściciel + migracja źródłowa), odinstalowanie z zachowaniem/usunięciem danych, ponowne przejęcie.
/// Wywołujący odpowiada za blokadę migracyjną i za połączenie o właściwych uprawnieniach.
/// </summary>
public sealed class ExtensionSchemaService
{
    private readonly ILifecycleAudit _audit;
    private readonly MigrationManager _migrations;

    public ExtensionSchemaService(ILifecycleAudit audit, string appliedBy)
    {
        _audit = audit;
        _migrations = new MigrationManager(audit, appliedBy);
    }

    // ---------- pakiet ----------

    public sealed record LoadedMigration(ExtensionMigrationRef Ref, MigrationFile? File, string? Error);

    public static IReadOnlyList<LoadedMigration> LoadMigrations(ExtensionPackageInfo p)
    {
        var list = new List<LoadedMigration>();
        var root = Path.GetFullPath(p.Directory) + Path.DirectorySeparatorChar;
        foreach (var r in p.Manifest.Database?.Migrations ?? Array.Empty<ExtensionMigrationRef>())
            try
            {
                var path = Path.GetFullPath(Path.Combine(p.Directory,
                    (r.File ?? $"migrations/{r.Id}.json").Replace('/', Path.DirectorySeparatorChar)));
                if (!path.StartsWith(root, StringComparison.Ordinal))
                {
                    list.Add(new LoadedMigration(r, null, "migration file outside the package"));
                    continue;
                }

                if (!File.Exists(path))
                {
                    list.Add(new LoadedMigration(r, null, "migration file not found"));
                    continue;
                }

                var bytes = File.ReadAllBytes(path);
                if (bytes.Length > 256 * 1024)
                {
                    list.Add(new LoadedMigration(r, null, "migration file too large"));
                    continue;
                }

                var checksum = ExtensionMigrationCompiler.FileChecksum(bytes);
                if (!string.Equals(checksum, r.Checksum, StringComparison.OrdinalIgnoreCase))
                {
                    list.Add(
                        new LoadedMigration(r, null, $"checksum mismatch (manifest {r.Checksum}, file {checksum})"));
                    continue;
                }

                list.Add(new LoadedMigration(r, ExtensionMigrationCompiler.Parse(bytes), null));
            }
            catch (Exception ex)
            {
                list.Add(new LoadedMigration(r, null, "invalid migration file: " + ex.Message));
            }

        return list;
    }

    // ---------- stan ----------

    public static async Task<ExtensionInstallation?> InstallationAsync(NpgsqlConnection c, string extId,
        CancellationToken ct = default)
    {
        return (await MetaRepository.ReadInstallationsAsync(c, ct)).FirstOrDefault(i => i.ExtensionId == extId);
    }

    public async Task<ExtensionSchemaStateDto> GetStateAsync(NpgsqlConnection c, ExtensionPackageInfo p,
        CancellationToken ct = default)
    {
        var db = p.Manifest.Database;
        if (db is null) return new ExtensionSchemaStateDto(null, "0", "0", Array.Empty<string>(), "NoDatabase");
        if (!await MetaRepository.ExistsAsync(c, ct))
            return new ExtensionSchemaStateDto(db.Schema, "0", db.SchemaVersion, Array.Empty<string>(), "Unavailable");

        var inst = await InstallationAsync(c, p.Manifest.Id, ct);
        var installed = inst is null || inst.State == InstallState.Uninstalled ? "0" : inst.SchemaVersion;
        var pending = db.Migrations.Where(m => int.Parse(m.To) > int.Parse(installed)).Select(m => m.Id).ToList();
        var state = inst switch
        {
            null or { State: InstallState.Uninstalled } => "NotInstalled",
            { State: InstallState.Retained } => "Retained",
            _ when int.Parse(installed) > int.Parse(db.SchemaVersion) => "NewerThanPackage",
            _ => pending.Count == 0 ? "UpToDate" : "MigrationRequired"
        };
        return new ExtensionSchemaStateDto(db.Schema, installed, db.SchemaVersion, pending, state);
    }

    public async Task<MigrationPlanDto> PreviewAsync(NpgsqlConnection c, ExtensionPackageInfo p, string? runtimeRole,
        CancellationToken ct = default)
    {
        var state = await GetStateAsync(c, p, ct);
        var registry = await MetaRepository.ExistsAsync(c, ct)
            ? await MetaRepository.ReadRegistryAsync(c, p.Manifest.Id, ct)
            : new List<RegistryObject>();
        var compiled = CompilePending(p, registry, state.InstalledVersion, runtimeRole);
        return new MigrationPlanDto(p.Manifest.Id, compiled.Select(x => new MigrationStepDto(
            x.Ref.Id, x.Ref.From, x.Ref.To, x.Ref.Description,
            x.Errors.Count > 0 ? x.Errors.Select(e => "ERROR: " + e).ToList() : x.Summary, x.Destructive)).ToList());
    }

    private static List<CompiledMigration> CompilePending(ExtensionPackageInfo p,
        IReadOnlyList<RegistryObject> registry, string installedVersion, string? runtimeRole)
    {
        var db = p.Manifest.Database!;
        var tables = registry.Where(r => r.ObjectType == SchemaObjectType.Table && r.State == ObjectState.Active)
            .Select(r => r.ObjectName)
            .ToHashSet(StringComparer.Ordinal);
        var indexes = registry.Where(r => r.ObjectType == SchemaObjectType.Index && r.State == ObjectState.Active)
            .Select(r => r.ObjectName)
            .ToHashSet(StringComparer.Ordinal);
        var schemaRegistered =
            registry.Any(r => r.ObjectType == SchemaObjectType.Schema && r.State == ObjectState.Active);
        var result = new List<CompiledMigration>();

        foreach (var lm in LoadMigrations(p).Where(m => int.Parse(m.Ref.To) > int.Parse(installedVersion)))
        {
            if (lm.File is null)
            {
                result.Add(new CompiledMigration(lm.Ref, Array.Empty<string>(), Array.Empty<DeclaredObject>(),
                    Array.Empty<string>(), false, new[] { lm.Error! }));
                break;
            }

            var cm = ExtensionMigrationCompiler.Compile(db.Schema, lm.Ref, lm.File, runtimeRole, !schemaRegistered,
                tables, indexes);
            schemaRegistered = true;
            result.Add(cm);
            if (!cm.IsValid) break;

            // kolejne migracje widzą obiekty utworzone/usunięte przez poprzednie
            foreach (var o in cm.Objects)
            {
                var set = o.Type == SchemaObjectType.Table ? tables : o.Type == SchemaObjectType.Index ? indexes : null;
                if (set is null) continue;
                if (o.Action == "drop") set.Remove(o.Name);
                else set.Add(o.Name);
            }
        }

        return result;
    }

    // ---------- instalacja ----------

    public async Task RegisterInstallationAsync(NpgsqlConnection c, ExtensionManifest m, bool enabled,
        CancellationToken ct = default)
    {
        var inst = await InstallationAsync(c, m.Id, ct);
        var keepVersion = inst is { State: InstallState.Installed or InstallState.Disabled };
        await MetaRepository.UpsertInstallationAsync(c, new ExtensionInstallation(m.Id, m.Version, m.ApiVersion,
            m.Database?.Schema,
            keepVersion ? inst!.SchemaVersion : inst?.State == InstallState.Retained ? inst.SchemaVersion : "0",
            inst?.State == InstallState.Retained ? InstallState.Retained :
            enabled ? InstallState.Installed : InstallState.Disabled,
            enabled, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, inst?.Policy), null, ct);
        _audit.Record("extension.register", true, m.Version, null, extensionId: m.Id);
    }

    public async Task SetEnabledAsync(NpgsqlConnection c, string extId, bool enabled, CancellationToken ct = default)
    {
        var inst = await InstallationAsync(c, extId, ct);
        if (inst is null || inst.State is InstallState.Retained or InstallState.Uninstalled) return;
        await MetaRepository.UpsertInstallationAsync(c,
            inst with { Enabled = enabled, State = enabled ? InstallState.Installed : InstallState.Disabled }, null,
            ct);
    }

    // ---------- migracje ----------

    /// <param name="allowDestructive">Użytkownik potwierdził operacje drop* i istnienie kopii zapasowej.</param>
    public async Task<ExtensionMigrationOutcome> ApplyAsync(
        NpgsqlConnection c, DatabaseCapabilities caps, ExtensionPackageInfo p, string? runtimeRole,
        string? upToMigrationId,
        bool allowDestructive, CancellationToken ct = default)
    {
        var m = p.Manifest;
        var db = m.Database;
        if (db is null) return new ExtensionMigrationOutcome(true, "0", Array.Empty<MigrationResult>(), null, null);

        var inst = await InstallationAsync(c, m.Id, ct);
        if (inst is { State: InstallState.Retained })
            return new ExtensionMigrationOutcome(false, inst.SchemaVersion, Array.Empty<MigrationResult>(),
                "retained data must be taken over first", "retained");
        if (inst is null || inst.State == InstallState.Uninstalled) await RegisterInstallationAsync(c, m, false, ct);
        inst = (await InstallationAsync(c, m.Id, ct))!;

        var results = new List<MigrationResult>();
        var version = inst.SchemaVersion;
        var registry = await MetaRepository.ReadRegistryAsync(c, m.Id, ct);
        var compiled = CompilePending(p, registry, version, runtimeRole);

        foreach (var cm in compiled)
        {
            if (!cm.IsValid)
                return new ExtensionMigrationOutcome(false, version, results,
                    $"{cm.Ref.Id}: {string.Join("; ", cm.Errors)}", "invalid");
            if (cm.Destructive && !allowDestructive)
                return new ExtensionMigrationOutcome(false, version, results,
                    $"{cm.Ref.Id}: destructive migration requires backup and confirmation", "confirmation_required");

            var created = cm.Objects.Where(o => o.Action == "create").ToList();
            var dropped = cm.Objects.Where(o => o.Action == "drop").ToList();
            var def = new MigrationDefinition(cm.Ref.Id, m.Id, cm.Ref.From, cm.Ref.To, cm.Statements)
            {
                DeclaredChecksum = cm.Ref.Checksum,
                Reversible = cm.Ref.Reversible,
                RequiresBackup = cm.Destructive,
                RequiresConfirmation = cm.Destructive,
                Objects = cm.Objects,
                Postcondition = cat =>
                {
                    var missing = created.Where(o => !SchemaValidator.ObjectExists(cat, ToRegistry(m.Id, cm.Ref.Id, o)))
                        .Select(o => o.Name).ToList();
                    var left = dropped.Where(o => SchemaValidator.ObjectExists(cat, ToRegistry(m.Id, cm.Ref.Id, o)))
                        .Select(o => o.Name).ToList();
                    return missing.Count + left.Count == 0
                        ? null
                        : $"missing: {string.Join(",", missing)}; still present: {string.Join(",", left)}";
                }
            };

            var r = await _migrations.ExecuteAsync(c, caps, def, new[] { db.Schema }, ct: ct);
            results.Add(r);
            if (!r.Success) return new ExtensionMigrationOutcome(false, version, results, r.Error, "migration_failed");

            var cat = await CatalogReader.ReadAsync(c, new[] { db.Schema }, ct);
            foreach (var o in created)
            {
                var reg = ToRegistry(m.Id, cm.Ref.Id, o);
                await MetaRepository.RegisterAsync(c,
                    reg with { DefinitionHash = SchemaValidator.CurrentHash(cat, reg) }, null, ct);
            }

            if (dropped.Count > 0)
                foreach (var row in await MetaRepository.ReadRegistryAsync(c, m.Id, ct))
                    if (dropped.Any(d => d.Schema == row.SchemaName &&
                                         ((d.Type == row.ObjectType && d.Name == row.ObjectName) ||
                                          (d.Type == SchemaObjectType.Table && row.ParentObjectName == d.Name))))
                        await MetaRepository.DeleteObjectAsync(c, row.ObjectId, null, ct);

            // kolumny dodane później zmieniają odcisk tabeli
            foreach (var row in (await MetaRepository.ReadRegistryAsync(c, m.Id, ct)).Where(x =>
                         x.ObjectType == SchemaObjectType.Table && x.State == ObjectState.Active))
                await MetaRepository.SetObjectStateAsync(c, row.ObjectId, ObjectState.Active,
                    SchemaValidator.CurrentHash(cat, row), null, ct);

            version = cm.Ref.To;
            inst = inst with { SchemaVersion = version, SchemaName = db.Schema, Version = m.Version };
            await MetaRepository.UpsertInstallationAsync(c, inst, null, ct);
            if (cm.Ref.Id == upToMigrationId) break;
        }

        return new ExtensionMigrationOutcome(true, version, results, null, null);
    }

    private static RegistryObject ToRegistry(string extId, string migrationId, DeclaredObject o)
    {
        return new RegistryObject(0, extId, migrationId, o.Type, o.Schema, o.Name, o.Parent, o.Mode, ObjectState.Active,
            null);
    }

    /// <summary>Dla walidatora: jak odtworzyć brakujący obiekt rozszerzenia – tą samą migracją, która go utworzyła.</summary>
    public static Func<RegistryObject, RepairAction?> RepairProvider(IReadOnlyList<ExtensionPackageInfo> packages,
        string? runtimeRole)
    {
        return o =>
        {
            var p = packages.FirstOrDefault(x => x.Manifest.Id == o.ExtensionId);
            if (p?.Manifest.Database is not { } db) return null;
            var lm = LoadMigrations(p).FirstOrDefault(x => x.Ref.Id == o.MigrationId);
            if (lm?.File is null) return null;

            var all = new HashSet<string>(lm.File.Operations.Where(op => op.Table is not null).Select(op => op.Table!),
                StringComparer.Ordinal);
            if (o.ObjectType != SchemaObjectType.Table) all.Add(o.ParentObjectName);
            var cm = ExtensionMigrationCompiler.Compile(db.Schema, lm.Ref, lm.File, runtimeRole, false,
                o.ObjectType == SchemaObjectType.Table ? new HashSet<string>(StringComparer.Ordinal) : all);
            if (o.ObjectType == SchemaObjectType.Schema)
                return new RepairAction($"ext-schema:{o.ObjectName}",
                    new[] { $"CREATE SCHEMA {SqlText.Ident(o.ObjectName)}" }
                        .Concat(runtimeRole is null
                            ? Array.Empty<string>()
                            : new[]
                            {
                                $"GRANT USAGE ON SCHEMA {SqlText.Ident(o.ObjectName)} TO {SqlText.Ident(runtimeRole)}"
                            }).ToList(),
                    true, 15);
            return cm.ByObject.TryGetValue(
                CompiledMigration.Key(o.ObjectType, o.SchemaName, o.ObjectName, o.ParentObjectName), out var stmts)
                ? new RepairAction($"ext:{o.ExtensionId}:{o.ObjectType}:{o.Path}", stmts, true,
                    o.ObjectType == SchemaObjectType.Table ? 45 : 75)
                : null;
        };
    }

    // ---------- odinstalowanie ----------

    public async Task<UninstallPlan> PlanUninstallAsync(NpgsqlConnection c, string extId, UninstallPolicy policy,
        CancellationToken ct = default)
    {
        var registry = await MetaRepository.ReadRegistryAsync(c, null, ct);
        var schemas = registry.Where(r => r.ExtensionId == extId).Select(r => r.SchemaName).Append("public").Distinct()
            .ToList();
        var cat = await CatalogReader.ReadAsync(c, schemas, ct);
        var deps = await ExternalDependenciesAsync(c, schemas.Where(s => s != "public").ToArray(), ct);
        var plan = UninstallPlanner.Plan(extId, policy, registry, cat, deps);

        long records = 0;
        foreach (var t in plan.Objects.Where(o =>
                     o.ObjectType == SchemaObjectType.Table && SchemaValidator.ObjectExists(cat, o)))
        {
            await using var cmd =
                new NpgsqlCommand($"SELECT count(*) FROM {SqlText.Ident(t.SchemaName)}.{SqlText.Ident(t.ObjectName)}",
                    c);
            records += (long)(await cmd.ExecuteScalarAsync(ct))!;
        }

        return plan with { RecordCount = records };
    }

    public static async Task<IReadOnlyList<ExternalDependency>> ExternalDependenciesAsync(NpgsqlConnection c,
        string[] schemas, CancellationToken ct = default)
    {
        var list = new List<ExternalDependency>();
        if (schemas.Length == 0) return list;
        await using var cmd = new NpgsqlCommand("""
                                                SELECT dn.nspname, dc.relname, 'foreign key', tn.nspname, tc.relname
                                                FROM pg_constraint con
                                                JOIN pg_class dc ON dc.oid = con.conrelid JOIN pg_namespace dn ON dn.oid = dc.relnamespace
                                                JOIN pg_class tc ON tc.oid = con.confrelid JOIN pg_namespace tn ON tn.oid = tc.relnamespace
                                                WHERE con.contype = 'f' AND tn.nspname = ANY(@s)
                                                UNION ALL
                                                SELECT DISTINCT vn.nspname, v.relname, 'view', tn.nspname, tc.relname
                                                FROM pg_depend d
                                                JOIN pg_rewrite rw ON rw.oid = d.objid
                                                JOIN pg_class v ON v.oid = rw.ev_class JOIN pg_namespace vn ON vn.oid = v.relnamespace
                                                JOIN pg_class tc ON tc.oid = d.refobjid JOIN pg_namespace tn ON tn.oid = tc.relnamespace
                                                WHERE d.classid = 'pg_rewrite'::regclass AND d.refclassid = 'pg_class'::regclass
                                                  AND tn.nspname = ANY(@s) AND v.oid <> tc.oid
                                                """, c);
        cmd.Parameters.AddWithValue("s", schemas);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct))
            list.Add(new ExternalDependency(r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3),
                r.GetString(4)));
        return list;
    }

    /// <summary>Kopia danych rozszerzenia: CSV każdej tabeli + opis obiektów. Zwraca katalog kopii.</summary>
    public async Task<string> BackupAsync(NpgsqlConnection c, string extId, string rootDirectory,
        CancellationToken ct = default)
    {
        var registry = await MetaRepository.ReadRegistryAsync(c, extId, ct);
        var cat = await CatalogReader.ReadAsync(c, registry.Select(r => r.SchemaName).Distinct(), ct);
        var dir = Path.Combine(rootDirectory, $"{extId}-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(dir);

        var counts = new Dictionary<string, long>();
        foreach (var t in registry.Where(o =>
                     o.ObjectType == SchemaObjectType.Table && SchemaValidator.ObjectExists(cat, o)))
        {
            var file = Path.Combine(dir, $"{t.SchemaName}.{t.ObjectName}.csv");
            using (var reader = await c.BeginTextExportAsync(
                       $"COPY (SELECT * FROM {SqlText.Ident(t.SchemaName)}.{SqlText.Ident(t.ObjectName)}) TO STDOUT WITH (FORMAT csv, HEADER true)",
                       ct))
            await using (var writer = new StreamWriter(file))
            {
                long lines = -1;
                string? line;
                while ((line = await reader.ReadLineAsync(ct)) is not null)
                {
                    await writer.WriteLineAsync(line);
                    lines++;
                }

                counts[t.Path] = Math.Max(0, lines);
            }
        }

        await File.WriteAllTextAsync(Path.Combine(dir, "backup.json"), JsonSerializer.Serialize(new
        {
            extensionId = extId,
            createdAt = DateTimeOffset.UtcNow,
            objects = registry.Select(o => new
            {
                type = o.ObjectType.ToString(), path = o.Path, o.MigrationId, state = o.State.ToString(),
                o.DefinitionHash
            }),
            tables = counts,
            note = "CSV files contain the data of the extension's tables (COPY ... WITH CSV HEADER)."
        }, new JsonSerializerOptions { WriteIndented = true }), ct);

        _audit.Record("extension.backup", true, null, dir, extensionId: extId);
        return dir;
    }

    public async Task<UninstallOutcome> ExecuteUninstallAsync(NpgsqlConnection c, DatabaseCapabilities caps,
        UninstallPlan plan, string? backupInfo,
        string? profileId, CancellationToken ct = default)
    {
        var inst = await InstallationAsync(c, plan.ExtensionId, ct);
        if (plan.Policy == UninstallPolicy.KeepData)
        {
            var n = await MetaRepository.SetStateAsync(c, plan.ExtensionId, ObjectState.Active, ObjectState.Retained,
                null, ct);
            if (inst is not null)
                await MetaRepository.UpsertInstallationAsync(c,
                    inst with { State = InstallState.Retained, Enabled = false, Policy = UninstallPolicy.KeepData },
                    null, ct);
            await MetaRepository.AddHistoryAsync(c, "extension.uninstall.keep", "Completed",
                plan.Objects.Select(o => o.Path), null, profileId, plan.ExtensionId,
                backupInfo, $"{n} objects retained", ct);
            _audit.Record("extension.uninstall", true, "KeepData", $"{n} objects retained", profileId,
                plan.ExtensionId);
            return new UninstallOutcome(true, 0, Array.Empty<string>(), null);
        }

        if (!plan.CanExecute)
            return new UninstallOutcome(false, 0, Array.Empty<string>(), string.Join("; ", plan.Blockers));

        foreach (var o in plan.ToDrop)
            await MetaRepository.SetObjectStateAsync(c, o.ObjectId, ObjectState.PendingDelete, null, null, ct);

        string? error = null;
        var executed = 0;
        try
        {
            if (caps.SupportsTransactionalDdl)
            {
                await using var tx = await c.BeginTransactionAsync(ct);
                foreach (var sql in plan.Statements)
                {
                    await using var cmd = new NpgsqlCommand(sql, c, tx);
                    await cmd.ExecuteNonQueryAsync(ct);
                    executed++;
                }

                await tx.CommitAsync(ct);
            }
            else
            {
                foreach (var sql in plan.Statements)
                {
                    await using var cmd = new NpgsqlCommand(sql, c);
                    await cmd.ExecuteNonQueryAsync(ct);
                    executed++;
                }
            }
        }
        catch (Exception ex)
        {
            error = SecretRedactor.Describe(ex);
        }

        // weryfikacja: rejestr aktualizujemy wyłącznie na podstawie faktycznego stanu katalogu
        var cat = await CatalogReader.ReadAsync(c, plan.Objects.Select(o => o.SchemaName).Distinct(), ct);
        var remaining = new List<string>();
        foreach (var o in plan.ToDrop.Concat(plan.AlreadyMissing))
            if (SchemaValidator.ObjectExists(cat, o))
            {
                remaining.Add(o.Path);
                await MetaRepository.SetObjectStateAsync(c, o.ObjectId,
                    error is null ? ObjectState.Conflict : ObjectState.Active, null, null, ct);
            }
            else
            {
                await MetaRepository.DeleteObjectAsync(c, o.ObjectId, null, ct);
            }

        var success = error is null && remaining.Count == 0;
        if (success)
        {
            // schemat pozostawiony z powodu obiektów spoza rejestru przestaje być własnością rozszerzenia (staje się „nieznany”)
            foreach (var kept in plan.Objects.Where(o =>
                         o.ObjectType == SchemaObjectType.Schema && !plan.ToDrop.Contains(o)))
                await MetaRepository.DeleteObjectAsync(c, kept.ObjectId, null, ct);

            if (inst is not null)
                await MetaRepository.UpsertInstallationAsync(c, inst with
                {
                    State = InstallState.Uninstalled, Enabled = false, SchemaVersion = "0",
                    Policy = UninstallPolicy.DeleteData
                }, null, ct);

            // historia migracji trafia do schema_repair_history; usunięcie wpisów pozwala na czystą reinstalację
            var history = await MetaRepository.ReadMigrationsAsync(c, plan.ExtensionId, ct);
            await using (var del = new NpgsqlCommand("DELETE FROM ehm_meta.schema_migrations WHERE component_id = @c",
                             c))
            {
                del.Parameters.AddWithValue("c", plan.ExtensionId);
                await del.ExecuteNonQueryAsync(ct);
            }

            await MetaRepository.AddHistoryAsync(c, "extension.uninstall.delete", "Completed",
                plan.ToDrop.Select(o => o.Path),
                new { plan.Statements, migrations = history.Select(h => new { h.MigrationId, h.Checksum, h.Status }) },
                profileId, plan.ExtensionId, backupInfo, $"dropped {executed} objects", ct);
        }
        else
        {
            await MetaRepository.AddHistoryAsync(c, "extension.uninstall.delete", "Failed",
                plan.ToDrop.Select(o => o.Path), plan.Statements,
                profileId, plan.ExtensionId, backupInfo,
                error ?? "objects still present: " + string.Join(", ", remaining), ct);
        }

        _audit.Record("extension.uninstall", success, "DeleteData",
            error ?? $"dropped={executed}; remaining={remaining.Count}", profileId, plan.ExtensionId);
        return new UninstallOutcome(success, executed, remaining, error);
    }

    // ---------- ponowne przejęcie zachowanych danych ----------

    public async Task<TakeoverPlan> PlanTakeoverAsync(NpgsqlConnection c, ExtensionPackageInfo p,
        CancellationToken ct = default)
    {
        var m = p.Manifest;
        var inst = await InstallationAsync(c, m.Id, ct);
        var problems = new List<string>();
        if (inst is not { State: InstallState.Retained })
            return new TakeoverPlan(m.Id, false, Array.Empty<RegistryObject>(),
                new[] { "no retained installation for this extension id" }, inst?.SchemaVersion ?? "0");

        var registry = (await MetaRepository.ReadRegistryAsync(c, m.Id, ct)).Where(r => r.State == ObjectState.Retained)
            .ToList();
        if (m.Database is null)
        {
            problems.Add("the package does not declare a database schema");
        }
        else
        {
            if (inst.SchemaName is not null && inst.SchemaName != m.Database.Schema)
                problems.Add($"schema differs: retained {inst.SchemaName}, package {m.Database.Schema}");
            if (int.Parse(inst.SchemaVersion) > int.Parse(m.Database.SchemaVersion))
                problems.Add(
                    $"retained schema version {inst.SchemaVersion} is newer than the package ({m.Database.SchemaVersion})");

            foreach (var rec in (await MetaRepository.ReadMigrationsAsync(c, m.Id, ct)).Where(r =>
                         r.Status == MigrationStatus.Completed &&
                         !r.MigrationId.StartsWith("repair:", StringComparison.Ordinal)))
            {
                var declared = m.Database.Migrations.FirstOrDefault(x => x.Id == rec.MigrationId);
                if (declared is null)
                    problems.Add($"applied migration {rec.MigrationId} is not declared by the package");
                else if (!string.Equals(declared.Checksum, rec.Checksum, StringComparison.OrdinalIgnoreCase))
                    problems.Add($"migration {rec.MigrationId} has a different checksum than when it was applied");
            }
        }

        var cat = await CatalogReader.ReadAsync(c, registry.Select(r => r.SchemaName).Distinct(), ct);
        foreach (var o in registry)
            if (!SchemaValidator.ObjectExists(cat, o)) problems.Add($"{o.ObjectType} {o.Path} no longer exists");
            else if (o.DefinitionHash is not null && SchemaValidator.CurrentHash(cat, o) is { } h &&
                     h != o.DefinitionHash)
                problems.Add($"{o.ObjectType} {o.Path} definition changed since it was retained");

        return new TakeoverPlan(m.Id, problems.Count == 0, registry, problems, inst.SchemaVersion);
    }

    public async Task<bool> ExecuteTakeoverAsync(NpgsqlConnection c, TakeoverPlan plan, ExtensionManifest m,
        string? profileId, CancellationToken ct = default)
    {
        if (!plan.Possible) return false;
        await using var tx = await c.BeginTransactionAsync(ct);
        await MetaRepository.SetStateAsync(c, plan.ExtensionId, ObjectState.Retained, ObjectState.Active, tx, ct);
        var inst = (await MetaRepository.ReadInstallationsAsync(c, ct)).First(i => i.ExtensionId == plan.ExtensionId);
        await MetaRepository.UpsertInstallationAsync(c,
            inst with { State = InstallState.Disabled, Enabled = false, Version = m.Version, Policy = null }, tx, ct);
        await tx.CommitAsync(ct);
        await MetaRepository.AddHistoryAsync(c, "extension.takeover", "Completed", plan.Objects.Select(o => o.Path),
            null, profileId, plan.ExtensionId, ct: ct);
        _audit.Record("extension.takeover", true, null, $"{plan.Objects.Count} objects", profileId, plan.ExtensionId);
        return true;
    }

    public static IReadOnlyList<ExtensionSchemaObjectDto> ToDto(IEnumerable<RegistryObject> objects)
    {
        return objects.Select(o => new ExtensionSchemaObjectDto(o.ObjectType.ToString(), o.SchemaName, o.ObjectName,
            string.IsNullOrEmpty(o.ParentObjectName) ? null : o.ParentObjectName, o.Mode.ToString(),
            o.State.ToString())).ToList();
    }
}