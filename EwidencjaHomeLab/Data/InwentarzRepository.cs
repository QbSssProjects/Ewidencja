using EwidencjaHomeLab.Models;
using YBNpgsql;

namespace EwidencjaHomeLab.Data;

/// <summary>
/// Warstwa danych: czyste zapytania SQL przez Npgsql.
/// ID (U/1/26/10/2026 itd.) generuje baza przez DEFAULT generuj_id('U'|'Z'),
/// więc tutaj tylko pobieramy je z RETURNING id.
/// </summary>
public sealed partial class InwentarzRepository
{
    private NpgsqlDataSource? _ds;

    private NpgsqlDataSource Ds => _ds ??
        throw new InvalidOperationException("Brak połączenia z bazą. Skonfiguruj je w menu Plik → Ustawienia bazy danych.");

    public bool JestSkonfigurowane => _ds is not null;

    /// <summary>Ustawia (lub podmienia) połączenie. Connection string pochodzi z ustawień użytkownika, nie z kodu.</summary>
    public void Konfiguruj(string connectionString)
    {
        var stary = _ds;
        _ds = NpgsqlDataSource.Create(connectionString);
        stary?.Dispose();
    }

    /// <summary>Sprawdza, czy z podanym connection stringiem da się połączyć (rzuca wyjątek, jeśli nie).</summary>
    public static async Task TestujPolaczenieAsync(string connectionString)
    {
        await using var zrodlo = NpgsqlDataSource.Create(connectionString);
        await using var cmd = zrodlo.CreateCommand("SELECT 1");
        await cmd.ExecuteScalarAsync();
    }

    // ---------- helpery ----------

    private static NpgsqlParameter P(string name, object? value) => new(name, value ?? DBNull.Value);

    private static string? Str(NpgsqlDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);

    private static T? Val<T>(NpgsqlDataReader r, int i) where T : struct =>
        r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);

    private async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, params NpgsqlParameter[] ps)
    {
        await using var cmd = Ds.CreateCommand(sql);
        cmd.Parameters.AddRange(ps);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }

    private async Task<int> ExecAsync(string sql, params NpgsqlParameter[] ps)
    {
        await using var cmd = Ds.CreateCommand(sql);
        cmd.Parameters.AddRange(ps);
        return await cmd.ExecuteNonQueryAsync();
    }

    private async Task<T> ScalarAsync<T>(string sql, params NpgsqlParameter[] ps)
    {
        await using var cmd = Ds.CreateCommand(sql);
        cmd.Parameters.AddRange(ps);
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    // ---------- zestawy ----------

    public Task<List<Zestaw>> ZestawyAsync() => QueryAsync(
        "SELECT id, nazwa, opis FROM zestawy ORDER BY utworzono, nazwa",
        r => new Zestaw(r.GetString(0), r.GetString(1), Str(r, 2)));

    public Task<string> DodajZestawAsync(string nazwa, string? opis) => ScalarAsync<string>(
        "INSERT INTO zestawy (nazwa, opis) VALUES (@n, @o) RETURNING id",
        P("n", nazwa), P("o", opis));

    public Task<int> ZapiszZestawAsync(string id, string nazwa, string? opis) => ExecAsync(
        "UPDATE zestawy SET nazwa = @n, opis = @o WHERE id = @id",
        P("id", id), P("n", nazwa), P("o", opis));

    public Task<int> UsunZestawAsync(string id) => ExecAsync(
        "DELETE FROM zestawy WHERE id = @id", P("id", id));

    // ---------- urządzenia ----------
    
    
    public Task<int> UsunUrzadzenieAsync(string id) => ExecAsync(
        "DELETE FROM urzadzenia WHERE id = @id", P("id", id));

    // ---------- definicje parametrów i opcje ----------
    
    public Task<int> UsunDefinicjeAsync(long id) => ExecAsync(
        "DELETE FROM definicje_parametrow WHERE id = @id", P("id", id));

    public Task<List<OpcjaParametru>> OpcjeAsync() => QueryAsync(
        "SELECT id, parametr_id, wartosc FROM opcje_parametrow ORDER BY wartosc",
        r => new OpcjaParametru(r.GetInt64(0), r.GetInt64(1), r.GetString(2)));

    public Task<int> DodajOpcjeAsync(long parametrId, string wartosc) => ExecAsync(
        "INSERT INTO opcje_parametrow (parametr_id, wartosc) VALUES (@p, @w)",
        P("p", parametrId), P("w", wartosc));

    public Task<int> UsunOpcjeAsync(long id) => ExecAsync(
        "DELETE FROM opcje_parametrow WHERE id = @id", P("id", id));

    // ---------- wartości parametrów ----------

    /// <summary>
    /// Zwraca WSZYSTKIE zdefiniowane parametry; dla tych, które obiekt już ma, są wypełnione wartości.
    /// Dzięki temu formularz zawsze pokazuje pełną listę pól do uzupełnienia.
    /// </summary>

    /// <summary>Zapis w jednej transakcji: kasuje stare wartości obiektu i wstawia niepuste.</summary>
   
}