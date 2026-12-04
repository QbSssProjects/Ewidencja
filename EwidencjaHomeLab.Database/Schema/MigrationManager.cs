using EwidencjaHomeLab.Database.Audit;
using EwidencjaHomeLab.Database.Connections;
using YBNpgsql;

namespace EwidencjaHomeLab.Database.Schema;

/// <summary>Obiekt deklarowany przez migrację (dla rejestru własności).</summary>
public sealed record DeclaredObject(
    SchemaObjectType Type,
    string Schema,
    string Name,
    string Parent = "",
    OwnershipMode Mode = OwnershipMode.Exclusive,
    string Action = "create");

/// <summary>Kontrakt migracji (sekcja 10.3): identyfikator, wersje, checksum, obiekty, zależności, transakcyjność, odwracalność, backup, potwierdzenie, warunki.</summary>
public sealed record MigrationDefinition(
    string Id,
    string ComponentId,
    string FromVersion,
    string ToVersion,
    IReadOnlyList<string> Statements)
{
    public bool Transactional { get; init; } = true;
    public bool Reversible { get; init; }
    public bool RequiresBackup { get; init; }
    public bool RequiresConfirmation { get; init; }
    public IReadOnlyList<string> DependsOn { get; init; } = Array.Empty<string>();
    public IReadOnlyList<DeclaredObject> Objects { get; init; } = Array.Empty<DeclaredObject>();

    /// <summary>Warunek wstępny na migawce katalogu; zwraca opis problemu albo null.</summary>
    public Func<DatabaseCatalog, string?>? Precondition { get; init; }

    /// <summary>Warunek końcowy (stan po migracji zgodny z manifestem); zwraca opis problemu albo null.</summary>
    public Func<DatabaseCatalog, string?>? Postcondition { get; init; }

    /// <summary>Checksum podany przez autora (np. z manifestu rozszerzenia); domyślnie liczony z instrukcji.</summary>
    public string? DeclaredChecksum { get; init; }

    public string Checksum => DeclaredChecksum ?? SqlText.Sha256(string.Join("\n;\n", Statements));
}

public sealed record MigrationResult(
    string MigrationId,
    bool Success,
    MigrationStatus? Status,
    string? Error,
    int ExecutedStatements,
    bool Skipped = false);

/// <summary>
/// Migration Manager: rejestruje, wersjonuje i wykonuje migracje. Idempotencja z punktu widzenia rejestru:
/// zakończona migracja nie wykona się drugi raz; przerwana (Started) nie jest uruchamiana ślepo ponownie.
/// </summary>
public sealed class MigrationManager
{
    private readonly ILifecycleAudit _audit;
    private readonly string _appliedBy;

    public MigrationManager(ILifecycleAudit audit, string appliedBy)
    {
        _audit = audit;
        _appliedBy = appliedBy.Length > 120 ? appliedBy[..120] : appliedBy;
    }

    public async Task<MigrationResult> ExecuteAsync(
        NpgsqlConnection conn, DatabaseCapabilities caps, MigrationDefinition m,
        IReadOnlyCollection<string> schemasToInspect,
        bool retryFailed = false, CancellationToken ct = default)
    {
        var existing =
            (await MetaRepository.ReadMigrationsAsync(conn, m.ComponentId, ct)).FirstOrDefault(r =>
                r.MigrationId == m.Id);

        if (existing is { Status: MigrationStatus.Completed or MigrationStatus.Baselined })
        {
            if (existing.Checksum != m.Checksum)
                _audit.Record("migration.checksum_mismatch", false, m.Id,
                    $"recorded {existing.Checksum}, current {m.Checksum}");
            return new MigrationResult(m.Id, true, existing.Status, null, 0, true);
        }

        var completed = (await MetaRepository.ReadMigrationsAsync(conn, null, ct))
            .Where(r => r.Status is MigrationStatus.Completed or MigrationStatus.Baselined).Select(r => r.MigrationId)
            .ToHashSet();
        var missingDeps = m.DependsOn.Where(d => !completed.Contains(d)).ToList();
        if (missingDeps.Count > 0)
            return Fail(m, null, $"missing dependencies: {string.Join(", ", missingDeps)}");

        if (existing is { Status: MigrationStatus.Started })
        {
            // utrata połączenia w trakcie: sprawdzamy stan końcowy zamiast uruchamiać ponownie
            var cat = await CatalogReader.ReadAsync(conn, schemasToInspect, ct);
            var post = m.Postcondition?.Invoke(cat);
            if (post is null && m.Postcondition is not null)
            {
                await Record(conn, m, MigrationStatus.Completed, "verified after interruption", null, ct);
                return new MigrationResult(m.Id, true, MigrationStatus.Completed, null, 0);
            }

            return Fail(m, MigrationStatus.Started,
                "interrupted migration requires manual review: " + (post ?? "no postcondition"));
        }

        if (existing is { Status: MigrationStatus.Failed } && !retryFailed)
            return Fail(m, MigrationStatus.Failed, "previous attempt failed: " + existing.Details);

        if (m.Precondition is not null)
        {
            var pre = m.Precondition(await CatalogReader.ReadAsync(conn, schemasToInspect, ct));
            if (pre is not null) return Fail(m, null, "precondition: " + pre);
        }

        var transactional = m.Transactional && caps.SupportsTransactionalDdl;
        var executed = 0;
        _audit.Record("migration.start", true, m.Id,
            $"component={m.ComponentId}; {m.FromVersion}->{m.ToVersion}; transactional={transactional}");

        if (transactional)
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            try
            {
                foreach (var sql in m.Statements)
                {
                    await using var cmd = new NpgsqlCommand(sql, conn, tx);
                    await cmd.ExecuteNonQueryAsync(ct);
                    executed++;
                }

                await MetaRepository.UpsertMigrationAsync(conn, Rec(m, MigrationStatus.Completed, null), tx, ct);
                await tx.CommitAsync(ct);
            }
            catch (Exception ex)
            {
                try
                {
                    await tx.RollbackAsync(CancellationToken.None);
                }
                catch
                {
                }

                var msg = SecretRedactor.Describe(ex);
                await SafeRecord(conn, m, MigrationStatus.Failed, $"rolled back after statement {executed + 1}: {msg}");
                return Fail(m, MigrationStatus.Failed, msg, executed);
            }
        }
        else
        {
            await Record(conn, m, MigrationStatus.Started, null, null, ct);
            try
            {
                foreach (var sql in m.Statements)
                {
                    await using var cmd = new NpgsqlCommand(sql, conn);
                    await cmd.ExecuteNonQueryAsync(ct);
                    executed++;
                }
            }
            catch (Exception ex)
            {
                var msg = SecretRedactor.Describe(ex);
                await SafeRecord(conn, m, MigrationStatus.Failed,
                    $"failed at statement {executed + 1} of {m.Statements.Count} (no rollback: non-transactional DDL): {msg}");
                return Fail(m, MigrationStatus.Failed, msg, executed);
            }

            await Record(conn, m, MigrationStatus.Completed, null, null, ct);
        }

        if (m.Postcondition is not null)
        {
            var post = m.Postcondition(await CatalogReader.ReadAsync(conn, schemasToInspect, ct));
            if (post is not null)
            {
                await SafeRecord(conn, m, MigrationStatus.Failed, "postcondition failed: " + post);
                return Fail(m, MigrationStatus.Failed, "postcondition: " + post, executed);
            }
        }

        _audit.Record("migration.complete", true, m.Id, $"statements={executed}");
        return new MigrationResult(m.Id, true, MigrationStatus.Completed, null, executed);
    }

    /// <summary>Przyjęcie istniejącej struktury bez wykonywania instrukcji (baza utworzona przed wprowadzeniem rejestru).</summary>
    public async Task BaselineAsync(NpgsqlConnection conn, MigrationDefinition m, string details,
        CancellationToken ct = default)
    {
        await Record(conn, m, MigrationStatus.Baselined, details, null, ct);
        _audit.Record("migration.baseline", true, m.Id, details);
    }

    private MigrationRecord Rec(MigrationDefinition m, MigrationStatus s, string? details)
    {
        return new MigrationRecord(m.Id, m.ComponentId, m.FromVersion, m.ToVersion, m.Checksum, DateTimeOffset.UtcNow,
            _appliedBy, s,
            details);
    }

    private Task Record(NpgsqlConnection c, MigrationDefinition m, MigrationStatus s, string? details,
        NpgsqlTransaction? tx, CancellationToken ct)
    {
        return MetaRepository.UpsertMigrationAsync(c, Rec(m, s, details), tx, ct);
    }

    private async Task SafeRecord(NpgsqlConnection c, MigrationDefinition m, MigrationStatus s, string details)
    {
        try
        {
            await Record(c, m, s, details.Length > 4000 ? details[..4000] : details, null, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _audit.Record("migration.record_failed", false, m.Id, SecretRedactor.Describe(ex));
        }
    }

    private MigrationResult Fail(MigrationDefinition m, MigrationStatus? status, string error, int executed = 0)
    {
        _audit.Record("migration.fail", false, m.Id, error);
        return new MigrationResult(m.Id, false, status, error, executed);
    }
}

/// <summary>Kanoniczny zestaw migracji Core.</summary>
public static class CoreMigrations
{
    public static MigrationDefinition Initial(SchemaManifest m)
    {
        return new MigrationDefinition(CoreSchemaManifest.InitialMigrationId, CoreSchemaManifest.ComponentId, "0",
            m.Version,
            m.CreationStatements())
        {
            Transactional = true,
            Reversible = false,
            Objects = m.Tables.Select(t => new DeclaredObject(SchemaObjectType.Table, m.Schema, t.Name))
                .Concat(m.Enums.Select(e => new DeclaredObject(SchemaObjectType.Type, m.Schema, e.Name)))
                .Concat(m.Indexes.Select(i => new DeclaredObject(SchemaObjectType.Index, m.Schema, i.Name, i.Table)))
                .Concat(m.Views.Select(v => new DeclaredObject(SchemaObjectType.View, m.Schema, v.Name)))
                .Concat(m.Functions.Select(f => new DeclaredObject(SchemaObjectType.Function, m.Schema, f.Name)))
                .Concat(m.Triggers.Select(t => new DeclaredObject(SchemaObjectType.Trigger, m.Schema, t.Name, t.Table)))
                .ToList(),
            // tylko na pustej bazie: istniejącą strukturę przyjmujemy (baseline) albo naprawiamy obiekt po obiekcie
            Precondition = cat =>
                m.Tables.Where(t => cat.Relation(m.Schema, t.Name) is not null).Select(t => t.Name).ToList() is
                    { Count: > 0 } present
                    ? "core tables already exist: " + string.Join(", ", present)
                    : null,
            Postcondition = cat =>
            {
                var errors = SchemaValidator.ValidateCore(m, cat).Where(f => f.Severity == FindingSeverity.Error)
                    .ToList();
                return errors.Count == 0 ? null : string.Join("; ", errors.Take(5).Select(e => e.ToString()));
            }
        };
    }

    public static MigrationDefinition Bootstrap()
    {
        return new MigrationDefinition(MetaSchema.BootstrapMigrationId, MetaSchema.ComponentId, "0", MetaSchema.Version,
            MetaSchema.BootstrapStatements);
    }

    /// <summary>Pojedyncza akcja naprawcza zapisywana w rejestrze jako migracja (wersjonowana definicją manifestu). Znacznik czasu w id: ta sama naprawa może być potrzebna ponownie.</summary>
    public static MigrationDefinition FromRepair(RepairAction a, string component, string version)
    {
        return new MigrationDefinition($"repair:{a.Id}@{version}:{DateTime.UtcNow:yyyyMMddHHmmssfff}", component,
            version, version,
            a.Statements)
        {
            Transactional = a.Transactional,
            RequiresBackup = a.RequiresBackup,
            RequiresConfirmation = a.RequiresConfirmation
        };
    }
}