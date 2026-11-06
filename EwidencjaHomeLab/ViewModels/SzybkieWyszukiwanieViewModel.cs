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

    /// <summary>Wywoływane po wybraniu wyniku (kliknięcie albo Enter).</summary>
    public event Action<WynikWyszukiwania>? Wybrano;

    [ObservableProperty] private string _tekst = "";
    [ObservableProperty] private bool _otwarte;
    [ObservableProperty] private WynikWyszukiwania? _wybrany;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PokazKomunikat))]
    private string _komunikat = "";

    public bool PokazKomunikat => !string.IsNullOrEmpty(Komunikat);

    public SzybkieWyszukiwanieViewModel(InwentarzRepository repo) => _repo = repo;

    partial void OnTekstChanged(string value) => _ = SzukajAsync(value);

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

    public void Zamknij() => Otwarte = false;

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
            var wyniki = await _repo.SzukajSzybkoAsync(tekst, ct);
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