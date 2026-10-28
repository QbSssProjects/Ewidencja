using CommunityToolkit.Mvvm.ComponentModel;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>
/// Jedno pole formularza parametrów. Zależnie od Typ pokazywany jest inny edytor
/// (tekst, liczba, lista, pojemność + jednostka, checkbox, data).
/// </summary>
public partial class ParametrWartoscViewModel : ObservableObject
{
    public static readonly string[] Jednostki = { "B", "KB", "MB", "GB", "TB" };

    public long ParametrId { get; }
    public string Nazwa { get; }
    public TypParametru Typ { get; }
    public string? Jednostka { get; }
    public IReadOnlyList<OpcjaParametru> Opcje { get; }

    public string Etykieta => Jednostka is null ? Nazwa : $"{Nazwa} ({Jednostka})";

    public bool JestTekst => Typ == TypParametru.Tekst;
    public bool JestLiczba => Typ == TypParametru.Liczba;
    public bool JestWybor => Typ == TypParametru.Wybor;
    public bool JestPojemnosc => Typ == TypParametru.Pojemnosc;
    public bool JestTakNie => Typ == TypParametru.TakNie;
    public bool JestData => Typ == TypParametru.Data;

    [ObservableProperty] private string? _tekst;
    [ObservableProperty] private decimal? _liczba;
    [ObservableProperty] private decimal? _pojemnosc;
    [ObservableProperty] private string _pojemnoscJednostka = "GB";
    [ObservableProperty] private bool? _tak;            // null = nie ustawiono
    [ObservableProperty] private DateTime? _data;
    [ObservableProperty] private OpcjaParametru? _opcja;

    public ParametrWartoscViewModel(WartoscRow row, IEnumerable<OpcjaParametru> wszystkieOpcje)
    {
        ParametrId = row.ParametrId;
        Nazwa = row.Nazwa;
        Typ = row.Typ;
        Jednostka = row.Jednostka;
        Opcje = wszystkieOpcje.Where(o => o.ParametrId == row.ParametrId).ToList();

        Tekst = row.Tekst;
        Liczba = row.Liczba;
        Tak = row.Bool;
        Data = row.Data?.ToDateTime(TimeOnly.MinValue);
        Opcja = Opcje.FirstOrDefault(o => o.Id == row.OpcjaId);

        if (row.Bajty is { } bajty)
        {
            var (ilosc, jednostka) = ZBajtow(bajty);
            Pojemnosc = ilosc;
            PojemnoscJednostka = jednostka;
        }
    }

    /// <summary>Wybiera największą jednostkę, w której wartość dalej jest całkowita (bez utraty precyzji).</summary>
    private static (decimal, string) ZBajtow(long bajty)
    {
        if (bajty == 0) return (0, "B");
        decimal v = bajty;
        var idx = 0;
        while (idx < Jednostki.Length - 1 && v % 1024 == 0)
        {
            v /= 1024;
            idx++;
        }
        return (v, Jednostki[idx]);
    }

    /// <summary>Zamienia stan pola na wiersz do zapisu; wypełniona jest tylko kolumna zgodna z typem.</summary>
    public WartoscRow ToRow()
    {
        var row = new WartoscRow(ParametrId, Nazwa, Typ, Jednostka, null, null, null, null, null, null);

        return Typ switch
        {
            TypParametru.Tekst => string.IsNullOrWhiteSpace(Tekst) ? row : row with { Tekst = Tekst.Trim() },
            TypParametru.Liczba => row with { Liczba = Liczba },
            TypParametru.Pojemnosc => Pojemnosc is { } p
                ? row with { Bajty = (long)(p * (1L << (10 * Math.Max(0, Array.IndexOf<string>(Jednostki, PojemnoscJednostka))))) }
                : row,
            TypParametru.TakNie => row with { Bool = Tak },
            TypParametru.Data => row with { Data = Data is { } d ? DateOnly.FromDateTime(d) : null },
            TypParametru.Wybor => row with { OpcjaId = Opcja?.Id },
            _ => row
        };
    }
}