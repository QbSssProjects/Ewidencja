using EwidencjaHomeLab.Models;
using YBNpgsql;
using EwidencjaHomeLab.Localization;


namespace EwidencjaHomeLab.Data;

/// <summary>
/// Repozytorium dostępu do danych aplikacji. Wykonuje parametryzowane zapytania SQL przez
/// Npgsql i mapuje wyniki na modele domenowe. Klasa jest podzielona na pliki częściowe
/// zawierające operacje na poszczególnych obszarach danych.
/// </summary>
/// <remarks>
/// Identyfikatory urządzeń, zestawów i raportów są generowane przez bazę danych (funkcja
/// <c>generuj_id()</c>); repozytorium nie generuje ich samodzielnie. Przed wywołaniem metod
/// wymagających bazy należy skonfigurować połączenie metodą <see cref="Konfiguruj"/>.
/// </remarks>
/// <example>
/// <code>
/// var repo = new InwentarzRepository();
/// repo.Konfiguruj(connectionString);
/// var zestawy = await repo.ZestawyAsync();
/// </code>
/// </example>
public sealed partial class InwentarzRepository
{
    /// <summary>Współdzielone źródło połączeń Npgsql; <see langword="null"/>, dopóki repozytorium nie zostanie skonfigurowane.</summary>
    private NpgsqlDataSource? _ds;

    /// <summary>Pobiera skonfigurowane źródło danych lub zgłasza wyjątek, gdy brak konfiguracji.</summary>
    /// <exception cref="InvalidOperationException">Połączenie nie zostało skonfigurowane.</exception>
    private NpgsqlDataSource Ds => _ds ??
                                   throw new InvalidOperationException(Loc.T("err_repo_no_conn"));

    /// <summary>Określa, czy repozytorium ma skonfigurowane źródło połączeń.</summary>
    public bool JestSkonfigurowane => _ds is not null;

    /// <summary>Tworzy źródło połączeń z podanego connection stringa i zastępuje poprzednią konfigurację.</summary>
    /// <param name="connectionString">Connection string używany do połączeń z bazą danych.</param>
    /// <example><code>repo.Konfiguruj("Host=localhost;Database=inwentarz;Username=app;Password=...");</code></example>
    public void Konfiguruj(string connectionString)
    {
        var stary = _ds;
        _ds = NpgsqlDataSource.Create(connectionString);
        stary?.Dispose();
    }

    /// <summary>Zwalnia źródło połączeń (rozłączenie albo przełączenie profilu). Kolejne zapytania zgłoszą brak konfiguracji.</summary>
    public void Rozlacz()
    {
        var stary = _ds;
        _ds = null;
        stary?.Dispose();
    }

    /// <summary>Otwiera połączenie z aktywnej puli (dla warstwy rozszerzeń: dane we własnych schematach).</summary>
    internal ValueTask<NpgsqlConnection> OtworzPolaczenieAsync()
    {
        return Ds.OpenConnectionAsync();
    }

    /// <summary>Sprawdza, czy podany connection string pozwala wykonać zapytanie testowe.</summary>
    /// <param name="connectionString">Connection string do przetestowania.</param>
    /// <returns>Zadanie kończy się powodzeniem po wykonaniu zapytania <c>SELECT 1</c>.</returns>
    /// <exception cref="NpgsqlException">Nie można połączyć się z bazą lub wykonać zapytania.</exception>
    /// <example><code>await InwentarzRepository.TestujPolaczenieAsync(connectionString);</code></example>
    public static async Task TestujPolaczenieAsync(string connectionString)
    {
        await using var zrodlo = NpgsqlDataSource.Create(connectionString);
        await using var cmd = zrodlo.CreateCommand("SELECT 1");
        await cmd.ExecuteScalarAsync();
    }

    // ---------- helpery ----------

    /// <summary>Tworzy parametr SQL i zamienia wartość <see langword="null"/> na <see cref="DBNull.Value"/>.</summary>
    /// <param name="name">Nazwa parametru bez prefiksu <c>@</c>.</param>
    /// <param name="value">Wartość parametru albo <see langword="null"/>.</param>
    /// <returns>Parametr gotowy do dodania do polecenia Npgsql.</returns>
    private static NpgsqlParameter P(string name, object? value)
    {
        return new NpgsqlParameter(name, value ?? DBNull.Value);
    }

    /// <summary>Odczytuje tekstową kolumnę wyniku, zwracając <see langword="null"/> dla SQL NULL.</summary>
    /// <param name="r">Czytnik ustawiony na bieżącym wierszu wyniku.</param>
    /// <param name="i">Indeks kolumny w wyniku zapytania.</param>
    /// <returns>Tekst kolumny albo <see langword="null"/>.</returns>
    private static string? Str(NpgsqlDataReader r, int i)
    {
        return r.IsDBNull(i) ? null : r.GetString(i);
    }

    /// <summary>Odczytuje wartość typu wartościowego, zwracając brak wartości dla SQL NULL.</summary>
    /// <typeparam name="T">Typ wartości obsługiwany przez czytnik Npgsql.</typeparam>
    /// <param name="r">Czytnik ustawiony na bieżącym wierszu wyniku.</param>
    /// <param name="i">Indeks kolumny w wyniku zapytania.</param>
    /// <returns>Odczytana wartość albo <see langword="null"/>.</returns>
    private static T? Val<T>(NpgsqlDataReader r, int i) where T : struct
    {
        return r.IsDBNull(i) ? null : r.GetFieldValue<T>(i);
    }

    /// <summary>Wykonuje zapytanie zwracające wiersze i mapuje każdy wiersz do wskazanego typu.</summary>
    /// <typeparam name="T">Typ elementów zwracanej listy.</typeparam>
    /// <param name="sql">Treść zapytania SQL.</param>
    /// <param name="map">Funkcja mapująca bieżący wiersz czytnika.</param>
    /// <param name="ps">Parametry zapytania.</param>
    /// <returns>Lista zmapowanych wierszy; pusta, jeżeli zapytanie nie zwróciło danych.</returns>
    private async Task<List<T>> QueryAsync<T>(string sql, Func<NpgsqlDataReader, T> map, params NpgsqlParameter[] ps)
    {
        await using var cmd = Ds.CreateCommand(sql);
        cmd.Parameters.AddRange(ps);
        await using var r = await cmd.ExecuteReaderAsync();
        var list = new List<T>();
        while (await r.ReadAsync()) list.Add(map(r));
        return list;
    }

    /// <summary>Wykonuje polecenie SQL bez zwracania wierszy, na przykład INSERT, UPDATE lub DELETE.</summary>
    /// <param name="sql">Treść polecenia SQL.</param>
    /// <param name="ps">Parametry polecenia.</param>
    /// <returns>Liczba wierszy zmienionych przez polecenie.</returns>
    private async Task<int> ExecAsync(string sql, params NpgsqlParameter[] ps)
    {
        await using var cmd = Ds.CreateCommand(sql);
        cmd.Parameters.AddRange(ps);
        return await cmd.ExecuteNonQueryAsync();
    }

    /// <summary>Wykonuje zapytanie zwracające pojedynczą wartość skalarną.</summary>
    /// <typeparam name="T">Typ wartości zwracanej przez zapytanie.</typeparam>
    /// <param name="sql">Treść zapytania SQL.</param>
    /// <param name="ps">Parametry zapytania.</param>
    /// <returns>Wartość z pierwszej kolumny pierwszego wiersza wyniku.</returns>
    private async Task<T> ScalarAsync<T>(string sql, params NpgsqlParameter[] ps)
    {
        await using var cmd = Ds.CreateCommand(sql);
        cmd.Parameters.AddRange(ps);
        var wynik = await cmd.ExecuteScalarAsync();

        if (wynik is null or DBNull)
        {
            if (default(T) is null) return default!; // string i inne typy referencyjne: null jest wartością

            // typ wartościowy (long, bool, int): rzutowanie null dałoby NullReferenceException bez żadnej wskazówki
            throw new InvalidOperationException(
                $"Zapytanie nie zwróciło wartości (oczekiwano {typeof(T).Name}): {sql.Trim().Split('\n')[0]}");
        }

        return (T)wynik;
    }

    // ---------- zestawy ----------

    /// <summary>Pobiera wszystkie zestawy uporządkowane według daty utworzenia i nazwy.</summary>
    /// <returns>Lista zestawów; pusta, jeśli baza nie zawiera żadnych zestawów.</returns>
    /// <example><code>List&lt;Zestaw&gt; zestawy = await repo.ZestawyAsync();</code></example>
    public Task<List<Zestaw>> ZestawyAsync()
    {
        return QueryAsync(
            "SELECT id, nazwa, opis FROM zestawy ORDER BY utworzono, nazwa",
            r => new Zestaw(r.GetString(0), r.GetString(1), Str(r, 2)));
    }

    /// <summary>Dodaje zestaw i zwraca nadany przez bazę identyfikator.</summary>
    /// <param name="nazwa">Nazwa zestawu.</param>
    /// <param name="opis">Opcjonalny opis zestawu; <see langword="null"/> zapisuje SQL NULL.</param>
    /// <returns>Identyfikator nowo utworzonego zestawu.</returns>
    /// <example><code>string id = await repo.DodajZestawAsync("Serwer", "Szafa rack");</code></example>
    public Task<string> DodajZestawAsync(string nazwa, string? opis)
    {
        return ScalarAsync<string>(
            "INSERT INTO zestawy (nazwa, opis) VALUES (@n, @o) RETURNING id",
            P("n", nazwa), P("o", opis));
    }

    /// <summary>Aktualizuje nazwę i opis zestawu o podanym identyfikatorze.</summary>
    /// <param name="id">Identyfikator aktualizowanego zestawu.</param>
    /// <param name="nazwa">Nowa nazwa zestawu.</param>
    /// <param name="opis">Nowy opis albo <see langword="null"/>.</param>
    /// <returns>Liczba zmienionych wierszy; zero oznacza, że zestaw nie został znaleziony.</returns>
    public Task<int> ZapiszZestawAsync(string id, string nazwa, string? opis)
    {
        return ExecAsync(
            "UPDATE zestawy SET nazwa = @n, opis = @o WHERE id = @id",
            P("id", id), P("n", nazwa), P("o", opis));
    }

    /// <summary>Usuwa zestaw o wskazanym identyfikatorze.</summary>
    /// <param name="id">Identyfikator zestawu do usunięcia.</param>
    /// <returns>Liczba usuniętych wierszy.</returns>
    public Task<int> UsunZestawAsync(string id)
    {
        return ExecAsync(
            "DELETE FROM zestawy WHERE id = @id", P("id", id));
    }

    // ---------- usuwanie urządzeń, definicji i opcji ----------

    /// <summary>Usuwa urządzenie o podanym identyfikatorze.</summary>
    /// <param name="id">Identyfikator urządzenia.</param>
    /// <returns>Liczba usuniętych wierszy.</returns>
    public Task<int> UsunUrzadzenieAsync(string id)
    {
        return ExecAsync(
            "DELETE FROM urzadzenia WHERE id = @id", P("id", id));
    }

    /// <summary>Usuwa definicję parametru o podanym identyfikatorze.</summary>
    /// <param name="id">Identyfikator definicji parametru.</param>
    /// <returns>Liczba usuniętych wierszy.</returns>
    public Task<int> UsunDefinicjeAsync(long id)
    {
        return ExecAsync(
            "DELETE FROM definicje_parametrow WHERE id = @id", P("id", id));
    }

    /// <summary>Pobiera wszystkie opcje parametrów wraz z przypisanymi typami raportów.</summary>
    /// <returns>Opcje uporządkowane alfabetycznie według wartości.</returns>
    public Task<List<OpcjaParametru>> OpcjeAsync()
    {
        return QueryAsync(
            "SELECT id, parametr_id, wartosc, typ_raportu FROM opcje_parametrow ORDER BY wartosc",
            r => new OpcjaParametru(r.GetInt64(0), r.GetInt64(1), r.GetString(2)) { TypRaportu = Str(r, 3) });
    }

    /// <summary>Dodaje opcję do definicji parametru.</summary>
    /// <param name="parametrId">Identyfikator definicji, do której należy opcja.</param>
    /// <param name="wartosc">Tekst opcji wyświetlany użytkownikowi.</param>
    /// <param name="typRaportu">Opcjonalny typ raportu uruchamianego zmianą na tę opcję.</param>
    /// <returns>Liczba wstawionych wierszy.</returns>
    public Task<int> DodajOpcjeAsync(long parametrId, string wartosc, string? typRaportu = null)
    {
        return ExecAsync(
            "INSERT INTO opcje_parametrow (parametr_id, wartosc, typ_raportu) VALUES (@p, @w, @t)",
            P("p", parametrId), P("w", wartosc), P("t", typRaportu));
    }

    /// <summary>Ustawia typ raportu powiązany z istniejącą opcją parametru.</summary>
    /// <param name="id">Identyfikator opcji.</param>
    /// <param name="typRaportu">Kod typu raportu.</param>
    /// <returns>Liczba zmienionych wierszy.</returns>
    public Task<int> UstawTypOpcjiAsync(long id, string typRaportu)
    {
        return ExecAsync(
            "UPDATE opcje_parametrow SET typ_raportu = @t WHERE id = @id",
            P("id", id), P("t", typRaportu));
    }

    /// <summary>Usuwa opcję parametru o wskazanym identyfikatorze.</summary>
    /// <param name="id">Identyfikator opcji.</param>
    /// <returns>Liczba usuniętych wierszy.</returns>
    public Task<int> UsunOpcjeAsync(long id)
    {
        return ExecAsync(
            "DELETE FROM opcje_parametrow WHERE id = @id", P("id", id));
    }
}