using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Jedna opcja na liście wielokrotnego wyboru: nazwa i znacznik "zaznaczona".</summary>
public partial class WyborOpcjiViewModel : ObservableObject
{
    private readonly Action _zmieniono;

    public OpcjaParametru Opcja { get; }

    [ObservableProperty] private bool _zaznaczona;

    public WyborOpcjiViewModel(OpcjaParametru opcja, bool zaznaczona, Action zmieniono)
    {
        Opcja = opcja;
        _zaznaczona = zaznaczona; // pole, nie właściwość: początkowy stan nie powiadamia rodzica
        _zmieniono = zmieniono;
    }

    partial void OnZaznaczonaChanged(bool value)
    {
        _zmieniono();
    }
}

/// <summary>
/// Jedno pole formularza parametrów; edytor zależy od typu. Liczba ma wybór jednostki,
/// lista rozwijana jest albo pojedynczego wyboru (np. Status), albo multi-choice (checkboxy).
/// </summary>
public partial class ParametrWartoscViewModel : ObservableObject
{
    public static readonly string[] Jednostki = Formatowanie.JednostkiPojemnosci; // dla typu "pojemność"

    public long ParametrId { get; }
    public string Nazwa { get; }
    public TypParametru Typ { get; }
    public string? Rola { get; }
    public bool Wielokrotny { get; }
    public WartoscRow Oryginal { get; } // stan z bazy sprzed edycji, do listy zmian
    public IReadOnlyList<OpcjaParametru> Opcje { get; }
    public IReadOnlyList<JednostkaParametru> DostepneJednostki { get; }

    /// <summary>Opcje do zaznaczania, gdy lista jest multi-choice.</summary>
    public ObservableCollection<WyborOpcjiViewModel> Wybory { get; } = new();

    public string Etykieta => Nazwa;
    public bool MaJednostki => DostepneJednostki.Count > 0;

    public bool JestTekst => Typ == TypParametru.Tekst;
    public bool JestLiczba => Typ == TypParametru.Liczba;
    public bool JestWybor => Typ == TypParametru.Wybor;
    public bool JestWyborJeden => Typ == TypParametru.Wybor && !Wielokrotny;
    public bool JestWyborWielu => Typ == TypParametru.Wybor && Wielokrotny;
    public bool JestPojemnosc => Typ == TypParametru.Pojemnosc;
    public bool JestTakNie => Typ == TypParametru.TakNie;
    public bool JestData => Typ == TypParametru.Data;

    /// <summary>Nagłówek rozwijanej listy multi-choice: zaznaczone opcje po przecinku.</summary>
    public string PodsumowanieWyboru
    {
        get
        {
            var nazwy = Wybory.Where(w => w.Zaznaczona).Select(w => w.Opcja.Wartosc).ToList();
            return nazwy.Count == 0 ? Loc.T("none_selected") : string.Join(", ", nazwy);
        }
    }

    [ObservableProperty] private string? _tekst;
    [ObservableProperty] private decimal? _liczba;
    [ObservableProperty] private JednostkaParametru? _jednostka;
    [ObservableProperty] private decimal? _pojemnosc;
    [ObservableProperty] private string _pojemnoscJednostka = "GB";
    [ObservableProperty] private bool? _tak; // null = nie ustawiono
    [ObservableProperty] private DateTime? _data;
    [ObservableProperty] private OpcjaParametru? _opcja; // lista pojedynczego wyboru

    public ParametrWartoscViewModel(
        WartoscRow row, IEnumerable<OpcjaParametru> wszystkieOpcje, IEnumerable<JednostkaParametru> wszystkieJednostki)
    {
        Oryginal = row;
        ParametrId = row.ParametrId;
        Nazwa = row.Nazwa;
        Typ = row.Typ;
        Rola = row.Rola;
        Wielokrotny = row.Wielokrotny;
        Opcje = wszystkieOpcje.Where(o => o.ParametrId == row.ParametrId).ToList();
        DostepneJednostki = wszystkieJednostki.Where(j => j.ParametrId == row.ParametrId).ToList();

        Tekst = row.Tekst;
        Liczba = row.Liczba;
        Tak = row.Bool;
        Data = row.Data?.ToDateTime(TimeOnly.MinValue);

        var zaznaczone = row.WybraneOpcje.ToHashSet();
        Opcja = Opcje.FirstOrDefault(o => zaznaczone.Contains(o.Id));
        foreach (var o in Opcje)
            Wybory.Add(new WyborOpcjiViewModel(o, zaznaczone.Contains(o.Id), OdswiezPodsumowanie));

        // zapisana jednostka, a gdy jej brak: domyślna dla parametru
        Jednostka = DostepneJednostki.FirstOrDefault(j => j.JednostkaId == row.JednostkaId)
                    ?? DostepneJednostki.FirstOrDefault(j => j.Domyslna)
                    ?? DostepneJednostki.FirstOrDefault();

        if (row.Bajty is { } bajty)
        {
            var (ilosc, jednostka) = Formatowanie.ZBajtow(bajty);
            Pojemnosc = ilosc;
            PojemnoscJednostka = jednostka;
        }
    }

    private void OdswiezPodsumowanie()
    {
        OnPropertyChanged(nameof(PodsumowanieWyboru));
    }

    /// <summary>Zamienia stan pola na wiersz do zapisu; wypełniona jest tylko kolumna zgodna z typem.</summary>
    public WartoscRow ToRow()
    {
        var row = new WartoscRow(ParametrId, Nazwa, Typ, null, null, null, null, null, null, null);

        return Typ switch
        {
            TypParametru.Tekst => string.IsNullOrWhiteSpace(Tekst) ? row : row with { Tekst = Tekst.Trim() },
            TypParametru.Liczba => row with
            {
                Liczba = Liczba,
                JednostkaId = Liczba.HasValue ? Jednostka?.JednostkaId : null
            },
            TypParametru.Pojemnosc => Pojemnosc is { } p
                ? row with
                {
                    Bajty = (long)(p * (1L << (10 * Math.Max(0, Array.IndexOf(Jednostki, PojemnoscJednostka)))))
                }
                : row,
            TypParametru.TakNie => row with { Bool = Tak },
            TypParametru.Data => row with { Data = Data is { } d ? DateOnly.FromDateTime(d) : null },
            TypParametru.Wybor => ZWyborem(row),
            _ => row
        };
    }

    private WartoscRow ZWyborem(WartoscRow row)
    {
        var ids = Wielokrotny
            ? Wybory.Where(w => w.Zaznaczona).Select(w => w.Opcja.Id).ToList()
            : Opcja is null
                ? new List<long>()
                : new List<long> { Opcja.Id };

        // OpcjaId = pierwsza zaznaczona (używa jej m.in. wykrywanie zmiany Statusu), OpcjeIds = wszystkie
        return row with { OpcjeIds = ids, OpcjaId = ids.Count > 0 ? ids[0] : null };
    }
}