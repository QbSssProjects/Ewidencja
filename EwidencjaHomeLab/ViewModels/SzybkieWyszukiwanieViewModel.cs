using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Pole wyszukiwania na górnym pasku: po 250 ms od ostatniego znaku, z anulowaniem starych zapytań.</summary>
public partial class SzybkieWyszukiwanieViewModel : ObservableObject
{
    private readonly InwentarzRepository _repo;
    private CancellationTokenSource? _cts;

    public ObservableCollection<WynikWyszukiwania> Wyniki { get; } = new();


    /// <summary>
    /// Dodatkowe źródło wyników: dane rozszerzeń. Ustawia widok główny po utworzeniu menedżera rozszerzeń;
    /// bez niego wyszukiwanie obejmuje tylko urządzenia i zestawy.
    /// </summary>
    public Func<string, CancellationToken, Task<List<WynikWyszukiwania>>>? Rozszerzenia { get; set; }


    /// <summary>Wywoływane po wybraniu wyniku (kliknięcie albo Enter).</summary>
    public event Action<WynikWyszukiwania>? Wybrano;

    [ObservableProperty] private string _tekst = "";
    [ObservableProperty] private bool _otwarte;
    [ObservableProperty] private WynikWyszukiwania? _wybrany;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(PokazKomunikat))]
    private string _komunikat = "";

    public bool PokazKomunikat => !string.IsNullOrEmpty(Komunikat);

    public SzybkieWyszukiwanieViewModel(InwentarzRepository repo)
    {
        _repo = repo;
    }

    /// <summary>Awaria rozszerzeń nie może zasłonić wyników z rdzenia, więc błąd zamienia się tu w pustą listę.</summary>
    private async Task<List<WynikWyszukiwania>> SzukajWRozszerzeniachAsync(string tekst, CancellationToken ct)
    {
        if (Rozszerzenia is null) return new List<WynikWyszukiwania>();

        try
        {
            return await Rozszerzenia(tekst, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return new List<WynikWyszukiwania>();
        }
    }

    private static List<WynikWyszukiwania> Polacz(List<WynikWyszukiwania> rdzen, List<WynikWyszukiwania> rozszerzenia)
    {
        return rozszerzenia.Count == 0
            ? rdzen
            : rdzen.Concat(rozszerzenia)
                .OrderBy(w => w.Ranga)
                .ThenBy(w => w.Nazwa, StringComparer.CurrentCultureIgnoreCase)
                .Take(50)
                .ToList();
    }


    partial void OnTekstChanged(string value)
    {
        _ = SzukajAsync(value);
    }

    partial void OnWybranyChanged(WynikWyszukiwania? value)
    {
        if (value is null) return;

        Otwarte = false;
        Wybrano?.Invoke(value);
        Wybrany = null;
    }

    public void WybierzPierwszy()
    {
        if (Wyniki.Count > 0) Wybrany = Wyniki[0];
    }

    public void Zamknij()
    {
        Otwarte = false;
    }

    private async Task SzukajAsync(string tekst)
    {
        var stary = _cts;
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        stary?.Cancel();
        stary?.Dispose();

        if (string.IsNullOrWhiteSpace(tekst))
        {
            Wyniki.Clear();
            Komunikat = "";
            Otwarte = false;
            return;
        }

        try
        {
            await Task.Delay(250, ct); // debounce
            // rdzeń i rozszerzenia szukają równolegle; wyniki łączy trafność (ID równe frazie, potem nazwa, potem reszta)
            var rdzen = _repo.SzukajSzybkoAsync(tekst, ct);
            var rozszerzenia = SzukajWRozszerzeniachAsync(tekst, ct);
            await Task.WhenAll(rdzen, rozszerzenia);
            var wyniki = Polacz(await rdzen, await rozszerzenia);
            ct.ThrowIfCancellationRequested();

            Wyniki.Clear();
            foreach (var w in wyniki) Wyniki.Add(w);
            Komunikat = wyniki.Count == 0 ? Loc.T("st_no_results") : "";
            Otwarte = true;
        }
        catch (OperationCanceledException)
        {
            // nowsze zapytanie wyprzedziło to
        }
        catch (Exception ex)
        {
            if (ct.IsCancellationRequested) return;

            Wyniki.Clear();
            Komunikat = ex.Message;
            Otwarte = true;
        }
    }
}