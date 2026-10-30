using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Jeden wiersz listy zaznaczeń: czy parametr należy do rodzaju.</summary>
public partial class ParametrPrzypisanieViewModel : ObservableObject
{
    public long ParametrId { get; }
    public string Etykieta { get; }

    [ObservableProperty] private bool _przypisany;

    public ParametrPrzypisanieViewModel(long parametrId, string etykieta, bool przypisany)
    {
        ParametrId = parametrId;
        Etykieta = etykieta;
        Przypisany = przypisany;
    }
}

/// <summary>Rodzaje urządzeń (RAM, GPU, zasilacz…), wbudowany rodzaj "Zestawy" i dobór parametrów do rodzaju.</summary>
public partial class RodzajeViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private int _wersja;

    public ObservableCollection<RodzajUrzadzenia> Lista { get; } = new();
    public ObservableCollection<ParametrPrzypisanieViewModel> Parametry { get; } = new();

    public event Action? Zmieniono;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NazwaZablokowana))]
    [NotifyPropertyChangedFor(nameof(MoznaUsunac))]
    private RodzajUrzadzenia? _wybrany;

    [ObservableProperty] private string _nazwa = "";

    /// <summary>Wbudowany rodzaj "Zestawy": nazwy nie zmienisz i nie usuniesz go, ale możesz dobierać parametry.</summary>
    public bool NazwaZablokowana => Wybrany is { Wbudowany: true };
    public bool MoznaUsunac => Wybrany is { Wbudowany: false };

    public RodzajeViewModel(InwentarzRepository repo) => _repo = repo;

    partial void OnWybranyChanged(RodzajUrzadzenia? value)
    {
        Nazwa = value?.Nazwa ?? "";
        _ = LadujParametryAsync(value?.Id);
    }

    /// <summary>Po dodaniu/usunięciu definicji parametru lista zaznaczeń musi się odświeżyć.</summary>
    public Task PrzeladujParametryAsync() => LadujParametryAsync(Wybrany?.Id);

    private Task LadujParametryAsync(long? rodzajId) => RunAsync(async () =>
    {
        var wersja = ++_wersja;
        var definicje = await _repo.DefinicjeAsync();
        var przypisane = rodzajId is { } id ? await _repo.ParametryRodzajuAsync(id) : new HashSet<long>();

        if (wersja != _wersja) return;

        Parametry.Clear();

        // parametr wbudowany (Status) jest zawsze włączony, więc nie ma go na liście zaznaczeń
        foreach (var d in definicje.Where(d => d.Rola is null))
            Parametry.Add(new ParametrPrzypisanieViewModel(d.Id, d.Etykieta, przypisane.Contains(d.Id)));
    });

    public Task OdswiezAsync(long? wybierzId = null) => RunAsync(async () =>
    {
        var rodzaje = await _repo.RodzajeAsync();

        Lista.Clear();
        foreach (var r in rodzaje) Lista.Add(r);

        Wybrany = wybierzId is null ? null : Lista.FirstOrDefault(r => r.Id == wybierzId);
        await LadujParametryAsync(Wybrany?.Id);
    });

    [RelayCommand]
    private Task Odswiez() => OdswiezAsync(Wybrany?.Id);

    [RelayCommand]
    private void Nowy()
    {
        Wybrany = null;
        Nazwa = "";
        Status = "";
        _ = LadujParametryAsync(null);
    }

    [RelayCommand]
    private Task Zapisz() => RunAsync(async () =>
    {
        var wbudowany = Wybrany is { Wbudowany: true };
        var nazwa = wbudowany ? Wybrany!.Nazwa : Nazwa.Trim();

        if (nazwa.Length == 0)
        {
            Status = "Podaj nazwę rodzaju.";
            return;
        }

        long id;
        if (Wybrany is null)
        {
            id = await _repo.DodajRodzajAsync(nazwa);
        }
        else
        {
            id = Wybrany.Id;
            if (!wbudowany) await _repo.ZmienRodzajAsync(id, nazwa); // wbudowanemu zmieniamy tylko parametry
        }

        var zaznaczone = Parametry.Where(p => p.Przypisany).Select(p => p.ParametrId).ToList();
        await _repo.UstawParametryRodzajuAsync(id, zaznaczone);

        await OdswiezAsync(id);
        Zmieniono?.Invoke();
        Status = $"Zapisano rodzaj „{nazwa}”.";
    });

    [RelayCommand]
    private Task Usun() => RunAsync(async () =>
    {
        if (Wybrany is not { Wbudowany: false } rodzaj) return;

        await _repo.UsunRodzajAsync(rodzaj.Id); // urządzenia zostają, tracą tylko rodzaj
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = $"Usunięto rodzaj „{rodzaj.Nazwa}”.";
    });
}