using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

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

    /// <summary>Dodatkowe źródło wyników: dane rozszerzeń (ustawia widok główny po utworzeniu menedżera rozszerzeń).</summary>
    public Func<DefinicjaWyszukiwania, CancellationToken, Task<List<WynikWyszukiwania>>>? Rozszerzenia { get; set; }


    /// <summary>Okno ma się zamknąć; argument to wybrany wynik albo null.</summary>
    public event Action<WynikWyszukiwania?>? ZamknijOkno;

    [ObservableProperty] private int _zakresIndeks; // 0 = wszystko, 1 = urządzenia, 2 = zestawy
    [ObservableProperty] private int _lacznikIndeks; // 0 = AND, 1 = OR
    [ObservableProperty] private WynikWyszukiwania? _wybranyWynik;
    [ObservableProperty] private ZapisaneWyszukiwanie? _wybraneZapisane;
    [ObservableProperty] private string _nazwaZapisu = "";

    public WyszukiwanieViewModel(InwentarzRepository repo)
    {
        _repo = repo;
    }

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

    private KryteriumViewModel Nowe(Kryterium? k = null)
    {
        return new KryteriumViewModel(_definicje, _opcje, UsunKryterium, k);
    }

    private void UsunKryterium(KryteriumViewModel k)
    {
        Kryteria.Remove(k);
    }

    /// <summary>Awaria rozszerzeń nie może zasłonić wyników z rdzenia, więc błąd zamienia się tu w pustą listę.</summary>
    private async Task<List<WynikWyszukiwania>> SzukajWRozszerzeniachAsync(DefinicjaWyszukiwania def)
    {
        if (Rozszerzenia is null) return new List<WynikWyszukiwania>();

        try
        {
            return await Rozszerzenia(def, CancellationToken.None);
        }
        catch (Exception)
        {
            return new List<WynikWyszukiwania>();
        }
    }


    private DefinicjaWyszukiwania DoDefinicji()
    {
        return new DefinicjaWyszukiwania
        {
            Zakres = (ZakresWyszukiwania)ZakresIndeks,
            Wszystkie = LacznikIndeks == 0,
            Kryteria = Kryteria.Select(k => k.DoModelu()).ToList()
        };
    }

    private void Zastosuj(DefinicjaWyszukiwania def)
    {
        ZakresIndeks = (int)def.Zakres;
        LacznikIndeks = def.Wszystkie ? 0 : 1;

        Kryteria.Clear();
        foreach (var k in def.Kryteria) Kryteria.Add(Nowe(k));
        if (Kryteria.Count == 0) Kryteria.Add(Nowe());
    }

    private Task OdswiezZapisaneAsync()
    {
        return RunAsync(async () =>
        {
            var lista = await _repo.ZapisaneAsync();

            Zapisane.Clear();
            foreach (var z in lista) Zapisane.Add(z);
        });
    }

    public void OtworzWybrany()
    {
        if (WybranyWynik is null)
        {
            Status = Loc.T("st_select_result");
            return;
        }

        ZamknijOkno?.Invoke(WybranyWynik);
    }

    [RelayCommand]
    private void DodajKryterium()
    {
        Kryteria.Add(Nowe());
    }

    [RelayCommand]
    private void Wyczysc()
    {
        Kryteria.Clear();
        Kryteria.Add(Nowe());
        Wyniki.Clear();
        Status = "";
    }

    [RelayCommand]
    private Task Szukaj()
    {
        return RunAsync(async () =>
        {
            Status = Loc.T("st_searching");
            var def = DoDefinicji();
            var rdzen = _repo.SzukajAsync(def, CancellationToken.None);
            var rozszerzenia = SzukajWRozszerzeniachAsync(def);
            await Task.WhenAll(rdzen, rozszerzenia);

            var wyniki = (await rdzen).Concat(await rozszerzenia)
                .OrderBy(w => w.Nazwa, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(w => w.Id, StringComparer.Ordinal)
                .Take(500)
                .ToList();

            Wyniki.Clear();
            foreach (var w in wyniki) Wyniki.Add(w);

            Status = wyniki.Count switch
            {
                0 => Loc.T("st_no_results"),
                >= 500 => Loc.T("st_first_500"),
                _ => Loc.T("st_found", wyniki.Count)
            };
        });
    }

    [RelayCommand]
    private Task Zapisz()
    {
        return RunAsync(async () =>
        {
            var nazwa = NazwaZapisu.Trim();
            if (nazwa.Length == 0)
            {
                Status = Loc.T("st_enter_search_name");
                return;
            }

            await _repo.ZapiszWyszukiwanieAsync(nazwa, DoDefinicji().ToJson());
            await OdswiezZapisaneAsync();
            WybraneZapisane = Zapisane.FirstOrDefault(z => z.Nazwa == nazwa);
            Status = Loc.T("st_search_saved", nazwa);
        });
    }

    [RelayCommand]
    private async Task WczytajZapisane()
    {
        if (WybraneZapisane is null)
        {
            Status = Loc.T("st_pick_saved");
            return;
        }

        try
        {
            Zastosuj(DefinicjaWyszukiwania.FromJson(WybraneZapisane.Json));
        }
        catch (Exception ex)
        {
            Status = Loc.T("st_search_load_fail", ex.Message);
            return;
        }

        await Szukaj();
    }

    [RelayCommand]
    private Task UsunZapisane()
    {
        return RunAsync(async () =>
        {
            if (WybraneZapisane is null) return;

            var nazwa = WybraneZapisane.Nazwa;
            await _repo.UsunWyszukiwanieAsync(WybraneZapisane.Id);
            await OdswiezZapisaneAsync();
            Status = Loc.T("st_search_deleted", nazwa);
        });
    }

    [RelayCommand]
    private void Pokaz()
    {
        OtworzWybrany();
    }

    [RelayCommand]
    private void Anuluj()
    {
        ZamknijOkno?.Invoke(null);
    }
}