using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Database.Connections;
using EwidencjaHomeLab.Database.Extensions;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Contracts;
using YBNpgsql;

namespace EwidencjaHomeLab.Extensions.Data;

/// <summary>
/// Most między rozszerzeniami a aktywną bazą. Rozszerzenie nie dostaje connection stringa ani połączenia:
/// host wykonuje każdą operację na aktywnym profilu, w obrębie schematu i obiektów zarejestrowanych jako należące do rozszerzenia.
/// DDL (migracje, odinstalowanie, przejęcie) idzie kontem migracyjnym pod blokadą migracyjną.
/// </summary>
internal sealed class ExtensionDatabaseBridge
{
    private readonly HostDatabase _db;
    private readonly ExtensionDataStore _store = new();

    public ExtensionDatabaseBridge(HostDatabase db)
    {
        _db = db;
    }

    public bool HasActive => _db.Active is not null;

    public string? ActiveProfileName => _db.Active?.DisplayName;

    private ConnectionProfile Active => _db.Active ?? throw new InvalidOperationException("no_database");

    private ExtensionSchemaService Service(ConnectionProfile p)
    {
        return _db.Lifecycle.CreateExtensionService(p);
    }

    /// <summary>Konto runtime, któremu migracje nadają uprawnienia (gdy DDL wykonuje osobne konto migracyjne).</summary>
    private static string? RuntimeRole(ConnectionProfile p)
    {
        return p.HasMigrationAccount ? p.Username : null;
    }

    private async Task<NpgsqlConnection> OpenRuntimeAsync(CancellationToken ct)
    {
        var c = new NpgsqlConnection(_db.Factory.Build(Active, ConnectionPurpose.Runtime));
        try
        {
            await c.OpenAsync(ct);
            return c;
        }
        catch
        {
            await c.DisposeAsync();
            throw;
        }
    }

    private Task<T> Locked<T>(Func<NpgsqlConnection, DatabaseCapabilities, Task<T>> action,
        CancellationToken ct = default)
    {
        return _db.Lifecycle.WithMigrationLockAsync(Active, action, ct);
    }

    // ---------- stan i migracje ----------

    public async Task<ExtensionSchemaStateDto> StateAsync(ExtensionPackageInfo pkg, CancellationToken ct = default)
    {
        var db = pkg.Manifest.Database;
        if (db is null) return new ExtensionSchemaStateDto(null, "0", "0", Array.Empty<string>(), "NoDatabase");
        if (!HasActive)
            return new ExtensionSchemaStateDto(db.Schema, "0", db.SchemaVersion, Array.Empty<string>(), "NoDatabase");

        try
        {
            await using var c = await OpenRuntimeAsync(ct);
            return await Service(Active).GetStateAsync(c, pkg, ct);
        }
        catch (Exception)
        {
            return new ExtensionSchemaStateDto(db.Schema, "0", db.SchemaVersion, Array.Empty<string>(), "Unavailable");
        }
    }

    public async Task<MigrationPlanDto> PreviewAsync(ExtensionPackageInfo pkg, CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await Service(Active).PreviewAsync(c, pkg, RuntimeRole(Active), ct);
    }

    public Task<ExtensionMigrationOutcome> ApplyAsync(ExtensionPackageInfo pkg, string? upToMigrationId,
        bool allowDestructive, CancellationToken ct = default)
    {
        var p = Active;
        return Locked(
            (c, caps) => Service(p).ApplyAsync(c, caps, pkg, RuntimeRole(p), upToMigrationId, allowDestructive, ct),
            ct);
    }

    public async Task<IReadOnlyList<ExtensionSchemaObjectDto>> OwnedObjectsAsync(string extId,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        if (!await MetaRepository.ExistsAsync(c, ct)) return Array.Empty<ExtensionSchemaObjectDto>();
        return ExtensionSchemaService.ToDto(
            (await MetaRepository.ReadRegistryAsync(c, extId, ct)).Where(o => o.State != ObjectState.PendingDelete));
    }

    public async Task<IReadOnlyList<ExtensionInstallation>> InstallationsAsync(CancellationToken ct = default)
    {
        if (!HasActive) return Array.Empty<ExtensionInstallation>();
        await using var c = await OpenRuntimeAsync(ct);
        return await MetaRepository.ExistsAsync(c, ct)
            ? await MetaRepository.ReadInstallationsAsync(c, ct)
            : Array.Empty<ExtensionInstallation>();
    }

    /// <summary>Historia migracji rozszerzenia w aktywnej bazie (najnowsze najpierw).</summary>
    public async Task<IReadOnlyList<MigrationRecord>> MigrationsAsync(string extId, CancellationToken ct = default)
    {
        if (!HasActive) return Array.Empty<MigrationRecord>();
        await using var c = await OpenRuntimeAsync(ct);
        if (!await MetaRepository.ExistsAsync(c, ct)) return Array.Empty<MigrationRecord>();
        return (await MetaRepository.ReadMigrationsAsync(c, extId, ct)).OrderByDescending(m => m.AppliedAt).ToList();
    }

    /// <summary>Rejestruje instalację/włączenie w ehm_meta aktywnej bazy (najlepsza próba: brak uprawnień nie blokuje pracy).</summary>
    public async Task SetEnabledAsync(ExtensionManifest m, bool enabled)
    {
        if (!HasActive || m.Database is null) return;
        var p = Active;
        try
        {
            await Locked(async (c, _) =>
            {
                var svc = Service(p);
                if (await ExtensionSchemaService.InstallationAsync(c, m.Id) is null)
                    await svc.RegisterInstallationAsync(c, m, enabled);
                else await svc.SetEnabledAsync(c, m.Id, enabled);
                return true;
            });
        }
        catch
        {
            // stan włączenia w bazie ma charakter informacyjny
        }
    }

    // ---------- przejęcie danych pozostawionych ----------

    public async Task<TakeoverPlan> PlanTakeoverAsync(ExtensionPackageInfo pkg, CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await Service(Active).PlanTakeoverAsync(c, pkg, ct);
    }

    public Task<bool> ExecuteTakeoverAsync(TakeoverPlan plan, ExtensionManifest m, CancellationToken ct = default)
    {
        var p = Active;
        return Locked((c, _) => Service(p).ExecuteTakeoverAsync(c, plan, m, p.Id, ct), ct);
    }

    // ---------- odinstalowanie ----------

    public async Task<UninstallPlan> PlanUninstallAsync(string extId, UninstallPolicy policy,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await Service(Active).PlanUninstallAsync(c, extId, policy, ct);
    }

    /// <summary>Wykonuje plan pod blokadą; dla DeleteData plan jest liczony ponownie (stan mógł się zmienić od podglądu).</summary>
    public Task<UninstallOutcome> ExecuteUninstallAsync(string extId, UninstallPolicy policy, bool backup,
        string backupRoot, CancellationToken ct = default)
    {
        var p = Active;
        return Locked(async (c, caps) =>
        {
            var svc = Service(p);
            var plan = await svc.PlanUninstallAsync(c, extId, policy, ct);
            if (!plan.CanExecute)
                return new UninstallOutcome(false, 0, Array.Empty<string>(), string.Join("; ", plan.Blockers));

            string? backupInfo = null;
            if (backup && policy == UninstallPolicy.DeleteData && plan.RecordCount > 0)
                backupInfo = await svc.BackupAsync(c, extId, backupRoot, ct);

            return await svc.ExecuteUninstallAsync(c, caps, plan, backupInfo, p.Id, ct);
        }, ct);
    }

    // ---------- dane własne rozszerzenia ----------

    public async Task<ExtensionRowsDto?> QueryAsync(string extId, ExtensionQueryRequest req,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.QueryAsync(c, extId, req, ct);
    }

    public async Task<CountDto?> CountAsync(string extId, ExtensionCountRequest req, CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.CountAsync(c, extId, req, ct);
    }

    public async Task<BatchResultDto> BatchAsync(string extId, ExtensionBatchRequest req,
        IReadOnlyDictionary<string, string>? idPrefixes, CancellationToken ct = default)

    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.BatchAsync(c, extId, req, idPrefixes, ct);
    }


    public async Task<IReadOnlyList<ExtensionSearchHit>?> SearchAsync(
        string extId, ExtensionSearchSource source, string text, int limit, CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.SearchAsync(c, extId, source, text, limit, ct);
    }

    public async Task<IReadOnlyList<ExtensionSearchHit>?> FindAsync(
        string extId, ExtensionSearchSource source, IReadOnlyList<ExtensionSearchCriterion> criteria, bool all,
        int limit,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.FindAsync(c, extId, source, criteria, all, limit, ct);
    }


    public async Task<ExtensionRowsDto?> ListAsync(string extId, ExtensionRowsRequest req,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.ListAsync(c, extId, req, ct);
    }

    public async Task<OperationResult> InsertAsync(string extId, ExtensionInsertRequest req,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.InsertAsync(c, extId, req, ct);
    }

    public async Task<OperationResult> UpdateAsync(string extId, ExtensionUpdateRequest req,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.UpdateAsync(c, extId, req, ct);
    }

    public async Task<OperationResult> DeleteAsync(string extId, ExtensionDeleteRequest req,
        CancellationToken ct = default)
    {
        await using var c = await OpenRuntimeAsync(ct);
        return await _store.DeleteAsync(c, extId, req, ct);
    }
}