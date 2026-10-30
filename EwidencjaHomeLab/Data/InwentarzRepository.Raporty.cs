using EwidencjaHomeLab.Models;
using YBNpgsql;


namespace EwidencjaHomeLab.Data;

public sealed partial class InwentarzRepository
{
    private const string KolumnyRaportu = """
        r.id, r.numer, r.obiekt_id, COALESCE(u.nazwa, z.nazwa), r.typ, r.stan, r.tytul, r.opis, r.wykonawca, r.uwagi,
        r.utworzono, r.wygenerowano, r.wygasa, (SELECT count(*) FROM zmiany m WHERE m.raport_id = r.id)
        """;

    private const string ZrodloRaportu = """
        FROM raporty r
        LEFT JOIN urzadzenia u ON u.id = r.obiekt_id
        LEFT JOIN zestawy z ON z.id = r.obiekt_id
        """;

    private static Raport MapRaport(NpgsqlDataReader r) => new(
        r.GetInt64(0), Str(r, 1), r.GetString(2), Str(r, 3), r.GetString(4), r.GetString(5), r.GetString(6),
        Str(r, 7), Str(r, 8), Str(r, 9),
        r.GetDateTime(10).ToLocalTime(),
        r.IsDBNull(11) ? null : r.GetDateTime(11).ToLocalTime(),
        r.IsDBNull(12) ? null : r.GetDateTime(12).ToLocalTime(),
        r.GetInt64(13));

    // ---------- listy i odczyt ----------

    /// <summary>Szkice oraz wygenerowane raporty, które jeszcze nie wygasły.</summary>
    public Task<List<Raport>> RaportyAsync() => QueryAsync(
        $"""
        SELECT {KolumnyRaportu}
        {ZrodloRaportu}
        WHERE r.stan = 'szkic' OR r.wygasa > now()
        ORDER BY COALESCE(r.wygenerowano, r.utworzono) DESC
        """,
        MapRaport);

    public async Task<Raport?> RaportAsync(long id) =>
        (await QueryAsync(
            $"""
            SELECT {KolumnyRaportu}
            {ZrodloRaportu}
            WHERE r.id = @id
            """,
            MapRaport, P("id", id))).FirstOrDefault();

    public Task<List<Zmiana>> ZmianyRaportuAsync(long raportId) => QueryAsync(
        "SELECT pole, stara, nowa FROM zmiany WHERE raport_id = @r ORDER BY id",
        r => new Zmiana(r.GetString(0), Str(r, 1), Str(r, 2)),
        P("r", raportId));

    /// <summary>Numer i PDF gotowego raportu, o ile nie wygasł.</summary>
    public async Task<(string Numer, byte[] Pdf)?> PdfRaportuAsync(long id)
    {
        var wynik = await QueryAsync(
            "SELECT numer, pdf FROM raporty WHERE id = @id AND stan = 'gotowy' AND wygasa > now()",
            r => (Numer: r.GetString(0), Pdf: r.GetFieldValue<byte[]>(1)),
            P("id", id));

        return wynik.Count == 0 ? null : wynik[0];
    }

    // ---------- szkice i zmiany ----------

    /// <summary>
    /// Dopisuje zmiany do przełożonego szkicu tego obiektu albo zakłada nowy szkic.
    /// Nowy = true oznacza, że użytkownik powinien zdecydować, co z raportem.
    /// </summary>
    public async Task<(long Id, bool Nowy)> DodajZmianyDoSzkicuAsync(
        string obiektId, string typ, IReadOnlyList<Zmiana> zmiany)
    {
        await using var conn = await Ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long id = 0;
        string? istniejacyTyp = null;

        await using (var szukaj = new NpgsqlCommand(
            "SELECT id, typ FROM raporty WHERE stan = 'szkic' AND obiekt_id = @o ORDER BY id DESC LIMIT 1", conn, tx))
        {
            szukaj.Parameters.Add(P("o", obiektId));
            await using var r = await szukaj.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                id = r.GetInt64(0);
                istniejacyTyp = r.GetString(1);
            }
        }

        var nowy = istniejacyTyp is null;

        if (nowy)
        {
            await using var ins = new NpgsqlCommand(
                "INSERT INTO raporty (obiekt_id, typ) VALUES (@o, @t) RETURNING id", conn, tx);
            ins.Parameters.AddRange(new[] { P("o", obiektId), P("t", typ) });
            id = (long)(await ins.ExecuteScalarAsync())!;
        }
        else
        {
            await using var upd = new NpgsqlCommand("UPDATE raporty SET typ = @t WHERE id = @id", conn, tx);
            upd.Parameters.AddRange(new[] { P("id", id), P("t", TypyRaportu.Wyzszy(istniejacyTyp!, typ)) });
            await upd.ExecuteNonQueryAsync();
        }

        foreach (var z in zmiany)
        {
            await using var cmd = new NpgsqlCommand(
                "INSERT INTO zmiany (raport_id, pole, stara, nowa) VALUES (@r, @p, @s, @n)", conn, tx);
            cmd.Parameters.AddRange(new[] { P("r", id), P("p", z.Pole), P("s", z.Stara), P("n", z.Nowa) });
            await cmd.ExecuteNonQueryAsync();
        }

        await tx.CommitAsync();
        return (id, nowy);
    }

    public Task<int> ZapiszSzkicAsync(
        long id, string typ, string tytul, string? opis, string? wykonawca, string? uwagi) => ExecAsync(
        """
        UPDATE raporty
        SET typ = @t, tytul = @tyt, opis = @o, wykonawca = @w, uwagi = @u
        WHERE id = @id AND stan = 'szkic'
        """,
        P("id", id), P("t", typ), P("tyt", tytul), P("o", opis), P("w", wykonawca), P("u", uwagi));

    /// <summary>Odrzucenie raportu kasuje szkic i jego listę zmian; same zmiany w danych zostają.</summary>
    public Task<int> OdrzucSzkicAsync(long id) => ExecAsync(
        "DELETE FROM raporty WHERE id = @id AND stan = 'szkic'", P("id", id));

    public Task<int> UsunRaportAsync(long id) => ExecAsync(
        "DELETE FROM raporty WHERE id = @id", P("id", id));

    // ---------- generowanie ----------

    /// <summary>Nadaje numer R/... (ten sam generator co U i Z); ponowne wywołanie zwraca ten sam numer.</summary>
    public Task<string> RezerwujNumerAsync(long id) => ScalarAsync<string>(
        "UPDATE raporty SET numer = COALESCE(numer, generuj_id('R')) WHERE id = @id AND stan = 'szkic' RETURNING numer",
        P("id", id));

    /// <summary>Zapisuje PDF w bazie i ustawia termin wygaśnięcia na 30 dni od teraz.</summary>
    public Task<int> ZakonczRaportAsync(long id, byte[] pdf) => ExecAsync(
        """
        UPDATE raporty
        SET stan = 'gotowy', wygenerowano = now(), wygasa = now() + interval '30 days', pdf = @pdf
        WHERE id = @id AND stan = 'szkic'
        """,
        P("id", id), P("pdf", pdf));

    public Task<int> UsunWygasleRaportyAsync() => ScalarAsync<int>("SELECT usun_wygasle_raporty()");

    /// <summary>Aktualny stan obiektu do raportu; null, gdy obiekt został usunięty.</summary>
    public async Task<KartaDane?> KartaObiektuAsync(string obiektId)
    {
        var istnieje = await ScalarAsync<bool>(
            "SELECT EXISTS (SELECT 1 FROM urzadzenia WHERE id = @id) OR EXISTS (SELECT 1 FROM zestawy WHERE id = @id)",
            P("id", obiektId));

        if (!istnieje) return null;

        return obiektId.StartsWith("U/")
            ? await KartaUrzadzeniaAsync(obiektId)
            : await KartaZestawuAsync(obiektId);
    }
}