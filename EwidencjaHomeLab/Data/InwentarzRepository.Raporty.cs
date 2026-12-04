using EwidencjaHomeLab.Models;
using YBNpgsql;


namespace EwidencjaHomeLab.Data;

/// <summary>Operacje repozytorium obsługujące szkice raportów, historię zmian i wygenerowane PDF-y.</summary>
public sealed partial class InwentarzRepository
{
    /// <summary>Lista kolumn raportu używana we wspólnych zapytaniach odczytujących raporty.</summary>
    private const string KolumnyRaportu = """
                                          r.id, r.numer, r.obiekt_id, COALESCE(u.nazwa, z.nazwa), r.typ, r.stan, r.tytul, r.opis, r.wykonawca, r.uwagi,
                                          r.utworzono, r.wygenerowano, r.wygasa, (SELECT count(*) FROM zmiany m WHERE m.raport_id = r.id)
                                          """;

    private const string ZrodloRaportu = """
                                         FROM raporty r
                                         LEFT JOIN urzadzenia u ON u.id = r.obiekt_id
                                         LEFT JOIN zestawy z ON z.id = r.obiekt_id
                                         """;

    /// <summary>Mapuje bieżący wiersz zapytania raportowego na model <see cref="Raport"/>.</summary>
    /// <param name="r">Czytnik ustawiony na wierszu w układzie zgodnym z <see cref="KolumnyRaportu"/>.</param>
    /// <returns>Raport z datami przeliczonymi na czas lokalny.</returns>
    private static Raport MapRaport(NpgsqlDataReader r)
    {
        return new Raport(
            r.GetInt64(0), Str(r, 1), r.GetString(2), Str(r, 3), r.GetString(4), r.GetString(5), r.GetString(6),
            Str(r, 7), Str(r, 8), Str(r, 9),
            r.GetDateTime(10).ToLocalTime(),
            r.IsDBNull(11) ? null : r.GetDateTime(11).ToLocalTime(),
            r.IsDBNull(12) ? null : r.GetDateTime(12).ToLocalTime(),
            r.GetInt64(13));
    }

    // ---------- listy i odczyt ----------

    /// <summary>Pobiera wszystkie szkice oraz gotowe raporty, które nie wygasły.</summary>
    /// <returns>Raporty posortowane od najnowszego utworzenia lub wygenerowania.</returns>
    /// <example><code>List&lt;Raport&gt; raporty = await repo.RaportyAsync();</code></example>
    public Task<List<Raport>> RaportyAsync()
    {
        return QueryAsync(
            $"""
             SELECT {KolumnyRaportu}
             {ZrodloRaportu}
             WHERE r.stan = 'szkic' OR r.wygasa > now()
             ORDER BY COALESCE(r.wygenerowano, r.utworzono) DESC
             """,
            MapRaport);
    }

    /// <summary>Pobiera raport o podanym identyfikatorze, niezależnie od jego stanu.</summary>
    /// <param name="id">Identyfikator raportu.</param>
    /// <returns>Raport albo <see langword="null"/>, jeśli nie znaleziono takiego identyfikatora.</returns>
    public async Task<Raport?> RaportAsync(long id)
    {
        return (await QueryAsync(
            $"""
             SELECT {KolumnyRaportu}
             {ZrodloRaportu}
             WHERE r.id = @id
             """,
            MapRaport, P("id", id))).FirstOrDefault();
    }

    /// <summary>Pobiera historię zmian zapisaną w raporcie.</summary>
    /// <param name="raportId">Identyfikator raportu.</param>
    /// <returns>Zmiany w kolejności ich zarejestrowania.</returns>
    public Task<List<Zmiana>> ZmianyRaportuAsync(long raportId)
    {
        return QueryAsync(
            "SELECT pole, stara, nowa FROM zmiany WHERE raport_id = @r ORDER BY id",
            r => new Zmiana(r.GetString(0), Str(r, 1), Str(r, 2)),
            P("r", raportId));
    }

    /// <summary>Pobiera numer i PDF gotowego raportu, o ile raport nie wygasł.</summary>
    /// <param name="id">Identyfikator raportu.</param>
    /// <returns>Krotka z numerem i bajtami PDF albo <see langword="null"/>, gdy raport nie istnieje, nie jest gotowy lub wygasł.</returns>
    /// <example><code>var plik = await repo.PdfRaportuAsync(raportId);
    /// if (plik is { } pdf) File.WriteAllBytes("raport.pdf", pdf.Pdf);</code></example>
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
    /// Dopisuje zmiany do najnowszego istniejącego szkicu obiektu albo tworzy nowy szkic.
    /// Przy dopisywaniu typ szkicu zostaje podniesiony do wyższego z istniejącego i nowego typu.
    /// Wartość <c>Nowy</c> w wyniku informuje, że powstał nowy szkic wymagający decyzji użytkownika.
    /// </summary>
    /// <param name="obiektId">Identyfikator urządzenia lub zestawu, którego dotyczą zmiany.</param>
    /// <param name="typ">Typ raportu wymagany przez zgłoszone zmiany.</param>
    /// <param name="zmiany">Lista zmian do zapisania wraz ze szkicem.</param>
    /// <returns>Identyfikator szkicu oraz informacja, czy został właśnie utworzony.</returns>
    /// <example><code>var (id, nowy) = await repo.DodajZmianyDoSzkicuAsync(obiektId, typ, zmiany);</code></example>
    public async Task<(long Id, bool Nowy)> DodajZmianyDoSzkicuAsync(
        string obiektId, string typ, IReadOnlyList<Zmiana> zmiany)
    {
        await using var conn = await Ds.OpenConnectionAsync();
        await using var tx = await conn.BeginTransactionAsync();

        long id = 0;
        string? istniejacyTyp = null;

        await using (var szukaj = new NpgsqlCommand(
                         "SELECT id, typ FROM raporty WHERE stan = 'szkic' AND obiekt_id = @o ORDER BY id DESC LIMIT 1",
                         conn, tx))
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
            id = Convert.ToInt64(await ins.ExecuteScalarAsync()
                                 ?? throw new InvalidOperationException(
                                     "INSERT INTO raporty nie zwrócił identyfikatora."));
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

    /// <summary>Aktualizuje dane opisowe istniejącego szkicu; gotowe raporty nie są modyfikowane.</summary>
    /// <param name="id">Identyfikator szkicu.</param>
    /// <param name="typ">Typ raportu.</param>
    /// <param name="tytul">Tytuł raportu.</param>
    /// <param name="opis">Opcjonalny opis.</param>
    /// <param name="wykonawca">Opcjonalny wykonawca prac.</param>
    /// <param name="uwagi">Opcjonalne uwagi.</param>
    /// <returns>Liczba zaktualizowanych wierszy; zero, jeśli raport nie istnieje lub nie jest szkicem.</returns>
    public Task<int> ZapiszSzkicAsync(
        long id, string typ, string tytul, string? opis, string? wykonawca, string? uwagi)
    {
        return ExecAsync(
            """
            UPDATE raporty
            SET typ = @t, tytul = @tyt, opis = @o, wykonawca = @w, uwagi = @u
            WHERE id = @id AND stan = 'szkic'
            """,
            P("id", id), P("t", typ), P("tyt", tytul), P("o", opis), P("w", wykonawca), P("u", uwagi));
    }

    /// <summary>Odrzuca szkic raportu i usuwa jego listę zmian; zapisane dane obiektu pozostają bez zmian.</summary>
    /// <param name="id">Identyfikator szkicu do odrzucenia.</param>
    /// <returns>Liczba usuniętych wierszy.</returns>
    public Task<int> OdrzucSzkicAsync(long id)
    {
        return ExecAsync(
            "DELETE FROM raporty WHERE id = @id AND stan = 'szkic'", P("id", id));
    }

    /// <summary>Usuwa raport o podanym identyfikatorze.</summary>
    /// <param name="id">Identyfikator raportu.</param>
    /// <returns>Liczba usuniętych wierszy.</returns>
    public Task<int> UsunRaportAsync(long id)
    {
        return ExecAsync(
            "DELETE FROM raporty WHERE id = @id", P("id", id));
    }

    // ---------- generowanie ----------

    /// <summary>Rezerwuje numer raportu z prefiksem R; kolejne wywołanie dla tego szkicu zachowuje ten sam numer.</summary>
    /// <param name="id">Identyfikator szkicu, dla którego ma być zarezerwowany numer.</param>
    /// <returns>Zarezerwowany numer raportu.</returns>
    public Task<string> RezerwujNumerAsync(long id)
    {
        return ScalarAsync<string>(
            "UPDATE raporty SET numer = COALESCE(numer, generuj_id('R')) WHERE id = @id AND stan = 'szkic' RETURNING numer",
            P("id", id));
    }

    /// <summary>Zapisuje plik PDF, oznacza szkic jako gotowy i ustawia jego wygaśnięcie za 30 dni.</summary>
    /// <param name="id">Identyfikator szkicu do zakończenia.</param>
    /// <param name="pdf">Zawartość wygenerowanego dokumentu PDF.</param>
    /// <returns>Liczba zaktualizowanych wierszy; zero, jeżeli raport nie jest szkicem.</returns>
    public Task<int> ZakonczRaportAsync(long id, byte[] pdf)
    {
        return ExecAsync(
            """
            UPDATE raporty
            SET stan = 'gotowy', wygenerowano = now(), wygasa = now() + interval '30 days', pdf = @pdf
            WHERE id = @id AND stan = 'szkic'
            """,
            P("id", id), P("pdf", pdf));
    }

    /// <summary>Uruchamia bazową procedurę usuwającą wygasłe raporty.</summary>
    /// <returns>Liczba raportów usuniętych przez procedurę.</returns>
    public Task<int> UsunWygasleRaportyAsync()
    {
        return ScalarAsync<int>("SELECT usun_wygasle_raporty()");
    }

    /// <summary>Pobiera aktualną kartę urządzenia lub zestawu, aby dołączyć stan obiektu do raportu.</summary>
    /// <param name="obiektId">Identyfikator urządzenia lub zestawu.</param>
    /// <returns>Karta obiektu albo <see langword="null"/>, gdy obiekt został usunięty lub nie istnieje.</returns>
    /// <example><code>KartaDane? stan = await repo.KartaObiektuAsync(obiektId);</code></example>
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