using EwidencjaHomeLab.Models;
using YBNpgsql;

namespace EwidencjaHomeLab.Data;

/// <summary>Urządzenie razem z wersją rekordu (kolumna version z Sql/003_extensions.sql).</summary>
public sealed record UrzadzenieZWersja(Urzadzenie Urzadzenie, long Wersja);
/// <summary>Wartość parametru razem z identyfikatorem urządzenia (zbiorczy odczyt dla eksportów).</summary>
public sealed record WartoscUrzadzenia(string UrzadzenieId, WartoscRow Wartosc);


// Metody wyłącznie dla warstwy rozszerzeń. Zwykła aplikacja nadal korzysta z istniejących metod.
public sealed partial class InwentarzRepository
{
    // <summary>
    /// Wartości parametrów WSZYSTKICH urządzeń jednym zapytaniem (bez N+1). Lista wielokrotnego wyboru ma po jednym wierszu na opcję;
    /// składanie ich w jedną wartość robi wywołujący (tak samo jak w WartosciAsync).
    /// </summary>
    public Task<List<WartoscUrzadzenia>> WartosciWszystkichUrzadzenAsync() => QueryAsync(
        """
        SELECT w.urzadzenie_id, d.id, d.nazwa, d.typ::text,
               w.w_tekst, w.w_liczba, w.w_bajty, w.w_bool, w.w_data, w.w_opcja_id, w.w_jednostka_id,
               d.rola, d.wielokrotny
        FROM wartosci_parametrow w
        JOIN definicje_parametrow d ON d.id = w.parametr_id
        WHERE w.urzadzenie_id IS NOT NULL
        ORDER BY w.urzadzenie_id, d.nazwa
        """,
        r => new WartoscUrzadzenia(
            r.GetString(0),
            new WartoscRow(
                r.GetInt64(1), r.GetString(2), TypParametruExt.FromDb(r.GetString(3)),
                Str(r, 4), Val<decimal>(r, 5), Val<long>(r, 6), Val<bool>(r, 7), Val<DateOnly>(r, 8),
                Val<long>(r, 9), Val<long>(r, 10))
            {
                Rola = Str(r, 11),
                Wielokrotny = r.GetBoolean(12)
            }));
    
    public Task<List<UrzadzenieZWersja>> UrzadzeniaZWersjaAsync() => QueryAsync(
        """
        SELECT u.id, u.nazwa, u.producent, u.model, u.numer_seryjny, u.zestaw_id, u.rodzaj_id, r.nazwa, u.version
        FROM urzadzenia u
        LEFT JOIN rodzaje_urzadzen r ON r.id = u.rodzaj_id
        ORDER BY u.utworzono, u.nazwa
        """,
        r => new UrzadzenieZWersja(
            new Urzadzenie(r.GetString(0), r.GetString(1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5), Val<long>(r, 6), Str(r, 7)),
            r.GetInt64(8)));

    /// <returns>Liczba zmienionych wierszy; 0 = konflikt wersji (ktoś zmienił rekord) lub brak rekordu.</returns>
    public Task<int> ZapiszUrzadzenieWarunkowoAsync(
        string id, long oczekiwanaWersja, string nazwa, string? producent, string? model,
        string? numerSeryjny, string? zestawId, long? rodzajId) => ExecAsync(
        """
        UPDATE urzadzenia
        SET nazwa = @n, producent = @p, model = @m, numer_seryjny = @s, zestaw_id = @z, rodzaj_id = @r
        WHERE id = @id AND version = @v
        """,
        P("id", id), P("v", oczekiwanaWersja), P("n", nazwa), P("p", producent), P("m", model),
        P("s", numerSeryjny), P("z", zestawId), P("r", rodzajId));

    /// <summary>Archiwizuje migawkę wiersza i usuwa go w jednej transakcji; false = konflikt wersji lub brak rekordu.</summary>
    public async Task<bool> ArchiwizujIUsunUrzadzenieAsync(string id, long oczekiwanaWersja, string rozszerzenieId, string? powod)
    {
        await using var conn = await Ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await using (var archiwum = new NpgsqlCommand(
                         """
                         INSERT INTO urzadzenia_archiwum (id, migawka, rozszerzenie_id, powod)
                         SELECT u.id, to_jsonb(u), @e, @pw FROM urzadzenia u WHERE u.id = @id AND u.version = @v
                         """, conn, tx))
        {
            archiwum.Parameters.AddRange(new[] { P("id", id), P("v", oczekiwanaWersja), P("e", rozszerzenieId), P("pw", powod) });

            if (await archiwum.ExecuteNonQueryAsync() != 1)
            {
                await tx.RollbackAsync();
                return false;
            }
        }

        await using (var usun = new NpgsqlCommand("DELETE FROM urzadzenia WHERE id = @id AND version = @v", conn, tx))
        {
            usun.Parameters.AddRange(new[] { P("id", id), P("v", oczekiwanaWersja) });

            if (await usun.ExecuteNonQueryAsync() != 1)
            {
                await tx.RollbackAsync();
                return false;
            }
        }

        await tx.CommitAsync();
        return true;
    }
    
    
    /// <summary>Zestaw razem z wersją rekordu (kolumna version z Sql/003_extensions.sql).</summary>
public sealed record ZestawZWersja(Zestaw Zestaw, long Wersja);

public Task<List<ZestawZWersja>> ZestawyZWersjaAsync() => QueryAsync(
    "SELECT id, nazwa, opis, version FROM zestawy ORDER BY utworzono, nazwa",
    r => new ZestawZWersja(new Zestaw(r.GetString(0), r.GetString(1), Str(r, 2)), r.GetInt64(3)));

/// <returns>Liczba zmienionych wierszy; 0 = konflikt wersji lub brak zestawu.</returns>
public Task<int> ZapiszZestawWarunkowoAsync(string id, long oczekiwanaWersja, string nazwa, string? opis) => ExecAsync(
    "UPDATE zestawy SET nazwa = @n, opis = @o WHERE id = @id AND version = @v",
    P("id", id), P("v", oczekiwanaWersja), P("n", nazwa), P("o", opis));

public async Task<long> LiczbaUrzadzenWZestawieAsync(string zestawId) =>
    await ScalarAsync<long>("SELECT count(*) FROM urzadzenia WHERE zestaw_id = @z", P("z", zestawId));

/// <summary>Archiwizuje migawkę zestawu i usuwa go w jednej transakcji; false = konflikt wersji lub brak zestawu.</summary>
public async Task<bool> ArchiwizujIUsunZestawAsync(string id, long oczekiwanaWersja, string rozszerzenieId, string? powod)
{
    await using var conn = await Ds.OpenConnectionAsync();
    await using var tx = await conn.BeginTransactionAsync();

    await using (var archiwum = new NpgsqlCommand(
                     """
                     INSERT INTO zestawy_archiwum (id, migawka, rozszerzenie_id, powod)
                     SELECT z.id, to_jsonb(z), @e, @pw FROM zestawy z WHERE z.id = @id AND z.version = @v
                     """, conn, tx))
    {
        archiwum.Parameters.AddRange(new[] { P("id", id), P("v", oczekiwanaWersja), P("e", rozszerzenieId), P("pw", powod) });
        if (await archiwum.ExecuteNonQueryAsync() != 1)
        {
            await tx.RollbackAsync();
            return false;
        }
    }

    await using (var usun = new NpgsqlCommand("DELETE FROM zestawy WHERE id = @id AND version = @v", conn, tx))
    {
        usun.Parameters.AddRange(new[] { P("id", id), P("v", oczekiwanaWersja) });
        if (await usun.ExecuteNonQueryAsync() != 1)
        {
            await tx.RollbackAsync();
            return false;
        }
    }

    await tx.CommitAsync();
    return true;
}

/// <summary>
/// Zmienia wartości WYBRANYCH parametrów obiektu w jednej transakcji: dla każdego usuwa dotychczasowe wiersze i wstawia nowe
/// (puste = wyczyszczenie). Pozostałych parametrów nie rusza, więc nie ma "zgubionej aktualizacji" jak przy zapisie całego edytora.
/// </summary>
public async Task UstawWartosciParametrowAsync(string obiektId, bool urzadzenie, IReadOnlyList<WartoscRow> wartosci)
{
    var kolumna = urzadzenie ? "urzadzenie_id" : "zestaw_id";

    await using var conn = await Ds.OpenConnectionAsync();
    await using var tx = await conn.BeginTransactionAsync();

    foreach (var w in wartosci)
    {
        await using (var del = new NpgsqlCommand($"DELETE FROM wartosci_parametrow WHERE {kolumna} = @id AND parametr_id = @p", conn, tx))
        {
            del.Parameters.AddRange(new[] { P("id", obiektId), P("p", w.ParametrId) });
            await del.ExecuteNonQueryAsync();
        }

        if (!w.MaWartosc) continue;

        IEnumerable<long?> opcje = w.Typ == TypParametru.Wybor
            ? w.WybraneOpcje.Select(id => (long?)id)
            : new long?[] { null };

        foreach (var opcjaId in opcje)
        {
            await using var ins = new NpgsqlCommand($"""
                INSERT INTO wartosci_parametrow
                    ({kolumna}, parametr_id, w_tekst, w_liczba, w_bajty, w_bool, w_data, w_opcja_id, w_jednostka_id)
                VALUES (@obj, @p, @t, @l, @b, @bo, @d, @o, @j)
                """, conn, tx);

            ins.Parameters.AddRange(new[]
            {
                P("obj", obiektId), P("p", w.ParametrId), P("t", w.Tekst), P("l", w.Liczba),
                P("b", w.Bajty), P("bo", w.Bool), P("d", w.Data), P("o", opcjaId), P("j", w.JednostkaId)
            });
            await ins.ExecuteNonQueryAsync();
        }
    }

    await tx.CommitAsync();
}
}