using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace EwidencjaHomeLab.Localization;

/// <summary>Język dostępny w folderze Assets/Lang (plik {kod}.json).</summary>
public sealed record JezykInfo(string Kod, string Nazwa)
{
    public override string ToString()
    {
        return Nazwa;
    }
}

/// <summary>
/// Tłumaczenia z plików Assets/Lang/{kod}.json. W XAML-u: {Binding L[klucz]} (właściwość L jest w ViewModelBase),
/// w kodzie: Loc.T("klucz") albo Loc.T("klucz", argumenty) (składnia jak string.Format).
/// </summary>
public sealed class Loc : INotifyPropertyChanged
{
    public const string Domyslny = "pl";

    public static Loc Instance { get; } = new();

    private static readonly JsonSerializerOptions Opcje = new()
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private Dictionary<string, string> _biezacy = new();
    private Dictionary<string, string> _zapasowy = new(); // polski: gdy w wybranym języku brakuje klucza

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Kod aktualnego języka, np. "pl".</summary>
    public string Kod { get; private set; } = Domyslny;

    /// <summary>Nazwa aktualnego języka z pola "_name" w pliku.</summary>
    public string Nazwa => _biezacy.GetValueOrDefault("_name") ?? Kod;

    /// <summary>Folder z plikami językowymi (kopiowany obok exe razem z Assets).</summary>
    public static string Folder => Path.Combine(AppContext.BaseDirectory, "Assets", "Lang");

    /// <summary>Indekser dla bindingów XAML: {Binding L[klucz]}.</summary>
    public string this[string klucz] => Pobierz(klucz);

    public static string T(string klucz)
    {
        return Instance.Pobierz(klucz);
    }

    public static string T(string klucz, params object?[] argumenty)
    {
        var wzorzec = Instance.Pobierz(klucz);
        try
        {
            return string.Format(CultureInfo.CurrentCulture, wzorzec, argumenty);
        }
        catch (FormatException)
        {
            return wzorzec; // błąd w pliku językowym nie może wywrócić aplikacji
        }
    }

    public bool Ma(string klucz)
    {
        return _biezacy.ContainsKey(klucz) || _zapasowy.ContainsKey(klucz);
    }

    private string Pobierz(string klucz)
    {
        return _biezacy.TryGetValue(klucz, out var tekst) ? tekst
            : _zapasowy.TryGetValue(klucz, out tekst) ? tekst
            : "!" + klucz;
        // brakujący klucz widać od razu w interfejsie
    }

    /// <summary>Języki znalezione w Assets/Lang (nazwa z pola "_name").</summary>
    public static IReadOnlyList<JezykInfo> Dostepne()
    {
        var lista = new List<JezykInfo>();
        if (!Directory.Exists(Folder)) return lista;

        foreach (var plik in Directory.EnumerateFiles(Folder, "*.json")
                     .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            var kod = Path.GetFileNameWithoutExtension(plik);
            var slownik = Wczytaj(plik);
            if (slownik is null) continue;

            lista.Add(new JezykInfo(kod, slownik.GetValueOrDefault("_name") ?? kod));
        }

        return lista;
    }

    private static Dictionary<string, string>? Wczytaj(string sciezka)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(sciezka), Opcje);
        }
        catch
        {
            return null; // brak pliku albo uszkodzony JSON
        }
    }

    /// <summary>Przełącza język. false = pliku nie ma lub jest uszkodzony (nic się wtedy nie zmienia).</summary>
    public bool Ustaw(string kod)
    {
        kod = Path.GetFileName(kod); // kod pochodzi z pliku ustawień, więc nie pozwalamy na ścieżki

        var nowy = Wczytaj(Path.Combine(Folder, kod + ".json"));
        if (nowy is null) return false;

        _zapasowy = kod == Domyslny
            ? nowy
            : Wczytaj(Path.Combine(Folder, Domyslny + ".json")) ?? new Dictionary<string, string>();
        _biezacy = nowy;
        Kod = kod;

        PowiadomOZmianie();
        return true;
    }

    /// <summary>
    /// Odświeża wszystkie wiązania L[...]. Avalonia dla własnych indekserów nasłuchuje nazwy "Item"
    /// (nazwa właściwości indeksera w CLR), a dla kolekcji "Item[]", więc zgłaszamy obie oraz zmianę "wszystkiego".
    /// </summary>
    private void PowiadomOZmianie()
    {
        foreach (var nazwa in new[] { "Item[]", "Item", string.Empty })
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nazwa));
    }

    /// <summary>Język startowy: zapisany w ustawieniach, inaczej język systemu (jeśli jest plik), inaczej polski.</summary>
    public void Inicjalizuj(string? zapisany)
    {
        var kandydaci = new[] { zapisany, CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, Domyslny };

        foreach (var kod in kandydaci)
            if (!string.IsNullOrWhiteSpace(kod) && Ustaw(kod))
                return;
    }
}