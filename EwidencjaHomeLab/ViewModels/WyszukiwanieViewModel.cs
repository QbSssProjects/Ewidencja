using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Okno zaawansowane: kryteria, wyniki i zapisane wyszukiwania. Jedna instancja żyje przez cały czas działania aplikacji.</summary>
public partial class WyszukiwanieViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private List<DefinicjaParametru> _definicje = new();
    private List<OpcjaParametru> _opcje = new();

    public ObservableCollection<KryteriumViewModel> Kryteria { get; } = new();
    public ObservableCollection<WynikWyszukiwania> Wyniki { get; } = new();
    public ObservableCollection<ZapisaneWyszukiwanie> Zapisane { get; } = new();

    /// <summary>Okno ma się zamknąć; argument to wybrany wynik albo null.</summary>
    public event Action<WynikWyszukiwania?>? ZamknijOkno;

    [ObservableProperty] private int _zakresIndeks;   // 0 = wszystko, 1 = urządzenia, 2 = zestawy
    [ObservableProperty] private int _lacznikIndeks;  // 0 = AND, 1 = OR
    [ObservableProperty] private WynikWyszukiwania? _wybranyWynik;
    [ObservableProperty] private ZapisaneWyszukiwanie? _wybraneZapisane;
    [ObservableProperty] private string _nazwaZapisu = "";

    public WyszukiwanieViewModel(InwentarzRepository repo) => _repo = repo;

    /// <summary>Wywoływane przy każdym otwarciu okna: odświeża definicje parametrów i zapisane wyszukiwania.</summary>
    public async Task WczytajAsync()
    {
        await RunAsync(async () =>
        {
            _definicje = await _repo.DefinicjeAsync();
            _opcje = await _repo.OpcjeAsync();
        });

        if (Kryteria.Count == 0) Kryteria.Add(Nowe());
        await OdswiezZapisaneAsync();
    }

    private KryteriumViewModel Nowe(Kryterium? k = null) => new(_definicje, _opcje, UsunKryterium, k);

    private void UsunKryterium(KryteriumViewModel k) => Kryteria.Remove(k);

    private DefinicjaWyszukiwania DoDefinicji() => new()
    {
        Zakres = (ZakresWyszukiwania)ZakresIndeks,
        Wszystkie = LacznikIndeks == 0,
        Kryteria = Kryteria.Select(k => k.DoModelu()).ToList()
    };

    private void Zastosuj(DefinicjaWyszukiwania def)
    {
        ZakresIndeks = (int)def.Zakres;
        LacznikIndeks = def.Wszystkie ? 0 : 1;

        Kryteria.Clear();
        foreach (var k in def.Kryteria) Kryteria.Add(Nowe(k));
        if (Kryteria.Count == 0) Kryteria.Add(Nowe());
    }

    private Task OdswiezZapisaneAsync() => RunAsync(async () =>
    {
        var lista = await _repo.ZapisaneAsync();

        Zapisane.Clear();
        foreach (var z in lista) Zapisane.Add(z);
    });

    public void OtworzWybrany()
    {
        if (WybranyWynik is null)
        {
            Status = "Zaznacz wynik na liście.";
            return;
        }

        ZamknijOkno?.Invoke(WybranyWynik);
    }

    [RelayCommand]
    private void DodajKryterium() => Kryteria.Add(Nowe());

    [RelayCommand]
    private void Wyczysc()
    {
        Kryteria.Clear();
        Kryteria.Add(Nowe());
        Wyniki.Clear();
        Status = "";
    }

    [RelayCommand]
    private Task Szukaj() => RunAsync(async () =>
    {
        Status = "Szukam…";
        var wyniki = await _repo.SzukajAsync(DoDefinicji(), CancellationToken.None);

        Wyniki.Clear();
        foreach (var w in wyniki) Wyniki.Add(w);

        Status = wyniki.Count switch
        {
            0 => "Brak wyników.",
            >= 500 => "Pokazano pierwsze 500 wyników, zawęź kryteria.",
            _ => $"Znaleziono: {wyniki.Count}."
        };
    });

    [RelayCommand]
    private Task Zapisz() => RunAsync(async () =>
    {
        var nazwa = NazwaZapisu.Trim();
        if (nazwa.Length == 0)
        {
            Status = "Podaj nazwę wyszukiwania.";
            return;
        }

        await _repo.ZapiszWyszukiwanieAsync(nazwa, DoDefinicji().ToJson());
        await OdswiezZapisaneAsync();
        WybraneZapisane = Zapisane.FirstOrDefault(z => z.Nazwa == nazwa);
        Status = $"Zapisano wyszukiwanie „{nazwa}”.";
    });

    [RelayCommand]
    private async Task WczytajZapisane()
    {
        if (WybraneZapisane is null)
        {
            Status = "Wybierz zapisane wyszukiwanie z listy.";
            return;
        }

        try
        {
            Zastosuj(DefinicjaWyszukiwania.FromJson(WybraneZapisane.Json));
        }
        catch (Exception ex)
        {
            Status = $"Nie można wczytać wyszukiwania: {ex.Message}";
            return;
        }

        await Szukaj();
    }

    [RelayCommand]
    private Task UsunZapisane() => RunAsync(async () =>
    {
        if (WybraneZapisane is null) return;

        var nazwa = WybraneZapisane.Nazwa;
        await _repo.UsunWyszukiwanieAsync(WybraneZapisane.Id);
        await OdswiezZapisaneAsync();
        Status = $"Usunięto wyszukiwanie „{nazwa}”.";
    });

    [RelayCommand]
    private void Pokaz() => OtworzWybrany();

    [RelayCommand]
    private void Anuluj() => ZamknijOkno?.Invoke(null);
}