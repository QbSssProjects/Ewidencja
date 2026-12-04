using EwidencjaHomeLab.Models;
using YBNpgsql;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Data;

public sealed partial class InwentarzRepository
{
    // ---------- urządzenia (z rodzajem; status to zwykły parametr) ----------

    public Task<List<Urzadzenie>> UrzadzeniaAsync(string? zestawId = null)
    {
        return QueryAsync(
            """
            SELECT u.id, u.nazwa, u.producent, u.model, u.numer_seryjny, u.zestaw_id, u.rodzaj_id, r.nazwa
            FROM urzadzenia u
            LEFT JOIN rodzaje_urzadzen r ON r.id = u.rodzaj_id
            WHERE (@z::text IS NULL OR u.zestaw_id = @z)
            ORDER BY u.utworzono, u.nazwa
            """,
            r => new Urzadzenie(
                r.GetString(0), r.GetString(1), Str(r, 2), Str(r, 3), Str(r, 4), Str(r, 5), Val<long>(r, 6), Str(r, 7)),
            P("z", zestawId));
    }

    public Task<string> DodajUrzadzenieAsync(
        string nazwa, string? producent, string? model, string? numerSeryjny, string? zestawId, long? rodzajId)
    {
        return ScalarAsync<string>(
            """
            INSERT INTO urzadzenia (nazwa, producent, model, numer_seryjny, zestaw_id, rodzaj_id)
            VALUES (@n, @p, @m, @s, @z, @r)
            RETURNING id
            """,
            P("n", nazwa), P("p", producent), P("m", model), P("s", numerSeryjny), P("z", zestawId), P("r", rodzajId));
    }

    public Task<int> ZapiszUrzadzenieAsync(
        string id, string nazwa, string? producent, string? model, string? numerSeryjny, string? zestawId,
        long? rodzajId)
    {
        return ExecAsync(
            """
            UPDATE urzadzenia
            SET nazwa = @n, producent = @p, model = @m, numer_seryjny = @s, zestaw_id = @z, rodzaj_id = @r
            WHERE id = @id
            """,
            P("id", id), P("n", nazwa), P("p", producent), P("m", model), P("s", numerSeryjny),
            P("z", zestawId), P("r", rodzajId));
    }

    // ---------- rodzaje urządzeń ----------

    public Task<List<RodzajUrzadzenia>> RodzajeAsync(bool zWbudowanymi = true)
    {
        return QueryAsync(
            """
            SELECT id, nazwa, wbudowany
            FROM rodzaje_urzadzen
            WHERE @w OR NOT wbudowany
            ORDER BY wbudowany DESC, nazwa
            """,
            r => new RodzajUrzadzenia(r.GetInt64(0), r.GetString(1), r.GetBoolean(2)),
            P("w", zWbudowanymi));
    }

    /// <summary>Id wbudowanego rodzaju "Zestawy" (jego parametry obowiązują w zestawach).</summary>
    public async Task<long?> RodzajZestawuIdAsync()
    {
        var wynik = await QueryAsync(
            "SELECT id FROM rodzaje_urzadzen WHERE wbudowany LIMIT 1",
            r => (long?)r.GetInt64(0));

        return wynik.FirstOrDefault();
    }

    public Task<long> DodajRodzajAsync(string nazwa)
    {
        return ScalarAsync<long>(
            "INSERT INTO rodzaje_urzadzen (nazwa) VALUES (@n) RETURNING id", P("n", nazwa));
    }

    public Task<int> ZmienRodzajAsync(long id, string nazwa)
    {
        return ExecAsync(
            "UPDATE rodzaje_urzadzen SET nazwa = @n WHERE id = @id", P("id", id), P("n", nazwa));
    }

    public Task<int> UsunRodzajAsync(long id)
    {
        return ExecAsync(
            "DELETE FROM rodzaje_urzadzen WHERE id = @id", P("id", id));
    }

    public async Task<HashSet<long>> ParametryRodzajuAsync(long rodzajId)
    {
        return (await QueryAsync(
            "SELECT parametr_id FROM rodzaje_parametry WHERE rodzaj_id = @r",
            r => r.GetInt64(0), P("r", rodzajId))).ToHashSet();
    }

    public async Task UstawParametryRodzajuAsync(long rodzajId, IReadOnlyList<long> parametry)
    {
        await using var conn = await Ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        await using (var del = new NpgsqlCommand("DELETE FROM rodzaje_parametry WHERE rodzaj_id = @r", conn, tx))
        {
            del.Parameters.Add(P("r", rodzajId));
            await del.ExecuteNonQueryAsync();
        }

        foreach (var p in parametry)
        {
            await using var ins = new NpgsqlCommand(
                "INSERT INTO rodzaje_parametry (rodzaj_id, parametr_id) VALUES (@r, @p)", conn, tx);
            ins.Parameters.AddRange(new[] { P("r", rodzajId), P("p", p) });
            await ins.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
    }

    // ---------- jednostki ----------

    public Task<List<Jednostka>> JednostkiAsync()
    {
        return QueryAsync(
            "SELECT id, symbol, nazwa, grupa, mnoznik FROM jednostki ORDER BY grupa NULLS LAST, mnoznik, symbol",
            r => new Jednostka(r.GetInt64(0), r.GetString(1), Str(r, 2), Str(r, 3), r.GetDecimal(4)));
    }

    public Task<int> DodajJednostkeAsync(string symbol, string? nazwa, string? grupa, decimal mnoznik)
    {
        return ExecAsync(
            "INSERT INTO jednostki (symbol, nazwa, grupa, mnoznik) VALUES (@s, @n, @g, @m)",
            P("s", symbol), P("n", nazwa), P("g", grupa), P("m", mnoznik));
    }

    public Task<int> UsunJednostkeAsync(long id)
    {
        return ExecAsync(
            "DELETE FROM jednostki WHERE id = @id", P("id", id));
    }

    public Task<List<JednostkaParametru>> JednostkiParametrowAsync()
    {
        return QueryAsync(
            """
            SELECT pj.parametr_id, j.id, j.symbol, j.mnoznik, pj.domyslna
            FROM parametry_jednostki pj
            JOIN jednostki j ON j.id = pj.jednostka_id
            ORDER BY pj.domyslna DESC, j.mnoznik, j.symbol
            """,
            r => new JednostkaParametru(r.GetInt64(0), r.GetInt64(1), r.GetString(2), r.GetDecimal(3),
                r.GetBoolean(4)));
    }

    /// <summary>Pierwsza dodana jednostka parametru staje się domyślną.</summary>
    public Task<int> DodajJednostkeParametruAsync(long parametrId, long jednostkaId)
    {
        return ExecAsync(
            """
            INSERT INTO parametry_jednostki (parametr_id, jednostka_id, domyslna)
            VALUES (@p, @j, NOT EXISTS (SELECT 1 FROM parametry_jednostki WHERE parametr_id = @p))
            ON CONFLICT DO NOTHING
            """,
            P("p", parametrId), P("j", jednostkaId));
    }

    public async Task UsunJednostkeParametruAsync(long parametrId, long jednostkaId)
    {
        await ExecAsync(
            "DELETE FROM parametry_jednostki WHERE parametr_id = @p AND jednostka_id = @j",
            P("p", parametrId), P("j", jednostkaId));

        // jeśli usunięto domyślną, awansuj jedną z pozostałych
        await ExecAsync(
            """
            UPDATE parametry_jednostki SET domyslna = true
            WHERE parametr_id = @p
              AND jednostka_id = (SELECT min(jednostka_id) FROM parametry_jednostki WHERE parametr_id = @p)
              AND NOT EXISTS (SELECT 1 FROM parametry_jednostki WHERE parametr_id = @p AND domyslna)
            """,
            P("p", parametrId));
    }

    public Task<int> UstawDomyslnaJednostkeAsync(long parametrId, long jednostkaId)
    {
        return ExecAsync(
            """
            UPDATE parametry_jednostki SET domyslna = false WHERE parametr_id = @p AND domyslna;
            UPDATE parametry_jednostki SET domyslna = true  WHERE parametr_id = @p AND jednostka_id = @j;
            """,
            P("p", parametrId), P("j", jednostkaId));
    }

    // ---------- definicje parametrów ----------

    public Task<List<DefinicjaParametru>> DefinicjeAsync()
    {
        return QueryAsync(
            """
            SELECT d.id, d.nazwa, d.typ::text,
                   (SELECT j.symbol FROM parametry_jednostki pj
                      JOIN jednostki j ON j.id = pj.jednostka_id
                     WHERE pj.parametr_id = d.id AND pj.domyslna),
                   d.rola, d.wielokrotny
            FROM definicje_parametrow d
            ORDER BY d.nazwa
            """,
            r => new DefinicjaParametru(r.GetInt64(0), r.GetString(1), TypParametruExt.FromDb(r.GetString(2)),
                Str(r, 3))
            {
                Rola = Str(r, 4),
                Wielokrotny = r.GetBoolean(5)
            });
    }

    /// <summary>wielokrotny ma sens tylko dla list rozwijanych (typ "wybor").</summary>
    public Task<int> DodajDefinicjeAsync(string nazwa, TypParametru typ, bool wielokrotny = false)
    {
        return ExecAsync(
            "INSERT INTO definicje_parametrow (nazwa, typ, wielokrotny) VALUES (@n, @t::typ_parametru, @w)",
            P("n", nazwa), P("t", typ.ToDb()), P("w", typ == TypParametru.Wybor && wielokrotny));
    }

    /// <summary>
    /// Przełącza multi-choice listy. Zwraca 0, gdy się nie da: parametr jest wbudowany (Status),
    /// nie jest listą albo przełączenie na wybór pojedynczy zablokowały obiekty z kilkoma zaznaczonymi opcjami.
    /// </summary>
    public Task<int> ZmienWielokrotnyAsync(long id, bool wielokrotny)
    {
        return ExecAsync(
            """
            UPDATE definicje_parametrow
            SET wielokrotny = @w
            WHERE id = @id AND typ = 'wybor' AND rola IS NULL
              AND (@w OR NOT EXISTS (
                    SELECT 1 FROM wartosci_parametrow v
                    WHERE v.parametr_id = @id
                    GROUP BY COALESCE(v.urzadzenie_id, v.zestaw_id)
                    HAVING count(*) > 1))
            """,
            P("id", id), P("w", wielokrotny));
    }

    // ---------- wartości parametrów ----------

    /// <summary>
    /// Parametry do wypełnienia: wszystkie, gdy rodzaj jest nieznany (zestawy bez rodzaju, urządzenie bez rodzaju);
    /// inaczej te przypisane do rodzaju, każdy już wypełniony i zawsze parametr z rolą (Status), na górze listy.
    /// </summary>
    public async Task<List<WartoscRow>> WartosciAsync(string obiektId, bool urzadzenie, long? rodzajId = null)
    {
        var kolumna = urzadzenie ? "urzadzenie_id" : "zestaw_id";
        var sql = $"""
                   SELECT d.id, d.nazwa, d.typ::text,
                          w.w_tekst, w.w_liczba, w.w_bajty, w.w_bool, w.w_data, w.w_opcja_id, w.w_jednostka_id,
                          d.rola, d.wielokrotny
                   FROM definicje_parametrow d
                   LEFT JOIN wartosci_parametrow w ON w.parametr_id = d.id AND w.{kolumna} = @id
                   WHERE @rodzaj::bigint IS NULL
                      OR w.id IS NOT NULL
                      OR d.rola IS NOT NULL
                      OR EXISTS (SELECT 1 FROM rodzaje_parametry rp WHERE rp.rodzaj_id = @rodzaj AND rp.parametr_id = d.id)
                   ORDER BY (d.rola IS NULL), d.nazwa, w.w_opcja_id
                   """;

        var wiersze = await QueryAsync(sql, r => new WartoscRow(
                r.GetInt64(0), r.GetString(1), TypParametruExt.FromDb(r.GetString(2)),
                Str(r, 3), Val<decimal>(r, 4), Val<long>(r, 5), Val<bool>(r, 6), Val<DateOnly>(r, 7),
                Val<long>(r, 8), Val<long>(r, 9))
            {
                Rola = Str(r, 10),
                Wielokrotny = r.GetBoolean(11)
            },
            P("id", obiektId), P("rodzaj", rodzajId));

        // Lista wielokrotnego wyboru ma w bazie jeden wiersz na zaznaczoną opcję;
        // dla aplikacji składamy je z powrotem w jeden wiersz na parametr.
        return wiersze
            .GroupBy(w => w.ParametrId)
            .Select(g =>
            {
                var pierwszy = g.First();
                if (pierwszy.Typ != TypParametru.Wybor) return pierwszy;

                var opcje = g.Where(w => w.OpcjaId.HasValue).Select(w => w.OpcjaId!.Value).Distinct().ToList();
                return pierwszy with { OpcjeIds = opcje, OpcjaId = opcje.Count > 0 ? opcje[0] : null };
            })
            .ToList();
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
            // lista: po jednym wierszu na każdą zaznaczoną opcję; pozostałe typy: jeden wiersz
            var opcje = w.Typ == TypParametru.Wybor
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

    // ---------- dane do kart PDF ----------

    private static PoleKarty Pole(string etykieta, string? wartosc)
    {
        return new PoleKarty(etykieta, string.IsNullOrWhiteSpace(wartosc) ? "—" : wartosc);
    }

    private async Task<List<PoleKarty>> ParametryKartyAsync(string id, bool urzadzenie, long? rodzajId)
    {
        var wiersze = await WartosciAsync(id, urzadzenie, rodzajId);
        var opcje = await OpcjeAsync();
        var jednostki = await JednostkiParametrowAsync();

        return wiersze.Select(w => new PoleKarty(w.Nazwa, Formatowanie.Wartosc(w, opcje, jednostki))).ToList();
    }

    public async Task<KartaDane> KartaUrzadzeniaAsync(string id)
    {
        var wiersze = await QueryAsync(
            """
            SELECT u.nazwa, u.producent, u.model, u.numer_seryjny, z.id, z.nazwa, u.rodzaj_id, r.nazwa, u.utworzono
            FROM urzadzenia u
            LEFT JOIN zestawy z ON z.id = u.zestaw_id
            LEFT JOIN rodzaje_urzadzen r ON r.id = u.rodzaj_id
            WHERE u.id = @id
            """,
            r => new
            {
                Nazwa = r.GetString(0),
                Producent = Str(r, 1),
                Model = Str(r, 2),
                Sn = Str(r, 3),
                ZestawId = Str(r, 4),
                ZestawNazwa = Str(r, 5),
                RodzajId = Val<long>(r, 6),
                Rodzaj = Str(r, 7),
                Utworzono = r.GetDateTime(8)
            },
            P("id", id));

        var u = wiersze.FirstOrDefault()
                ?? throw new InvalidOperationException(Loc.T("err_device_not_found", id));

        var zestaw = u.ZestawId is null ? null : $"{u.ZestawId}  {u.ZestawNazwa}";

        return new KartaDane(
            id,
            u.Nazwa,
            u.Rodzaj is null ? Loc.T("kind_device") : Loc.T("kind_device_of", u.Rodzaj),
            new[]
            {
                Pole(Loc.T("lbl_name"), u.Nazwa),
                Pole(Loc.T("lbl_kind"), u.Rodzaj),
                Pole(Loc.T("lbl_vendor"), u.Producent),
                Pole(Loc.T("lbl_model"), u.Model),
                Pole(Loc.T("lbl_serial"), u.Sn),
                Pole(Loc.T("lbl_set"), zestaw),
                Pole(Loc.T("lbl_added"), u.Utworzono.ToLocalTime().ToString("dd.MM.yyyy HH:mm"))
            },
            await ParametryKartyAsync(id, true, u.RodzajId),
            Array.Empty<Urzadzenie>());
    }

    public async Task<KartaDane> KartaZestawuAsync(string id, bool szczegoly = false)
    {
        var wiersze = await QueryAsync(
            "SELECT nazwa, opis, utworzono FROM zestawy WHERE id = @id",
            r => new { Nazwa = r.GetString(0), Opis = Str(r, 1), Utworzono = r.GetDateTime(2) },
            P("id", id));

        var z = wiersze.FirstOrDefault()
                ?? throw new InvalidOperationException(Loc.T("err_set_not_found", id));

        var czlonkowie = await UrzadzeniaAsync(id);

        var komponenty = new List<KartaDane>();
        if (szczegoly)
            foreach (var u in czlonkowie)
                komponenty.Add(await KartaUrzadzeniaAsync(u.Id));

        return new KartaDane(
            id,
            z.Nazwa,
            Loc.T("kind_set"),
            new[]
            {
                Pole(Loc.T("lbl_name"), z.Nazwa),
                Pole(Loc.T("lbl_desc"), z.Opis),
                Pole(Loc.T("lbl_added"), z.Utworzono.ToLocalTime().ToString("dd.MM.yyyy HH:mm"))
            },
            await ParametryKartyAsync(id, false, await RodzajZestawuIdAsync()),
            czlonkowie)
        {
            Komponenty = komponenty
        };
    }
}