using EwidencjaHomeLab.Database.Audit;
using YBNpgsql;

namespace EwidencjaHomeLab.Database.Schema;

/// <summary>
/// Blokada migracyjna dla konkretnej bazy. Najpierw advisory lock (PostgreSQL; YSQL tylko jeśli obsługuje),
/// a gdy silnik go nie obsługuje – rekord w ehm_meta.migration_lock przejmowany atomowo, z timeoutem i odświeżaniem.
/// Dzięki temu dwie instancje aplikacji nie wykonują jednocześnie tych samych migracji.
/// </summary>
public sealed class MigrationLock : IAsyncDisposable
{
    /// <summary>"EHM_LOCK" jako liczba – stały klucz blokady doradczej w obrębie bazy.</summary>
    public const long AdvisoryKey = 0x45484D5F4C4F434B;

    public static readonly TimeSpan LeaseTime = TimeSpan.FromMinutes(2);

    private readonly NpgsqlConnection _conn;
    private readonly string? _heartbeatConnectionString;
    private readonly ILifecycleAudit? _audit;
    private readonly CancellationTokenSource _heartbeat = new();
    private Task? _heartbeatTask;

    private MigrationLock(NpgsqlConnection conn, string mode, string instance, string? heartbeatCs,
        ILifecycleAudit? audit)
    {
        _conn = conn;
        Mode = mode;
        Instance = instance;
        _heartbeatConnectionString = heartbeatCs;
        _audit = audit;
    }

    /// <summary>"advisory" albo "table".</summary>
    public string Mode { get; }

    public string Instance { get; }

    public static string NewInstanceId()
    {
        var id = $"{Environment.MachineName}/{Environment.ProcessId}/{Guid.NewGuid():N}";
        return id.Length > 120 ? id[^120..] : id;
    }

    /// <param name="conn">Połączenie, na którym będą wykonywane migracje (advisory lock jest sesyjny).</param>
    /// <param name="heartbeatConnectionString">Osobne połączenie do odświeżania blokady tabelowej (Npgsql nie pozwala na równoległe polecenia na jednym połączeniu).</param>
    public static async Task<(MigrationLock? Lock, string? Error)> AcquireAsync(
        NpgsqlConnection conn, string heartbeatConnectionString, TimeSpan wait, ILifecycleAudit? audit = null,
        CancellationToken ct = default)
    {
        var instance = NewInstanceId();
        var deadline = DateTime.UtcNow + wait;
        var advisorySupported = true;

        while (true)
        {
            if (advisorySupported)
            {
                try
                {
                    await using var cmd = new NpgsqlCommand("SELECT pg_try_advisory_lock(@k)", conn);
                    cmd.Parameters.AddWithValue("k", AdvisoryKey);
                    if ((bool)(await cmd.ExecuteScalarAsync(ct))!)
                    {
                        audit?.Record("migration.lock.acquire", true, "advisory", instance);
                        return (new MigrationLock(conn, "advisory", instance, null, audit), null);
                    }
                }
                catch (PostgresException)
                {
                    advisorySupported = false; // np. YSQL bez obsługi blokad doradczych
                    continue;
                }
            }
            else
            {
                if (!await MetaRepository.ExistsAsync(conn, ct))
                    return (null,
                        "lock_unavailable: advisory locks unsupported and ehm_meta.migration_lock does not exist");

                await using var cmd = new NpgsqlCommand($"""
                                                         UPDATE ehm_meta.migration_lock
                                                         SET holder_application = 'EwidencjaHomeLab', holder_instance = @i, acquired_at = now(), refreshed_at = now(),
                                                             expires_at = now() + interval '{(int)LeaseTime.TotalSeconds} seconds'
                                                         WHERE lock_name = 'migrations' AND (holder_instance IS NULL OR expires_at < now() OR holder_instance = @i)
                                                         """, conn);
                cmd.Parameters.AddWithValue("i", instance);
                if (await cmd.ExecuteNonQueryAsync(ct) == 1)
                {
                    var l = new MigrationLock(conn, "table", instance, heartbeatConnectionString, audit);
                    l.StartHeartbeat();
                    audit?.Record("migration.lock.acquire", true, "table", instance);
                    return (l, null);
                }
            }

            if (DateTime.UtcNow >= deadline)
            {
                audit?.Record("migration.lock.acquire", false, "timeout", instance);
                return (null, "lock_timeout: another instance is running migrations on this database");
            }

            await Task.Delay(500, ct);
        }
    }

    private void StartHeartbeat()
    {
        _heartbeatTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            try
            {
                while (await timer.WaitForNextTickAsync(_heartbeat.Token))
                {
                    await using var c = new NpgsqlConnection(_heartbeatConnectionString);
                    await c.OpenAsync(_heartbeat.Token);
                    await using var cmd = new NpgsqlCommand($"""
                                                             UPDATE ehm_meta.migration_lock SET refreshed_at = now(), expires_at = now() + interval '{(int)LeaseTime.TotalSeconds} seconds'
                                                             WHERE lock_name = 'migrations' AND holder_instance = @i
                                                             """, c);
                    cmd.Parameters.AddWithValue("i", Instance);
                    await cmd.ExecuteNonQueryAsync(_heartbeat.Token);
                }
            }
            catch
            {
                // koniec pracy albo chwilowy brak połączenia: blokada wygaśnie sama po LeaseTime
            }
        });
    }

    public async ValueTask DisposeAsync()
    {
        _heartbeat.Cancel();
        try
        {
            if (_heartbeatTask is not null) await _heartbeatTask;
        }
        catch
        {
        }

        try
        {
            if (Mode == "advisory")
            {
                await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@k)", _conn);
                cmd.Parameters.AddWithValue("k", AdvisoryKey);
                await cmd.ExecuteScalarAsync();
            }
            else
            {
                await using var cmd = new NpgsqlCommand(
                    "UPDATE ehm_meta.migration_lock SET holder_instance = NULL, expires_at = NULL WHERE lock_name = 'migrations' AND holder_instance = @i",
                    _conn);
                cmd.Parameters.AddWithValue("i", Instance);
                await cmd.ExecuteNonQueryAsync();
            }

            _audit?.Record("migration.lock.release", true, Mode, Instance);
        }
        catch (Exception ex)
        {
            _audit?.Record("migration.lock.release", false, Mode, ex.Message);
        }
    }
}