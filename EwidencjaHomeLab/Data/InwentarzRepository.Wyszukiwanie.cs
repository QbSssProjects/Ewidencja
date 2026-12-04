using System.Globalization;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Models;
using YBNpgsql;


namespace EwidencjaHomeLab.Data;

/// <summary>Operacje repozytorium wyszukiwania szybkiego, zaawansowanego i zapisanego.</summary>
public sealed partial class InwentarzRepository
{
    /// <summary>Jednostki pojemności rozpoznawane przez wyszukiwanie zaawansowane.</summary>
    private static readonly string[] Jednostki = { "B", "KB", "MB", "GB", "TB" };

    /// <summary>Buduje wzorzec wyszukiwania LIKE i ucieka znaki będące symbolami wieloznacznymi.</summary>
    /// <param name="s">Tekst użytkownika traktowany dosłownie.</param>
    /// <returns>Wzorzec dopasowania zawierający tekst otoczony znakami procentu.</returns>
    private static string Like(string s)
    {
        return "%" + s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
    }

    /// <summary>Mapuje bieżący wiersz wyniku wyszukiwania na model <see cref="WynikWyszukiwania"/>.</summary>
    /// <param name="r">Czytnik ustawiony na wierszu w układzie: ID, typ, nazwa, dopasowanie.</param>
    /// <returns>Zmapowany wynik wyszukiwania.</returns>
    private static WynikWyszukiwania MapWynik(NpgsqlDataReader r)
    {
        return new WynikWyszukiwania(r.GetString(0), r.GetString(1), r.GetString(2), Str(r, 3),
            r.FieldCount > 4 ? r.GetInt32(4) : 2);
    }

    /// <summary>Wykonuje zapytanie z obsługą anulowania i mapuje jego wiersze do listy.</summary>
    /// <typeparam name="T">Typ elementów wyniku.</typeparam>
    /// <param name="sql">Treść zapytania SQL.</param>
    /// <param name="map">Funkcja mapująca wiersz wyniku.</param>
    /// <param name="ps">Parametry zapytania.</param>
    /// <param name="ct">Token anulowania przekazywany do operacji bazy.</param>
    /// <returns>Lista zmapowanych wierszy.</returns>
    private async Task<List<T>> QueryCtAsync<T>(
        string sql, Func<NpgsqlDataReader, T> map, IEnumerable<NpgsqlParameter> ps, CancellationToken ct)
    {
        await using var cmd = Ds.CreateCommand(sql);
        foreach (var p in ps) cmd.Parameters.Add(p);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }

    // ---------- szybkie wyszukiwanie (jedno pole tekstowe) ----------

    /// <summary>
    /// Wykonuje szybkie wyszukiwanie urządzeń i zestawów po identyfikatorze, nazwie, danych
    /// podstawowych oraz wyświetlanych wartościach parametrów. Wyniki są sortowane według trafności
    /// i nazwy, a liczba zwracanych pozycji jest ograniczona do 50. Opisy dopasowań (@l_*) są
    /// przekazywane jako parametry, żeby były w języku interfejsu.
    /// </summary>
    /// <param name="tekst">Fraza wyszukiwania; białe znaki na początku i końcu są usuwane.</param>
    /// <param name="ct">Token anulowania wyszukiwania.</param>
    /// <returns>Wyniki dopasowane do frazy.</returns>
    /// <example><code>var wyniki = await repo.SzukajSzybkoAsync("serwer", cancellationToken);</code></example>
    public Task<List<WynikWyszukiwania>> SzukajSzybkoAsync(string tekst, CancellationToken ct)
    {
        tekst = tekst.Trim();

        const string sql = """
                           (SELECT u.id, 'U'::text AS typ, u.nazwa,
                                   COALESCE(
                                       CASE WHEN u.id ILIKE @qid OR u.id ILIKE @q THEN @l_id END,
                                       CASE WHEN u.nazwa ILIKE @q THEN @l_name END,
                                       CASE WHEN u.numer_seryjny ILIKE @q THEN @l_sn || u.numer_seryjny END,
                                       CASE WHEN u.producent ILIKE @q THEN @l_vendor || u.producent END,
                                       CASE WHEN u.model ILIKE @q THEN @l_model || u.model END,
                                       (SELECT p.parametr || ' = ' || p.wartosc FROM v_parametry p
                                         WHERE p.obiekt_id = u.id AND p.wartosc ILIKE @q LIMIT 1)
                                   ) AS dopasowanie,
                                   CASE WHEN lower(u.id) = lower(@raw)
                                          OR lower(coalesce(u.numer_seryjny, '')) = lower(@raw) THEN 0
                                        WHEN u.nazwa ILIKE @q THEN 1
                                        ELSE 2 END AS ranga
                            FROM urzadzenia u
                            WHERE u.id ILIKE @qid OR u.id ILIKE @q OR u.nazwa ILIKE @q
                               OR u.numer_seryjny ILIKE @q OR u.producent ILIKE @q OR u.model ILIKE @q
                               OR EXISTS (SELECT 1 FROM v_parametry p
                                           WHERE p.obiekt_id = u.id AND p.wartosc ILIKE @q))
                           UNION ALL
                           (SELECT z.id, 'Z'::text, z.nazwa,
                                   COALESCE(
                                       CASE WHEN z.id ILIKE @qid OR z.id ILIKE @q THEN @l_id END,
                                       CASE WHEN z.nazwa ILIKE @q THEN @l_name END,
                                       CASE WHEN z.opis ILIKE @q THEN @l_desc END,
                                       (SELECT p.parametr || ' = ' || p.wartosc FROM v_parametry p
                                         WHERE p.obiekt_id = z.id AND p.wartosc ILIKE @q LIMIT 1)
                                   ),
                                   CASE WHEN lower(z.id) = lower(@raw) THEN 0
                                        WHEN z.nazwa ILIKE @q THEN 1
                                        ELSE 2 END
                            FROM zestawy z
                            WHERE z.id ILIKE @qid OR z.id ILIKE @q OR z.nazwa ILIKE @q OR z.opis ILIKE @q
                               OR EXISTS (SELECT 1 FROM v_parametry p
                                           WHERE p.obiekt_id = z.id AND p.wartosc ILIKE @q))
                           ORDER BY ranga, nazwa
                           LIMIT 50
                           """;

        var ps = new[]
        {
            P("q", Like(tekst)),
            P("qid", Like(tekst.Replace('.', '/'))), // "26.10.2026" trafia w ID "U/1/26/10/2026"
            P("raw", tekst),
            P("l_id", Loc.T("match_id")),
            P("l_name", Loc.T("match_name")),
            P("l_sn", Loc.T("match_sn")),
            P("l_vendor", Loc.T("match_vendor")),
            P("l_model", Loc.T("match_model")),
            P("l_desc", Loc.T("match_desc"))
        };

        return QueryCtAsync(sql, MapWynik, ps, ct);
    }

    // ---------- wyszukiwanie zaawansowane ----------

    /// <summary>
    /// Wykonuje wyszukiwanie na podstawie definicji kryteriów. Zakres określa, czy przeszukiwane
    /// są urządzenia, zestawy, czy oba typy; warunki są łączone zgodnie z ustawieniem definicji.
    /// </summary>
    /// <param name="def">Zakres, sposób łączenia oraz kryteria wyszukiwania.</param>
    /// <param name="ct">Token anulowania wyszukiwania.</param>
    /// <returns>Wyniki uporządkowane według nazwy i identyfikatora; maksymalnie 500 pozycji.</returns>
    /// <example><code>var wyniki = await repo.SzukajAsync(definicja, cancellationToken);</code></example>
    public Task<List<WynikWyszukiwania>> SzukajAsync(DefinicjaWyszukiwania def, CancellationToken ct)
    {
        var ps = new List<NpgsqlParameter>();
        var czesci = new List<string>();


        if (def.Zakres is ZakresWyszukiwania.Wszystko or ZakresWyszukiwania.Urzadzenia)
            czesci.Add(Zapytanie(def, "urzadzenia", "u", "urzadzenie_id", ps));
        if (def.Zakres is ZakresWyszukiwania.Wszystko or ZakresWyszukiwania.Zestawy)
            czesci.Add(Zapytanie(def, "zestawy", "z", "zestaw_id", ps));

        // zakres „tylko rozszerzenia”: rdzeń niczego nie szuka, wyniki dokłada ViewModel
        if (czesci.Count == 0) return Task.FromResult(new List<WynikWyszukiwania>());

        if (def.Zakres != ZakresWyszukiwania.Zestawy)
            czesci.Add(Zapytanie(def, "urzadzenia", "u", "urzadzenie_id", ps));
        if (def.Zakres != ZakresWyszukiwania.Urzadzenia)
            czesci.Add(Zapytanie(def, "zestawy", "z", "zestaw_id", ps));

        var sql = string.Join(" UNION ALL ", czesci) + " ORDER BY nazwa, id LIMIT 500";
        return QueryCtAsync(sql, MapWynik, ps, ct);
    }

    /// <summary>Buduje zapytanie dla jednej tabeli obiektów na podstawie kryteriów definicji.</summary>
    /// <param name="def">Definicja wyszukiwania z kryteriami.</param>
    /// <param name="tabela">Tabela obiektów: urządzenia albo zestawy.</param>
    /// <param name="a">Alias tabeli w generowanym SQL.</param>
    /// <param name="kolumnaWartosci">Kolumna łącząca wartości parametrów z obiektem.</param>
    /// <param name="ps">Lista parametrów SQL, do której dodawane są wartości kryteriów.</param>
    /// <returns>Fragment SELECT z warunkami dopasowania.</returns>
    private static string Zapytanie(
        DefinicjaWyszukiwania def, string tabela, string a, string kolumnaWartosci, List<NpgsqlParameter> ps)
    {
        var typ = tabela == "urzadzenia" ? "U" : "Z";
        var warunki = def.Kryteria.Select(k => Warunek(k, a, tabela, kolumnaWartosci, ps)).ToList();
        var spoj = def.Wszystkie ? " AND " : " OR ";
        var where = warunki.Count == 0 ? "TRUE" : string.Join(spoj, warunki.Select(w => $"({w})"));

        return
            $"(SELECT {a}.id, '{typ}'::text AS typ, {a}.nazwa, NULL::text AS dopasowanie FROM {tabela} {a} WHERE {where})";
    }

    /// <summary>
    /// Buduje fragment WHERE dla jednego kryterium. Nazwy kolumn i operatory wybierane są z
    /// zamkniętego zestawu obsługiwanych wartości, a dane kryterium przekazywane są jako parametry SQL.
    /// Obsługuje pola tekstowe oraz typowane wartości parametrów (tekst, liczba, pojemność,
    /// opcja, wartość logiczna i data).
    /// </summary>
    /// <param name="k">Kryterium, które należy zamienić na warunek.</param>
    /// <param name="a">Alias tabeli głównego obiektu.</param>
    /// <param name="tabela">Nazwa tabeli obiektu, dla którego budowany jest warunek.</param>
    /// <param name="kolWart">Kolumna wiążąca wiersz parametru z obiektem.</param>
    /// <param name="ps">Lista parametrów SQL, uzupełniana o wartości kryterium.</param>
    /// <returns>Warunek SQL; <c>FALSE</c>, jeśli kryterium nie może być zastosowane do obiektu.</returns>
    private static string Warunek(Kryterium k, string a, string tabela, string kolWart, List<NpgsqlParameter> ps)
    {
        string Param(object wartosc)
        {
            var nazwa = "p" + ps.Count;
            ps.Add(P(nazwa, wartosc));
            return "@" + nazwa;
        }

        // --- pola zwykłe (ID, nazwa, producent, model, S/N, opis) ---
        if (k.Pole != PoleWyszukiwania.Parametr)
        {
            var kolumna = Kolumna(k.Pole, tabela);
            if (kolumna is null) return "FALSE"; // pole nie istnieje dla tego typu obiektu

            var wartosc = k.Pole == PoleWyszukiwania.Id ? k.Wartosc.Replace('.', '/') : k.Wartosc;
            return k.Operator == OperatorWyszukiwania.Rowna
                ? $"lower({a}.{kolumna}) = lower({Param(wartosc)})"
                : $"{a}.{kolumna} ILIKE {Param(Like(wartosc))}";
        }

        // --- parametry (typowane) ---
        if (k.ParametrId is not { } pid) return "FALSE";

        string cond;
        switch (k.ParametrTyp)
        {
            case TypParametru.Tekst:
                cond = k.Operator == OperatorWyszukiwania.Rowna
                    ? $"lower(w.w_tekst) = lower({Param(k.Wartosc)})"
                    : $"w.w_tekst ILIKE {Param(Like(k.Wartosc))}";
                break;

            case TypParametru.Liczba:
                if (!decimal.TryParse(k.Wartosc, NumberStyles.Any, CultureInfo.InvariantCulture, out var liczba))
                    return "FALSE";
                // wartość kryterium jest w jednostce domyślnej parametru; porównujemy w jednostce bazowej grupy
                cond = $"w.w_liczba * COALESCE(ju.mnoznik, 1) {Op(k.Operator)} {Param(liczba)} * COALESCE(" +
                       "(SELECT jd.mnoznik FROM parametry_jednostki pd JOIN jednostki jd ON jd.id = pd.jednostka_id " +
                       $"WHERE pd.parametr_id = {Param(pid)} AND pd.domyslna), 1)";
                break;

            case TypParametru.Pojemnosc:
                if (!decimal.TryParse(k.Wartosc, NumberStyles.Any, CultureInfo.InvariantCulture, out var ilosc))
                    return "FALSE";
                var idx = Math.Max(0, Array.IndexOf(Jednostki, k.Jednostka));
                cond = $"w.w_bajty {Op(k.Operator)} {Param((long)(ilosc * (1L << (10 * idx))))}";
                break;

            case TypParametru.Wybor:
                if (!long.TryParse(k.Wartosc, out var opcja)) return "FALSE";
                cond = $"w.w_opcja_id = {Param(opcja)}";
                break;

            case TypParametru.TakNie:
                cond = $"w.w_bool = {Param(k.Wartosc == "true")}";
                break;

            case TypParametru.Data:
                if (!DateOnly.TryParseExact(k.Wartosc, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                        DateTimeStyles.None, out var data))
                    return "FALSE";
                cond = $"w.w_data {Op(k.Operator)} {Param(data)}";
                break;

            default:
                return "FALSE";
        }

        return "EXISTS (SELECT 1 FROM wartosci_parametrow w LEFT JOIN jednostki ju ON ju.id = w.w_jednostka_id " +
               $"WHERE w.{kolWart} = {a}.id AND w.parametr_id = {Param(pid)} AND {cond})";
    }

    /// <summary>Wybiera nazwę kolumny dla obsługiwanego pola i rodzaju tabeli.</summary>
    /// <param name="pole">Pole wskazane w kryterium wyszukiwania.</param>
    /// <param name="tabela">Tabela obiektu, dla której szukana jest kolumna.</param>
    /// <returns>Nazwa kolumny albo <see langword="null"/>, jeśli pole nie występuje w danej tabeli.</returns>
    private static string? Kolumna(PoleWyszukiwania pole, string tabela)
    {
        return (pole, tabela) switch
        {
            (PoleWyszukiwania.Id, _) => "id",
            (PoleWyszukiwania.Nazwa, _) => "nazwa",
            (PoleWyszukiwania.Producent, "urzadzenia") => "producent",
            (PoleWyszukiwania.Model, "urzadzenia") => "model",
            (PoleWyszukiwania.NumerSeryjny, "urzadzenia") => "numer_seryjny",
            (PoleWyszukiwania.Opis, "zestawy") => "opis",
            _ => null
        };
    }

    /// <summary>Mapuje operator porównania kryterium na dozwolony operator SQL.</summary>
    /// <param name="o">Operator wybrany w definicji wyszukiwania.</param>
    /// <returns>Operator SQL.</returns>
    private static string Op(OperatorWyszukiwania o)
    {
        return o switch
        {
            OperatorWyszukiwania.Wieksze => ">",
            OperatorWyszukiwania.WiekszeRowne => ">=",
            OperatorWyszukiwania.Mniejsze => "<",
            OperatorWyszukiwania.MniejszeRowne => "<=",
            _ => "="
        };
    }

    // ---------- zapisane wyszukiwania ----------

    /// <summary>Pobiera zapisane definicje wyszukiwania.</summary>
    /// <returns>Zapisane wyszukiwania uporządkowane według nazwy.</returns>
    public Task<List<ZapisaneWyszukiwanie>> ZapisaneAsync()
    {
        return QueryAsync(
            "SELECT id, nazwa, definicja::text FROM zapisane_wyszukiwania ORDER BY nazwa",
            r => new ZapisaneWyszukiwanie(r.GetInt64(0), r.GetString(1), r.GetString(2)));
    }

    /// <summary>Dodaje definicję wyszukiwania lub zastępuje definicję o tej samej nazwie.</summary>
    /// <param name="nazwa">Nazwa zapisanego wyszukiwania; stanowi klucz konfliktu.</param>
    /// <param name="json">Serializowana definicja kryteriów, zapisywana jako JSONB.</param>
    /// <returns>Liczba wierszy wstawionych lub zmienionych.</returns>
    /// <example><code>await repo.ZapiszWyszukiwanieAsync("Nowe urządzenia", json);</code></example>
    public Task<int> ZapiszWyszukiwanieAsync(string nazwa, string json)
    {
        return ExecAsync(
            """
            INSERT INTO zapisane_wyszukiwania (nazwa, definicja) VALUES (@n, @d::jsonb)
            ON CONFLICT (nazwa) DO UPDATE SET definicja = EXCLUDED.definicja
            """,
            P("n", nazwa), P("d", json));
    }

    /// <summary>Usuwa zapisane wyszukiwanie o podanym identyfikatorze.</summary>
    /// <param name="id">Identyfikator definicji wyszukiwania.</param>
    /// <returns>Liczba usuniętych wierszy.</returns>
    public Task<int> UsunWyszukiwanieAsync(long id)
    {
        return ExecAsync(
            "DELETE FROM zapisane_wyszukiwania WHERE id = @id", P("id", id));
    }
}