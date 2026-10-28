using EwidencjaHomeLab.Models;
using YBNpgsql;

namespace EwidencjaHomeLab.Data;

/// <summary>
/// Warstwa danych: czyste zapytania SQL przez Npgsql.
/// ID (U/1/26/10/2026 itd.) generuje baza przez DEFAULT generuj_id('U'|'Z'),
/// więc tutaj tylko pobieramy je z RETURNING id.
/// </summary>
public sealed class InwentarzRepository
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

    public Task<List<Urzadzenie>> UrzadzeniaAsync(string? zestawId = null) => QueryAsync(
        """
        SELECT id, nazwa, producent, model, numer_seryjny, zestaw_id
        FROM urzadzenia
        WHERE (@z::text IS NULL OR zestaw_id = @z)
        ORDER BY utworzono, nazwa
        """,
        r => new Urzadzenie(r.GetString(0), r.GetString(1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5)),
        P("z", zestawId));

    public Task<string> DodajUrzadzenieAsync(
        string nazwa, string? producent, string? model, string? numerSeryjny, string? zestawId) => ScalarAsync<string>(
        """
        INSERT INTO urzadzenia (nazwa, producent, model, numer_seryjny, zestaw_id)
        VALUES (@n, @p, @m, @s, @z)
        RETURNING id
        """,
        P("n", nazwa), P("p", producent), P("m", model), P("s", numerSeryjny), P("z", zestawId));

    public Task<int> ZapiszUrzadzenieAsync(
        string id, string nazwa, string? producent, string? model, string? numerSeryjny, string? zestawId) => ExecAsync(
        """
        UPDATE urzadzenia
        SET nazwa = @n, producent = @p, model = @m, numer_seryjny = @s, zestaw_id = @z
        WHERE id = @id
        """,
        P("id", id), P("n", nazwa), P("p", producent), P("m", model), P("s", numerSeryjny), P("z", zestawId));

    public Task<int> UsunUrzadzenieAsync(string id) => ExecAsync(
        "DELETE FROM urzadzenia WHERE id = @id", P("id", id));

    // ---------- definicje parametrów i opcje ----------

    public Task<List<DefinicjaParametru>> DefinicjeAsync() => QueryAsync(
        "SELECT id, nazwa, typ::text, jednostka FROM definicje_parametrow ORDER BY nazwa",
        r => new DefinicjaParametru(r.GetInt64(0), r.GetString(1), TypParametruExt.FromDb(r.GetString(2)), Str(r, 3)));

    public Task<int> DodajDefinicjeAsync(string nazwa, TypParametru typ, string? jednostka) => ExecAsync(
        "INSERT INTO definicje_parametrow (nazwa, typ, jednostka) VALUES (@n, @t::typ_parametru, @j)",
        P("n", nazwa), P("t", typ.ToDb()), P("j", typ == TypParametru.Liczba ? jednostka : null));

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
    public Task<List<WartoscRow>> WartosciAsync(string obiektId, bool urzadzenie)
    {
        var kolumna = urzadzenie ? "urzadzenie_id" : "zestaw_id";
        var sql = $"""
            SELECT d.id, d.nazwa, d.typ::text, d.jednostka,
                   w.w_tekst, w.w_liczba, w.w_bajty, w.w_bool, w.w_data, w.w_opcja_id
            FROM definicje_parametrow d
            LEFT JOIN wartosci_parametrow w ON w.parametr_id = d.id AND w.{kolumna} = @id
            ORDER BY d.nazwa
            """;

        return QueryAsync(sql, r => new WartoscRow(
            r.GetInt64(0), r.GetString(1), TypParametruExt.FromDb(r.GetString(2)), Str(r, 3),
            Str(r, 4), Val<decimal>(r, 5), Val<long>(r, 6), Val<bool>(r, 7), Val<DateOnly>(r, 8), Val<long>(r, 9)),
            P("id", obiektId));
    }

    /// <summary>Zapis w jednej transakcji: kasuje stare wartości obiektu i wstawia niepuste.</summary>
    public async Task ZapiszWartosciAsync(string obiektId, bool urzadzenie, IReadOnlyList<WartoscRow> wartosci)
    {
        var kolumna = urzadzenie ? "urzadzenie_id" : "zestaw_id";

        await using var conn = await Ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await using (var del = new NpgsqlCommand($"DELETE FROM wartosci_parametrow WHERE {kolumna} = @id", conn, tx))
        {
            del.Parameters.Add(P("id", obiektId));
            await del.ExecuteNonQueryAsync();
        }

        foreach (var w in wartosci.Where(x => x.MaWartosc))
        {
            await using var ins = new NpgsqlCommand($"""
                INSERT INTO wartosci_parametrow
                    ({kolumna}, parametr_id, w_tekst, w_liczba, w_bajty, w_bool, w_data, w_opcja_id)
                VALUES (@obj, @p, @t, @l, @b, @bo, @d, @o)
                """, conn, tx);

            ins.Parameters.AddRange(new[]
            {
                P("obj", obiektId), P("p", w.ParametrId), P("t", w.Tekst), P("l", w.Liczba),
                P("b", w.Bajty), P("bo", w.Bool), P("d", w.Data), P("o", w.OpcjaId)
            });
            await ins.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
    }
}