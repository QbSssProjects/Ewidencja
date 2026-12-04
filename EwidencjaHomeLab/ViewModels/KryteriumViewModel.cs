using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

public sealed record PoleItem(PoleWyszukiwania Pole, string Klucz)
{
    public string Etykieta => Loc.T(Klucz);

    public override string ToString()
    {
        return Etykieta;
    }
}

public sealed record OperatorItem(OperatorWyszukiwania Wartosc, string Klucz)
{
    public string Etykieta => Loc.T(Klucz);

    public override string ToString()
    {
        return Etykieta;
    }
}

/// <summary>Jeden wiersz kryterium. Edytor wartości i lista operatorów zależą od typu wybranego pola/parametru.</summary>
public partial class KryteriumViewModel : ObservableObject
{
    public Loc L => Loc.Instance;

    public static readonly PoleItem[] WszystkiePola =
    {
        new(PoleWyszukiwania.Id, "lbl_id"),
        new(PoleWyszukiwania.Nazwa, "lbl_name"),
        new(PoleWyszukiwania.Producent, "lbl_vendor"),
        new(PoleWyszukiwania.Model, "lbl_model"),
        new(PoleWyszukiwania.NumerSeryjny, "lbl_serial"),
        new(PoleWyszukiwania.Opis, "field_desc_sets"),
        new(PoleWyszukiwania.Parametr, "field_param")
    };

    private readonly IReadOnlyList<OpcjaParametru> _wszystkieOpcje;

    public IReadOnlyList<DefinicjaParametru> Parametry { get; }
    public ObservableCollection<OperatorItem> Operatory { get; } = new();
    public ObservableCollection<OpcjaParametru> Opcje { get; } = new();
    public string[] Jednostki => ParametrWartoscViewModel.Jednostki;
    public RelayCommand UsunCommand { get; }

    [ObservableProperty] private PoleItem _pole = WszystkiePola[1]; // Nazwa
    [ObservableProperty] private DefinicjaParametru? _parametr;
    [ObservableProperty] private OperatorItem? _operator;
    [ObservableProperty] private string _tekst = "";
    [ObservableProperty] private decimal? _liczba;
    [ObservableProperty] private string _jednostka = "GB";
    [ObservableProperty] private OpcjaParametru? _opcja;
    [ObservableProperty] private bool _tak = true;
    [ObservableProperty] private DateTime? _data = DateTime.Today;

    public bool JestParametr => Pole.Pole == PoleWyszukiwania.Parametr;

    public TypParametru EfektywnyTyp =>
        JestParametr && Parametr is { } p ? p.Typ : TypParametru.Tekst;

    public bool JestTekst => EfektywnyTyp == TypParametru.Tekst;
    public bool JestLiczba => EfektywnyTyp == TypParametru.Liczba;
    public bool JestPojemnosc => EfektywnyTyp == TypParametru.Pojemnosc;
    public bool JestWybor => EfektywnyTyp == TypParametru.Wybor;
    public bool JestTakNie => EfektywnyTyp == TypParametru.TakNie;
    public bool JestData => EfektywnyTyp == TypParametru.Data;

    public KryteriumViewModel(
        IReadOnlyList<DefinicjaParametru> parametry,
        IReadOnlyList<OpcjaParametru> opcje,
        Action<KryteriumViewModel> usun,
        Kryterium? k = null)
    {
        Parametry = parametry;
        _wszystkieOpcje = opcje;
        UsunCommand = new RelayCommand(() => usun(this));

        ZmienionoTyp();
        if (k is null) return;

        // kolejność ma znaczenie: najpierw pole i parametr (ustalają typ i operatory), potem reszta
        Pole = WszystkiePola.First(p => p.Pole == k.Pole);
        if (k.ParametrId is { } id)
            Parametr = Parametry.FirstOrDefault(p => p.Id == id);

        Operator = Operatory.FirstOrDefault(o => o.Wartosc == k.Operator) ?? Operatory[0];
        Jednostka = k.Jednostka;

        switch (EfektywnyTyp)
        {
            case TypParametru.Liczba:
            case TypParametru.Pojemnosc:
                Liczba = decimal.TryParse(k.Wartosc, NumberStyles.Any, CultureInfo.InvariantCulture, out var d)
                    ? d
                    : null;
                break;
            case TypParametru.Wybor:
                Opcja = Opcje.FirstOrDefault(o => o.Id.ToString() == k.Wartosc);
                break;
            case TypParametru.TakNie:
                Tak = k.Wartosc == "true";
                break;
            case TypParametru.Data:
                Data = DateTime.TryParseExact(k.Wartosc, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var dt)
                    ? dt
                    : null;
                break;
            default:
                Tekst = k.Wartosc;
                break;
        }
    }

    partial void OnPoleChanged(PoleItem value)
    {
        ZmienionoTyp();
    }

    partial void OnParametrChanged(DefinicjaParametru? value)
    {
        ZmienionoTyp();
    }

    private void ZmienionoTyp()
    {
        OnPropertyChanged(nameof(JestParametr));
        OnPropertyChanged(nameof(JestTekst));
        OnPropertyChanged(nameof(JestLiczba));
        OnPropertyChanged(nameof(JestPojemnosc));
        OnPropertyChanged(nameof(JestWybor));
        OnPropertyChanged(nameof(JestTakNie));
        OnPropertyChanged(nameof(JestData));

        var poprzedni = Operator?.Wartosc;
        Operatory.Clear();
        foreach (var o in OperatoryDla(EfektywnyTyp)) Operatory.Add(o);
        Operator = Operatory.FirstOrDefault(o => o.Wartosc == poprzedni) ?? Operatory[0];

        Opcje.Clear();
        if (JestParametr && Parametr is { Typ: TypParametru.Wybor } p)
            foreach (var o in _wszystkieOpcje.Where(x => x.ParametrId == p.Id))
                Opcje.Add(o);
        Opcja = Opcje.FirstOrDefault();
    }

    private static OperatorItem Op(OperatorWyszukiwania o, string klucz)
    {
        return new OperatorItem(o, klucz);
    }

    private static OperatorItem[] OperatoryDla(TypParametru typ)
    {
        return typ switch
        {
            TypParametru.Liczba or TypParametru.Pojemnosc => new[]
            {
                Op(OperatorWyszukiwania.Rowna, "op_eq"),
                Op(OperatorWyszukiwania.Wieksze, "op_gt"),
                Op(OperatorWyszukiwania.WiekszeRowne, "op_ge"),
                Op(OperatorWyszukiwania.Mniejsze, "op_lt"),
                Op(OperatorWyszukiwania.MniejszeRowne, "op_le")
            },
            TypParametru.Data => new[]
            {
                Op(OperatorWyszukiwania.Rowna, "op_exact"),
                Op(OperatorWyszukiwania.Wieksze, "op_after"),
                Op(OperatorWyszukiwania.Mniejsze, "op_before")
            },
            TypParametru.Wybor or TypParametru.TakNie => new[]
            {
                Op(OperatorWyszukiwania.Rowna, "op_is")
            },
            _ => new[]
            {
                Op(OperatorWyszukiwania.Zawiera, "op_contains"),
                Op(OperatorWyszukiwania.Rowna, "op_equals")
            }
        };
    }

    public Kryterium DoModelu()
    {
        var typ = EfektywnyTyp;

        return new Kryterium
        {
            Pole = Pole.Pole,
            ParametrId = JestParametr ? Parametr?.Id : null,
            ParametrTyp = typ,
            Operator = Operator?.Wartosc ?? OperatorWyszukiwania.Zawiera,
            Jednostka = Jednostka,
            Wartosc = typ switch
            {
                TypParametru.Liczba or TypParametru.Pojemnosc => Liczba?.ToString(CultureInfo.InvariantCulture) ?? "",
                TypParametru.Wybor => Opcja?.Id.ToString() ?? "",
                TypParametru.TakNie => Tak ? "true" : "false",
                TypParametru.Data => (Data ?? DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                _ => Tekst
            }
        };
    }
}