using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Models;

/// <summary>Zmiana pojedynczego pola obiektu, przedstawiająca wartość przed i po edycji.</summary>
/// <param name="Pole">Nazwa zmienionego pola.</param>
/// <param name="Stara">Poprzednia wartość; <see langword="null"/> oznacza brak poprzedniej wartości.</param>
/// <param name="Nowa">Nowa wartość; <see langword="null"/> oznacza brak wartości po zmianie.</param>
/// <example><code>var zmiana = new Zmiana("Model", "X100", "X200");</code></example>
public sealed record Zmiana(string Pole, string? Stara, string? Nowa);

/// <summary>Para kodu i czytelnej nazwy używana w listach wyboru.</summary>
/// <param name="Kod">Wartość techniczna zapisywana lub przekazywana w logice aplikacji.</param>
/// <param name="Nazwa">Etykieta wyświetlana użytkownikowi.</param>
public sealed record Pozycja(string Kod, string Nazwa)
{
    /// <summary>Zwraca nazwę prezentacyjną pozycji.</summary>
    public override string ToString()
    {
        return Nazwa;
    }
}

/// <summary>Kody, etykiety i reguły priorytetu typów raportów.</summary>
public static class TypyRaportu
{
    // Właściwości (nie pola), żeby nazwy zawsze były w aktualnym języku.

    /// <summary>Wszystkie typy raportów obsługiwane przez aplikację.</summary>
    public static Pozycja[] Wszystkie =>
        new[] { Poz("naprawa"), Poz("scrap"), Poz("status"), Poz("zmiana") };

    /// <summary>Typy raportu, które można przypisać do zmiany opcji parametru statusu.</summary>
    public static Pozycja[] DlaStatusu =>
        new[] { Poz("naprawa"), Poz("scrap"), Poz("status") };

    private static Pozycja Poz(string kod)
    {
        return new Pozycja(kod, Nazwa(kod));
    }

    private static readonly string[] Priorytet = { "zmiana", "status", "naprawa", "scrap" };

    /// <summary>Odczytuje nazwę prezentacyjną typu raportu.</summary>
    /// <param name="kod">Kod typu, na przykład <c>naprawa</c>.</param>
    /// <returns>Nazwa znanego typu albo sam kod, jeśli nie znaleziono go w katalogu.</returns>
    /// <example><code>string nazwa = TypyRaportu.Nazwa("naprawa"); // "Naprawa"</code></example>
    public static string Nazwa(string kod)
    {
        var klucz = "report_type_" + kod;
        return Loc.Instance.Ma(klucz) ? Loc.T(klucz) : kod;
    }

    /// <summary>Zwraca typ o wyższym priorytecie, aby dopisywane zmiany nie obniżały rangi szkicu.</summary>
    /// <param name="a">Pierwszy kod typu raportu.</param>
    /// <param name="b">Drugi kod typu raportu.</param>
    /// <returns>Kod typu o wyższym priorytecie w kolejności zdefiniowanej przez klasę.</returns>
    /// <example><code>string typ = TypyRaportu.Wyzszy("status", "naprawa"); // "naprawa"</code></example>
    public static string Wyzszy(string a, string b)
    {
        return Array.IndexOf(Priorytet, a) >= Array.IndexOf(Priorytet, b) ? a : b;
    }
}

/// <summary>Rezultat obsługi raportu przez użytkownika.</summary>
public enum RaportWynik
{
    /// <summary>Raport pozostawiono jako szkic do późniejszego uzupełnienia.</summary>
    Przelozono,

    /// <summary>Szkic raportu został odrzucony.</summary>
    Odrzucono,

    /// <summary>Raport został wygenerowany.</summary>
    Wygenerowano
}

/// <summary>Dane pojedynczego szkicu lub wygenerowanego raportu.</summary>
/// <param name="Id">Identyfikator raportu.</param>
/// <param name="Numer">Numer nadany podczas generowania lub <see langword="null"/> dla nienumerowanego szkicu.</param>
/// <param name="ObiektId">Identyfikator urządzenia lub zestawu, którego dotyczy raport.</param>
/// <param name="ObiektNazwa">Nazwa obiektu, jeśli jest dostępny.</param>
/// <param name="Typ">Kod typu raportu.</param>
/// <param name="Stan">Stan raportu, na przykład <c>szkic</c> lub <c>gotowy</c>.</param>
/// <param name="Tytul">Tytuł raportu.</param>
/// <param name="Opis">Opcjonalny opis.</param>
/// <param name="Wykonawca">Opcjonalny wykonawca prac.</param>
/// <param name="Uwagi">Opcjonalne uwagi do raportu.</param>
/// <param name="Utworzono">Data utworzenia szkicu.</param>
/// <param name="Wygenerowano">Data wygenerowania raportu albo <see langword="null"/>.</param>
/// <param name="Wygasa">Termin wygaśnięcia raportu albo <see langword="null"/>.</param>
/// <param name="LiczbaZmian">Liczba wpisów historii zmian w raporcie.</param>
public sealed record Raport(
    long Id,
    string? Numer,
    string ObiektId,
    string? ObiektNazwa,
    string Typ,
    string Stan,
    string Tytul,
    string? Opis,
    string? Wykonawca,
    string? Uwagi,
    DateTime Utworzono,
    DateTime? Wygenerowano,
    DateTime? Wygasa,
    long LiczbaZmian)
{
    /// <summary>Określa, czy raport został wygenerowany i jest gotowy.</summary>
    public bool Gotowy => Stan == "gotowy";

    /// <summary>Nazwa typu raportu przeznaczona do wyświetlenia.</summary>
    public string TypNazwa => TypyRaportu.Nazwa(Typ);

    /// <summary>Nagłówek zawierający numer raportu lub identyfikator szkicu oraz typ.</summary>
    public string Naglowek => $"{Numer ?? Loc.T("report_draft_no", Id)} · {TypNazwa}";

    /// <summary>Podtytuł wskazujący obiekt i liczbę zarejestrowanych zmian.</summary>
    public string Podtytul => Loc.T("report_subtitle", ObiektId, ObiektNazwa ?? Loc.T("deleted_obj"), LiczbaZmian);

    /// <summary>Tekstowy status czasowy szkicu lub gotowego raportu, łącznie z terminem dostępności.</summary>
    public string Termin => Gotowy && Wygasa is { } koniec
        ? Loc.T("report_term_ready", Wygenerowano,
            Math.Max(0, (int)Math.Ceiling((koniec - DateTime.Now).TotalDays)), koniec)
        : Loc.T("report_term_draft", Utworzono);
}

/// <summary>Komplet danych wejściowych wymaganych do wygenerowania dokumentu raportu.</summary>
/// <param name="Raport">Metadane i treść opisowa raportu.</param>
/// <param name="Zmiany">Zmiany, które mają zostać ujęte w raporcie.</param>
/// <param name="Obiekt">Aktualna karta obiektu albo <see langword="null"/>, jeśli obiekt nie jest już dostępny.</param>
/// <param name="Wygenerowano">Data i czas przygotowania danych raportowych.</param>
public sealed record RaportDane(Raport Raport, IReadOnlyList<Zmiana> Zmiany, KartaDane? Obiekt, DateTime Wygenerowano);