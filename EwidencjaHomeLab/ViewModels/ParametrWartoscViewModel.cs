using CommunityToolkit.Mvvm.ComponentModel;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Jedno pole formularza parametrów; edytor zależy od typu (liczba ma dodatkowo wybór jednostki).</summary>
public partial class ParametrWartoscViewModel : ObservableObject
{
    public static readonly string[] Jednostki = Formatowanie.JednostkiPojemnosci; // dla typu "pojemność"

    public long ParametrId { get; }
    public string Nazwa { get; }
    public TypParametru Typ { get; }
    public string? Rola { get; }
    public WartoscRow Oryginal { get; } // stan z bazy sprzed edycji, do listy zmian
    public IReadOnlyList<OpcjaParametru> Opcje { get; }
    public IReadOnlyList<JednostkaParametru> DostepneJednostki { get; }

    public string Etykieta => Nazwa;
    public bool MaJednostki => DostepneJednostki.Count > 0;

    public bool JestTekst => Typ == TypParametru.Tekst;
    public bool JestLiczba => Typ == TypParametru.Liczba;
    public bool JestWybor => Typ == TypParametru.Wybor;
    public bool JestPojemnosc => Typ == TypParametru.Pojemnosc;
    public bool JestTakNie => Typ == TypParametru.TakNie;
    public bool JestData => Typ == TypParametru.Data;

    [ObservableProperty] private string? _tekst;
    [ObservableProperty] private decimal? _liczba;
    [ObservableProperty] private JednostkaParametru? _jednostka;
    [ObservableProperty] private decimal? _pojemnosc;
    [ObservableProperty] private string _pojemnoscJednostka = "GB";
    [ObservableProperty] private bool? _tak;            // null = nie ustawiono
    [ObservableProperty] private DateTime? _data;
    [ObservableProperty] private OpcjaParametru? _opcja;

    public ParametrWartoscViewModel(
        WartoscRow row, IEnumerable<OpcjaParametru> wszystkieOpcje, IEnumerable<JednostkaParametru> wszystkieJednostki)
    {
        Oryginal = row;
        ParametrId = row.ParametrId;
        Nazwa = row.Nazwa;
        Typ = row.Typ;
        Rola = row.Rola;
        Opcje = wszystkieOpcje.Where(o => o.ParametrId == row.ParametrId).ToList();
        DostepneJednostki = wszystkieJednostki.Where(j => j.ParametrId == row.ParametrId).ToList();

        Tekst = row.Tekst;
        Liczba = row.Liczba;
        Tak = row.Bool;
        Data = row.Data?.ToDateTime(TimeOnly.MinValue);
        Opcja = Opcje.FirstOrDefault(o => o.Id == row.OpcjaId);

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
                ? row with { Bajty = (long)(p * (1L << (10 * Math.Max(0, Array.IndexOf(Jednostki, PojemnoscJednostka))))) }
                : row,
            TypParametru.TakNie => row with { Bool = Tak },
            TypParametru.Data => row with { Data = Data is { } d ? DateOnly.FromDateTime(d) : null },
            TypParametru.Wybor => row with { OpcjaId = Opcja?.Id },
            _ => row
        };
    }
}