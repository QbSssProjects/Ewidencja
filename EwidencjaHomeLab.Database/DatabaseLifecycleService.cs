using System.Text;
using EwidencjaHomeLab.Database.Audit;
using EwidencjaHomeLab.Database.Connections;
using EwidencjaHomeLab.Database.Extensions;
using EwidencjaHomeLab.Database.Schema;
using YBNpgsql;

namespace EwidencjaHomeLab.Database;

/// <summary>Wynik kontroli bazy przy łączeniu (walidacja + decyzje, co można zrobić dalej).</summary>
public sealed record LifecycleCheck(
    ValidationReport Report,
    DatabaseCapabilities? Capabilities,
    DatabaseCapabilities? MigrationCapabilities,
    bool BootstrapPerformed,
    bool NeedsInitialMigration,
    bool NeedsBaseline,
    bool CanRunDdl,
    string? Error)
{
    public bool Connected => Error is null && Capabilities is not null;

    /// <summary>Można aktywować bazę bez napraw: brak błędów (ostrzeżenia, drift, retained i unknown nie blokują).</summary>
    public bool CanActivate => Connected && !Report.HasErrors && !NeedsInitialMigration;

    public bool HasRepairs => NeedsInitialMigration || NeedsBaseline || Report.AutomaticRepairs.Count > 0;
}

public sealed record RepairOptions(bool BackupConfirmed = false, IReadOnlySet<string>? ConfirmedManualIds = null);

public sealed record RepairOutcome(
    bool Success,
    IReadOnlyList<MigrationResult> Results,
    LifecycleCheck After,
    string? Error);

/// <summary>
/// Database Lifecycle: połączenie → rozpoznanie silnika → uprawnienia → rejestr ehm_meta (kontrolowany bootstrap) →
/// inspekcja katalogów → klasyfikacja różnic → (blokada migracyjna → bezpieczne naprawy/migracje → weryfikacja).
/// </summary>
public sealed class DatabaseLifecycleService
{
    private readonly ConnectionFactory _factory;
    private readonly ILifecycleAudit _audit;

    public DatabaseLifecycleService(ConnectionFactory factory, ILifecycleAudit audit, SchemaManifest? core = null)
    {
        _factory = factory;
        _audit = audit;
        Core = core ?? CoreSchemaManifest.Instance;
    }

    public SchemaManifest Core { get; }

    /// <summary>Pakiety rozszerzeń znane aplikacji (do odtwarzania brakujących obiektów rozszerzeń).</summary>
    public Func<IReadOnlyList<ExtensionPackageInfo>> Packages { get; set; } = () => Array.Empty<ExtensionPackageInfo>();

    public static TimeSpan LockWait { get; set; } = TimeSpan.FromSeconds(30);

    public static string AppliedBy(ConnectionProfile p)
    {
        return $"{Environment.UserName}@{Environment.MachineName} ({p.Username})";
    }

    public ExtensionSchemaService CreateExtensionService(ConnectionProfile p)
    {
        return new ExtensionSchemaService(_audit, AppliedBy(p));
    }

    // =====================================================================================
    // Kontrola
    // =====================================================================================

    public async Task<LifecycleCheck> CheckAsync(ConnectionProfile p, bool allowBootstrap = true,
        CancellationToken ct = default)
    {
        var report = new ValidationReport { StartedAt = DateTimeOffset.UtcNow };
        DatabaseCapabilities? caps = null, mcaps = null;
        var bootstrapped = false;

        await using var conn = new NpgsqlConnection(_factory.Build(p, ConnectionPurpose.Runtime));
        try
        {
            await conn.OpenAsync(ct);
            caps = await DatabaseCapabilityDetector.DetectAsync(conn, ct);
        }
        catch (Exception ex)
        {
            var msg = SecretRedactor.Describe(ex, _factory.ResolvePassword(p, ConnectionPurpose.Runtime));
            _audit.Record("database.check", false, "connect_failed", msg, p.Id);
            return new LifecycleCheck(report, null, null, false, false, false, false, msg);
        }

        report = new ValidationReport { StartedAt = report.StartedAt, Capabilities = caps };
        mcaps = await MigrationCapabilitiesAsync(p, caps, report, ct);
        var canDdl = mcaps?.CanMigrate == true;

        if (!caps.CanReadCatalog) report.Notes.Add("catalog_unreadable");

        // ---------- rejestr metadanych ----------
        report.MetaAvailable = await MetaRepository.ExistsAsync(conn, ct);
        if (!report.MetaAvailable && allowBootstrap && canDdl)
        {
            bootstrapped = await BootstrapAsync(p, mcaps!, ct);
            report.MetaAvailable = await MetaRepository.ExistsAsync(conn, ct);
            if (bootstrapped) report.Notes.Add("meta_bootstrapped");
        }

        if (!report.MetaAvailable) report.Notes.Add(canDdl ? "meta_missing" : "meta_missing_no_ddl");

        // ---------- katalog ----------
        var registry = report.MetaAvailable
            ? await MetaRepository.ReadRegistryAsync(conn, null, ct)
            : new List<RegistryObject>();
        var installations = report.MetaAvailable
            ? await MetaRepository.ReadInstallationsAsync(conn, ct)
            : new List<ExtensionInstallation>();
        var allSchemas = await CatalogReader.ListSchemasAsync(conn, ct);
        var schemas = allSchemas.Where(s => s.StartsWith("ext_", StringComparison.Ordinal)).Append(Core.Schema)
            .Concat(registry.Select(r => r.SchemaName)).Distinct().ToList();
        var cat = await CatalogReader.ReadAsync(conn, schemas, ct);

        report.CoreTablesPresent = Core.Tables.Any(t => cat.Relation(Core.Schema, t.Name) is not null);
        var needsInitial = !Core.Tables.Any(t => cat.Relation(Core.Schema, t.Name) is not null);

        // ---------- wersje i migracje ----------
        var needsBaseline = false;
        if (report.MetaAvailable)
        {
            var info = await MetaRepository.ReadSchemaInfoAsync(conn, ct);
            report.CoreSchemaVersion = info?.SchemaVersion;
            if (info is not null && int.TryParse(info.SchemaVersion, out var dbv) &&
                int.TryParse(Core.Version, out var appv) && dbv > appv)
            {
                report.Notes.Add("database_newer");
                report.Findings.Add(new SchemaFinding(Core.ComponentId, SchemaObjectType.Migration, Core.Schema,
                    "schema_info", null,
                    DifferenceClass.Conflict, FindingSeverity.Error, "schema_version_newer",
                    $"Schemat bazy ma wersję {dbv}, a aplikacja zna wersję {appv} – zaktualizuj aplikację.",
                    appv.ToString(), dbv.ToString()));
            }

            var migrations = await MetaRepository.ReadMigrationsAsync(conn, null, ct);
            foreach (var m in migrations.Where(m => m.Status == MigrationStatus.Started))
                report.Findings.Add(new SchemaFinding(m.ComponentId, SchemaObjectType.Migration, MetaSchema.Name,
                    m.MigrationId, null,
                    DifferenceClass.Conflict, FindingSeverity.Error, "migration_interrupted",
                    "Migracja została przerwana (utrata połączenia?) – zostanie zweryfikowana, a nie uruchomiona ponownie.",
                    null, m.Details));
            foreach (var m in migrations.Where(m =>
                         m.Status == MigrationStatus.Failed &&
                         !m.MigrationId.StartsWith("repair:", StringComparison.Ordinal)))
                report.Findings.Add(new SchemaFinding(m.ComponentId, SchemaObjectType.Migration, MetaSchema.Name,
                    m.MigrationId, null,
                    DifferenceClass.MigrationRequired, FindingSeverity.Warning, "migration_failed",
                    "Ostatnia próba migracji zakończyła się błędem.", null, m.Details));

            needsBaseline = !needsInitial && migrations.All(m =>
                !(m.ComponentId == Core.ComponentId && m.MigrationId == CoreSchemaManifest.InitialMigrationId &&
                  m.Status is MigrationStatus.Completed or MigrationStatus.Baselined));
        }

        // ---------- uprawnienia roli runtime ----------
        var roleExists = await CatalogReader.RoleExistsAsync(conn, p.Username, ct);
        var gaps = new List<SchemaValidator.PrivilegeGap>();
        if (roleExists && !needsInitial)
            foreach (var priv in Core.RuntimePrivileges)
            {
                if (!PrivilegeTargetExists(cat, priv)) continue;
                var missing = new List<string>();
                foreach (var one in priv.Privileges.Split(','))
                    if (!await CatalogReader.HasPrivilegeAsync(conn, p.Username, priv, Core.Schema, one, ct))
                        missing.Add(one);
                if (missing.Count > 0) gaps.Add(new SchemaValidator.PrivilegeGap(priv, missing));
            }

        // ---------- klasyfikacja ----------
        if (!needsInitial)
            report.Findings.AddRange(SchemaValidator.ValidateCore(Core, cat, registry, p.Username, roleExists, gaps));
        report.Findings.AddRange(SchemaValidator.ValidateExtensions(registry, installations, cat,
            ExtensionSchemaService.RepairProvider(Packages(), p.Username)));

        if (!canDdl && (needsInitial || report.AutomaticRepairs.Count > 0)) report.Notes.Add("no_ddl_privileges");

        _audit.Record("database.check", true, report.HasErrors ? "errors" : "ok",
            $"errors={report.Findings.Count(f => f.Severity == FindingSeverity.Error)}; warnings={report.Findings.Count(f => f.Severity == FindingSeverity.Warning)}; " +
            $"retained={report.Count(DifferenceClass.Retained)}; unknown={report.Count(DifferenceClass.Unknown)}; initial={needsInitial}; baseline={needsBaseline}",
            p.Id);

        return new LifecycleCheck(report, caps, mcaps, bootstrapped, needsInitial, needsBaseline, canDdl, null);
    }

    private static bool PrivilegeTargetExists(DatabaseCatalog cat, ExpectedPrivilege p)
    {
        return p.ObjectKind switch
        {
            "function" => cat.Functions.Any(f =>
                f.Schema == "public" && $"{f.Name}({ArgTypes(f.IdentityArgs)})" == p.ObjectName),
            "sequence" => cat.Relation("public", p.ObjectName, 'S') is not null,
            _ => cat.Relation("public", p.ObjectName) is not null
        };
    }

    /// <summary>"p_prefiks character, x text" → "character, text" (sygnatura bez nazw argumentów).</summary>
    private static string ArgTypes(string identityArgs)
    {
        return string.Join(", ",
            identityArgs.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(a => a.Contains(' ') ? a[(a.IndexOf(' ') + 1)..] : a));
    }

    private async Task<DatabaseCapabilities?> MigrationCapabilitiesAsync(ConnectionProfile p,
        DatabaseCapabilities runtime, ValidationReport report, CancellationToken ct)
    {
        if (!p.HasMigrationAccount) return runtime;
        try
        {
            await using var m = new NpgsqlConnection(_factory.Build(p, ConnectionPurpose.Migration));
            await m.OpenAsync(ct);
            return await DatabaseCapabilityDetector.DetectAsync(m, ct);
        }
        catch (Exception ex)
        {
            report.Notes.Add("migration_account_failed: " +
                             SecretRedactor.Describe(ex, _factory.ResolvePassword(p, ConnectionPurpose.Migration)));
            return null;
        }
    }

    /// <summary>Kontrolowany bootstrap ehm_meta (addytywny: nowy, zarezerwowany schemat). Wyścig dwóch instancji jest obsłużony ponowieniem.</summary>
    private async Task<bool> BootstrapAsync(ConnectionProfile p, DatabaseCapabilities mcaps, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
            try
            {
                await using var c = new NpgsqlConnection(_factory.Build(p, ConnectionPurpose.Migration));
                await c.OpenAsync(ct);

                var statements = MetaSchema.BootstrapStatements.ToList();
                if (p.HasMigrationAccount && p.MigrationUsername != p.Username &&
                    await CatalogReader.RoleExistsAsync(c, p.Username, ct))
                    statements.AddRange(MetaSchema.RuntimeGrantStatements(SqlText.Ident(p.Username)));

                await using (var tx = mcaps.SupportsTransactionalDdl ? await c.BeginTransactionAsync(ct) : null)
                {
                    foreach (var sql in statements)
                    {
                        await using var cmd = new NpgsqlCommand(sql, c, tx);
                        await cmd.ExecuteNonQueryAsync(ct);
                    }

                    if (tx is not null) await tx.CommitAsync(ct);
                }

                var boot = CoreMigrations.Bootstrap();
                await MetaRepository.UpsertMigrationAsync(c, new MigrationRecord(boot.Id, boot.ComponentId,
                    boot.FromVersion, boot.ToVersion, boot.Checksum,
                    DateTimeOffset.UtcNow, AppliedBy(p), MigrationStatus.Completed, null), null, ct);
                _audit.Record("meta.bootstrap", true, null, null, p.Id);
                return true;
            }
            catch (PostgresException ex) when (attempt == 0 && ex.SqlState is "23505" or "42P07" or "42P06" or "40001")
            {
                await Task.Delay(300, ct); // druga instancja tworzy schemat w tej samej chwili
            }
            catch (Exception ex)
            {
                _audit.Record("meta.bootstrap", false, null, SecretRedactor.Describe(ex), p.Id);
                return false;
            }

        return false;
    }

    // =====================================================================================
    // Naprawa / migracje
    // =====================================================================================

    public async Task<RepairOutcome> RepairAsync(ConnectionProfile p, LifecycleCheck check, RepairOptions options,
        CancellationToken ct = default)
    {
        var results = new List<MigrationResult>();
        if (!check.Connected) return new RepairOutcome(false, results, check, check.Error);
        if (check.Report.Notes.Contains("database_newer"))
            return new RepairOutcome(false, results, check, "database_newer");

        var purpose = check.CanRunDdl ? ConnectionPurpose.Migration : ConnectionPurpose.Runtime;
        var cs = _factory.Build(p, purpose);
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        var caps = await DatabaseCapabilityDetector.DetectAsync(conn, ct);

        if (!await MetaRepository.ExistsAsync(conn, ct))
            return new RepairOutcome(false, results, check, check.CanRunDdl ? "meta_missing" : "no_ddl_privileges");

        var (lck, lockError) = await MigrationLock.AcquireAsync(conn, cs, LockWait, _audit, ct);
        if (lck is null) return new RepairOutcome(false, results, check, lockError);

        string? error = null;
        await using (lck)
        {
            var manager = new MigrationManager(_audit, AppliedBy(p));
            var schemas = new[] { Core.Schema };

            if (check.NeedsInitialMigration)
            {
                if (!check.CanRunDdl)
                {
                    error = "no_ddl_privileges";
                }
                else
                {
                    var r = await manager.ExecuteAsync(conn, caps, CoreMigrations.Initial(Core), schemas,
                        options.ConfirmedManualIds?.Contains("retry-failed") == true, ct);
                    results.Add(r);
                    if (!r.Success) error = r.Error;
                    else await GrantRuntimeAsync(conn, p, ct);
                }
            }
            else if (check.NeedsBaseline)
            {
                await manager.BaselineAsync(conn, CoreMigrations.Initial(Core),
                    $"existing database adopted; findings at adoption: errors={check.Report.Findings.Count(f => f.Severity == FindingSeverity.Error)}, " +
                    $"warnings={check.Report.Findings.Count(f => f.Severity == FindingSeverity.Warning)}", ct);
            }

            if (error is null)
            {
                var actions = check.Report.AutomaticRepairs.ToList();
                if (options.ConfirmedManualIds is { Count: > 0 } confirmed)
                    actions.AddRange(check.Report.ManualRepairs.Where(f => confirmed.Contains(f.Repair!.Id) &&
                                                                           (!f.Repair.RequiresBackup ||
                                                                            options.BackupConfirmed)));

                foreach (var f in actions.OrderBy(f => f.Repair!.Order))
                {
                    if (!check.CanRunDdl &&
                        !f.Repair!.Statements.All(s => s.StartsWith("GRANT", StringComparison.Ordinal)))
                        continue; // bez konta migracyjnego wykonujemy tylko to, co nie wymaga DDL
                    var version = f.Component == Core.ComponentId ? Core.Version : "ext";
                    var def = CoreMigrations.FromRepair(f.Repair!, f.Component, version);
                    var r = await manager.ExecuteAsync(conn, caps, def, schemas, ct: ct);
                    results.Add(r);
                }

                await RegisterCoreObjectsAsync(conn,
                    check.NeedsInitialMigration ? CoreSchemaManifest.InitialMigrationId : "baseline", ct);
                var after = await CatalogReader.ReadAsync(conn, schemas, ct);
                var coreErrors = SchemaValidator.ValidateCore(Core, after)
                    .Count(x => x.Severity == FindingSeverity.Error);
                await MetaRepository.WriteSchemaInfoAsync(conn, Core.Version, Core.Fingerprint(), caps.ProviderName,
                    caps.ServerVersion, null, ct);
                if (coreErrors > 0) error ??= $"{coreErrors} core errors remain";
            }

            try
            {
                await MetaRepository.AddHistoryAsync(conn, "schema.repair",
                    error is null && results.All(r => r.Success) ? "Completed" : "Partial",
                    check.Report.Problems.Select(f => new { f.Class, f.Severity, f.Code, f.Path }),
                    results.Select(r => new { r.MigrationId, r.Success, r.Error }), p.Id, null,
                    options.BackupConfirmed ? "backup confirmed by user" : null, error, ct);
            }
            catch (Exception ex)
            {
                _audit.Record("schema.repair.history_failed", false, null, SecretRedactor.Describe(ex), p.Id);
            }
        }

        _audit.Record("schema.repair", error is null, null,
            $"actions={results.Count}; failed={results.Count(r => !r.Success)}; {error}", p.Id);
        var newCheck = await CheckAsync(p, false, ct);
        return new RepairOutcome(error is null && results.All(r => r.Success), results, newCheck, error);
    }

    private async Task GrantRuntimeAsync(NpgsqlConnection conn, ConnectionProfile p, CancellationToken ct)
    {
        if (!p.HasMigrationAccount || p.MigrationUsername == p.Username ||
            !await CatalogReader.RoleExistsAsync(conn, p.Username, ct)) return;
        foreach (var sql in RuntimeGrants(p.Username)
                     .Concat(MetaSchema.RuntimeGrantStatements(SqlText.Ident(p.Username))))
        {
            await using var cmd = new NpgsqlCommand(sql, conn);
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    public IEnumerable<string> RuntimeGrants(string role)
    {
        return Core.RuntimePrivileges.Select(pr =>
            $"GRANT {pr.Privileges.Replace(",", ", ")} ON {(pr.ObjectKind switch { "sequence" => "SEQUENCE", "function" => "FUNCTION", _ => "TABLE" })} {Core.Schema}.{pr.ObjectName} TO {SqlText.Ident(role)}");
    }

    /// <summary>Rejestr własności dla obiektów Core obecnych w bazie (właściciel "core", tryb Exclusive).</summary>
    private async Task RegisterCoreObjectsAsync(NpgsqlConnection conn, string migrationId, CancellationToken ct)
    {
        var cat = await CatalogReader.ReadAsync(conn, new[] { Core.Schema }, ct);
        var existing = (await MetaRepository.ReadRegistryAsync(conn, Core.ComponentId, ct))
            .Select(r => (r.ObjectType, r.ParentObjectName, r.ObjectName)).ToHashSet();

        async Task Reg(SchemaObjectType t, string name, string parent, string? hash)
        {
            if (existing.Contains((t, parent, name))) return;
            await MetaRepository.RegisterAsync(conn, new RegistryObject(0, Core.ComponentId, migrationId, t,
                Core.Schema, name, parent,
                OwnershipMode.Exclusive, ObjectState.Active, hash), null, ct);
        }

        foreach (var e in Core.Enums.Where(e => cat.Enum(Core.Schema, e.Name) is not null))
            await Reg(SchemaObjectType.Type, e.Name, "", null);
        foreach (var t in Core.Tables.Where(t => cat.Relation(Core.Schema, t.Name) is not null))
            await Reg(SchemaObjectType.Table, t.Name, "", cat.TableHash(Core.Schema, t.Name));
        foreach (var i in Core.Indexes.Where(i => cat.Index(Core.Schema, i.Name) is not null))
            await Reg(SchemaObjectType.Index, i.Name, i.Table, cat.IndexHash(Core.Schema, i.Name));
        foreach (var v in Core.Views.Where(v => cat.Relation(Core.Schema, v.Name) is not null))
            await Reg(SchemaObjectType.View, v.Name, "", null);
        foreach (var f in Core.Functions.Where(f => cat.FunctionsNamed(Core.Schema, f.Name).Any()))
            await Reg(SchemaObjectType.Function, f.Name, "", null);
        foreach (var t in Core.Triggers.Where(t => cat.Trigger(Core.Schema, t.Table, t.Name) is not null))
            await Reg(SchemaObjectType.Trigger, t.Name, t.Table, null);
    }

    // =====================================================================================
    // Operacje na schemacie pod blokadą (dla Extension Managera)
    // =====================================================================================

    /// <summary>Wykonuje operację na połączeniu migracyjnym (albo runtime, gdy nie ma osobnego konta) pod blokadą migracyjną.</summary>
    public async Task<T> WithMigrationLockAsync<T>(ConnectionProfile p,
        Func<NpgsqlConnection, DatabaseCapabilities, Task<T>> action, CancellationToken ct = default)
    {
        var cs = _factory.Build(p, ConnectionPurpose.Migration);
        await using var conn = new NpgsqlConnection(cs);
        await conn.OpenAsync(ct);
        var caps = await DatabaseCapabilityDetector.DetectAsync(conn, ct);
        if (!await MetaRepository.ExistsAsync(conn, ct)) throw new InvalidOperationException("meta_missing");

        var (lck, err) = await MigrationLock.AcquireAsync(conn, cs, LockWait, _audit, ct);
        if (lck is null) throw new InvalidOperationException(err);
        await using (lck)
        {
            return await action(conn, caps);
        }
    }

    // =====================================================================================
    // Skrypt dla administratora
    // =====================================================================================

    /// <summary>
    /// Skrypt naprawczy do ręcznego wykonania przez administratora (zamiast podnoszenia uprawnień konta runtime).
    /// Bez sekretów. Pozycje wymagające przeglądu są zakomentowane – administrator świadomie je odkomentowuje.
    /// </summary>
    public string BuildAdminScript(ConnectionProfile p, LifecycleCheck check)
    {
        var sb = new StringBuilder();

        void Line(string s = "")
        {
            sb.AppendLine(s);
        }

        static string Term(string s)
        {
            return s.TrimEnd().EndsWith(';') ? s.TrimEnd() : s.TrimEnd() + ";";
        }

        Line("-- =====================================================================");
        Line("-- EwidencjaHomeLab – skrypt naprawczy schematu bazy (dla administratora)");
        Line($"-- Wygenerowano: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        Line($"-- Profil: {p.DisplayName} ({p.Username}@{p.Host}:{p.Port}/{p.DatabaseName}) – bez haseł");
        Line($"-- Silnik: {check.Capabilities?.ProviderName} {check.Capabilities?.ServerVersionNum}");
        Line($"-- Manifest Core: wersja {Core.Version}, {Core.Fingerprint()}");
        Line("-- Wykonaj jako właściciel obiektów (np. postgres) PO wykonaniu kopii zapasowej.");
        Line("-- Role (np. inwentarz_user) muszą już istnieć – ten skrypt ich nie tworzy.");
        Line("-- =====================================================================");
        Line();

        if (!check.Report.MetaAvailable)
        {
            Line("-- 1. Rejestr metadanych hosta (ehm_meta)");
            foreach (var s in MetaSchema.BootstrapStatements) Line(Term(s));
            foreach (var s in MetaSchema.RuntimeGrantStatements(SqlText.Ident(p.Username))) Line(Term(s));
            Line();
        }

        if (check.NeedsInitialMigration)
        {
            Line($"-- 2. Struktura Core na pustej bazie (migracja {CoreSchemaManifest.InitialMigrationId})");
            Line("BEGIN;");
            foreach (var s in Core.CreationStatements()) Line(Term(s));
            foreach (var s in RuntimeGrants(p.Username)) Line(Term(s));
            Line("COMMIT;");
            Line();
        }

        var auto = check.Report.AutomaticRepairs;
        if (auto.Count > 0)
        {
            Line("-- 3. Bezpieczne naprawy (brakujące obiekty o znanej definicji)");
            foreach (var f in auto)
            {
                Line($"-- [{f.Class}] {f.ObjectType} {f.Path}: {f.Message}");
                if (f.Repair!.Transactional) Line("BEGIN;");
                foreach (var s in f.Repair.Statements) Line(Term(s));
                if (f.Repair.Transactional) Line("COMMIT;");
            }

            Line();
        }

        var manual = check.Report.ManualRepairs;
        if (manual.Count > 0)
        {
            Line("-- 4. Zmiany wymagające przeglądu i potwierdzenia (ZAKOMENTOWANE – odkomentuj świadomie)");
            foreach (var f in manual)
            {
                Line($"-- [{f.Class}] {f.ObjectType} {f.Path}: {f.Message}");
                if (f.Note is not null) Line($"--   Uwaga: {f.Note}");
                if (f.Repair!.RequiresBackup) Line("--   Wymaga kopii zapasowej.");
                foreach (var s in f.Repair.Statements)
                foreach (var l in Term(s).Split('\n'))
                    Line("-- " + l);
            }

            Line();
        }

        var conflicts = check.Report.Findings.Where(f => f.Class is DifferenceClass.Conflict && f.Repair is null)
            .ToList();
        if (conflicts.Count > 0)
        {
            Line("-- 5. Konflikty do ręcznego rozstrzygnięcia (brak automatycznej propozycji)");
            foreach (var f in conflicts)
            {
                Line($"-- {f.ObjectType} {f.Path}: {f.Message}");
                if (f.Expected is not null) Line($"--   oczekiwano: {f.Expected.ReplaceLineEndings(" ")}");
                if (f.Actual is not null) Line($"--   w bazie:    {f.Actual.ReplaceLineEndings(" ")}");
                if (f.Note is not null) Line($"--   uwaga:      {f.Note}");
            }

            Line();
        }

        Line("-- Po wykonaniu skryptu połącz się ponownie z aplikacji: walidacja zarejestruje stan w ehm_meta.");
        return sb.ToString();
    }
}