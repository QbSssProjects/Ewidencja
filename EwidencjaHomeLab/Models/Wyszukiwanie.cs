using System.Text.Json;
using System.Text.Json.Serialization;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.Models;

/// <summary>Zakres obiektów uwzględnianych w wyszukiwaniu zaawansowanym.</summary>
public enum ZakresWyszukiwania
{
    /// <summary>Przeszukuj jednocześnie urządzenia i zestawy.</summary>
    Wszystko,

    /// <summary>Przeszukuj wyłącznie urządzenia.</summary>
    Urzadzenia,

    /// <summary>Przeszukuj wyłącznie zestawy.</summary>
    Zestawy,

    /// <summary>Przeszukuj wyłącznie dane rozszerzeń (identyfikator i nazwa). Wartość dopisana na końcu, żeby zapisane wyszukiwania działały dalej.</summary>
    Rozszerzenia
}

/// <summary>Pole obiektu lub parametru, według którego można zbudować kryterium wyszukiwania.</summary>
public enum PoleWyszukiwania
{
    /// <summary>Identyfikator urządzenia lub zestawu.</summary>
    Id,

    /// <summary>Nazwa urządzenia lub zestawu.</summary>
    Nazwa,

    /// <summary>Producent urządzenia.</summary>
    Producent,

    /// <summary>Model urządzenia.</summary>
    Model,

    /// <summary>Numer seryjny urządzenia.</summary>
    NumerSeryjny,

    /// <summary>Opis zestawu.</summary>
    Opis,

    /// <summary>Wartość wskazanego parametru urządzenia lub zestawu.</summary>
    Parametr
}

/// <summary>Operator dopasowania wartości używany w kryterium wyszukiwania.</summary>
public enum OperatorWyszukiwania
{
    /// <summary>Wartość tekstowa zawiera podany fragment.</summary>
    Zawiera,

    /// <summary>Wartości są równe.</summary>
    Rowna,

    /// <summary>Wartość jest większa od podanej.</summary>
    Wieksze,

    /// <summary>Wartość jest większa lub równa podanej.</summary>
    WiekszeRowne,

    /// <summary>Wartość jest mniejsza od podanej.</summary>
    Mniejsze,

    /// <summary>Wartość jest mniejsza lub równa podanej.</summary>
    MniejszeRowne
}

/// <summary>Edytowalne kryterium wyszukiwania zaawansowanego.</summary>
/// <remarks>
/// Wartość kryterium jest przechowywana jako tekst, aby formularz mógł ją edytować niezależnie
/// od typu parametru. Konwersja do liczby, daty lub innego typu następuje podczas wyszukiwania.
/// </remarks>
/// <example>
/// <code>
/// var kryterium = new Kryterium
/// {
///     Pole = PoleWyszukiwania.Nazwa,
///     Operator = OperatorWyszukiwania.Zawiera,
///     Wartosc = "serwer"
/// };
/// </code>
/// </example>
public sealed class Kryterium
{
    /// <summary>Pole obiektu, które jest porównywane; domyślnie nazwa.</summary>
    public PoleWyszukiwania Pole { get; set; } = PoleWyszukiwania.Nazwa;

    /// <summary>Identyfikator definicji, gdy kryterium dotyczy parametru.</summary>
    public long? ParametrId { get; set; }

    /// <summary>Typ wybranego parametru; domyślnie tekst.</summary>
    public TypParametru ParametrTyp { get; set; } = TypParametru.Tekst;

    /// <summary>Operator dopasowania; domyślnie wyszukiwanie fragmentu tekstu.</summary>
    public OperatorWyszukiwania Operator { get; set; } = OperatorWyszukiwania.Zawiera;

    /// <summary>Tekstowa postać szukanej wartości.</summary>
    public string Wartosc { get; set; } = "";

    /// <summary>Jednostka wartości pojemności, używana przy przeliczaniu kryterium.</summary>
    public string Jednostka { get; set; } = "GB";
}

/// <summary>Serializowalna definicja zaawansowanego wyszukiwania.</summary>
/// <remarks>Wyliczenia są zapisywane jako nazwy tekstowe JSON, co ułatwia odczyt i utrzymanie zapisanych kryteriów.</remarks>
/// <example>
/// <code>
/// var definicja = new DefinicjaWyszukiwania();
/// definicja.Kryteria.Add(new Kryterium { Wartosc = "serwer" });
/// string json = definicja.ToJson();
/// var odtworzona = DefinicjaWyszukiwania.FromJson(json);
/// </code>
/// </example>
public sealed class DefinicjaWyszukiwania
{
    /// <summary>Opcje serializacji, które zapisują i odczytują wartości wyliczeniowe jako tekst.</summary>
    private static readonly JsonSerializerOptions Opcje = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    /// <summary>Rodzaj obiektów do przeszukania; domyślnie urządzenia i zestawy.</summary>
    public ZakresWyszukiwania Zakres { get; set; } = ZakresWyszukiwania.Wszystko;

    /// <summary>
    /// Określa sposób łączenia kryteriów: <see langword="true"/> oznacza, że wszystkie muszą pasować (AND),
    /// <see langword="false"/> oznacza, że wystarczy jedno (OR).
    /// </summary>
    public bool Wszystkie { get; set; } = true; // true = AND, false = OR

    /// <summary>Lista kryteriów; domyślnie pusta.</summary>
    public List<Kryterium> Kryteria { get; set; } = new();

    /// <summary>Serializuje definicję wyszukiwania do JSON.</summary>
    /// <returns>Tekst JSON zawierający zakres, sposób łączenia i kryteria.</returns>
    /// <example><code>string json = definicja.ToJson();</code></example>
    public string ToJson()
    {
        return JsonSerializer.Serialize(this, Opcje);
    }

    /// <summary>Odtwarza definicję wyszukiwania z jej zapisu JSON.</summary>
    /// <param name="json">Tekst JSON wcześniej utworzony dla definicji wyszukiwania.</param>
    /// <returns>Odczytana definicja; dla poprawnego JSON reprezentującego null zwraca pustą definicję domyślną.</returns>
    /// <exception cref="JsonException">Tekst nie jest poprawnym JSON-em lub nie pasuje do modelu.</exception>
    /// <example><code>var definicja = DefinicjaWyszukiwania.FromJson(json);</code></example>
    public static DefinicjaWyszukiwania FromJson(string json)
    {
        return JsonSerializer.Deserialize<DefinicjaWyszukiwania>(json, Opcje) ?? new DefinicjaWyszukiwania();
    }
}

/// <summary>Pojedynczy obiekt pasujący do wyszukiwania.</summary>
/// <param name="Dopasowanie">Opis pola, w którym znaleziono dopasowanie, albo <see langword="null"/>.</param>
/// <param name="Ranga">Trafność przy łączeniu wyników z różnych źródeł: 0 = identyfikator równy frazie, 1 = fraza w nazwie, 2 = reszta.</param>
/// <param name="Zrodlo">Dla wyniku z rozszerzenia: skąd pochodzi; dla urządzeń i zestawów <see langword="null"/>.</param>
public sealed record WynikWyszukiwania(
    string Id,
    string Typ,
    string Nazwa,
    string? Dopasowanie,
    int Ranga = 2,
    ZrodloRozszerzenia? Zrodlo = null)
{
    /// <summary>Nazwa typu obiektu w postaci czytelnej dla użytkownika.</summary>
    public string Rodzaj => Zrodlo?.Etykieta ?? (Typ == "U" ? Loc.T("kind_device") : Loc.T("kind_set"));

    public bool MaDopasowanie => !string.IsNullOrEmpty(Dopasowanie);
}

/// <summary>Miejsce pochodzenia wyniku z rozszerzenia – wystarcza, żeby otworzyć jego zakładkę i pokazać rekord.</summary>
/// <param name="RozszerzenieId">Identyfikator rozszerzenia (z manifestu).</param>
/// <param name="Tabela">Tabela rozszerzenia, w której leży rekord.</param>
/// <param name="KolumnaId">Kolumna z identyfikatorem rekordu.</param>
/// <param name="Etykieta">Rodzaj obiektu w języku interfejsu, np. „Szpula”.</param>
public sealed record ZrodloRozszerzenia(string RozszerzenieId, string Tabela, string KolumnaId, string Etykieta);

/// <summary>Definicja wyszukiwania zapisana pod nazwą użytkownika.</summary>
/// <param name="Id">Identyfikator zapisanego wyszukiwania.</param>
/// <param name="Nazwa">Nazwa widoczna na liście zapisanych wyszukiwań.</param>
/// <param name="Json">Serializowana definicja kryteriów.</param>
public sealed record ZapisaneWyszukiwanie(long Id, string Nazwa, string Json)
{
    /// <summary>Zwraca nazwę wyszukiwania do prezentacji na liście.</summary>
    public override string ToString()
    {
        return Nazwa;
    }
}