using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Edytor parametrów współdzielony przez zakładki Urządzenia i Zestawy.</summary>
public partial class ParametryEditorViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly bool _dlaUrzadzenia;
    private string? _obiektId;
    private long? _rodzajId;
    private int _wersja;

    public ObservableCollection<ParametrWartoscViewModel> Pola { get; } = new();

    public ParametryEditorViewModel(InwentarzRepository repo, bool dlaUrzadzenia)
    {
        _repo = repo;
        _dlaUrzadzenia = dlaUrzadzenia;
    }

    public Task PrzeladujAsync() => WczytajAsync(_obiektId, _rodzajId);

    /// <summary>rodzajId zawęża listę do parametrów rodzaju (null = pokaż wszystkie).</summary>
    public async Task WczytajAsync(string? obiektId, long? rodzajId = null)
    {
        _obiektId = obiektId;
        _rodzajId = rodzajId;
        var wersja = ++_wersja;

        Pola.Clear();
        Status = "";
        if (obiektId is null) return;

        await RunAsync(async () =>
        {
            var opcje = await _repo.OpcjeAsync();
            var jednostki = await _repo.JednostkiParametrowAsync();
            var wiersze = await _repo.WartosciAsync(obiektId, _dlaUrzadzenia, rodzajId);

            if (wersja != _wersja) return; // w międzyczasie wystartowało nowsze wczytanie

            foreach (var w in wiersze)
                Pola.Add(new ParametrWartoscViewModel(w, opcje, jednostki));
        });
    }

    [RelayCommand]
    private Task Zapisz()
    {
        if (_obiektId is null)
        {
            Status = "Najpierw zapisz obiekt, potem uzupełnij parametry.";
            return Task.CompletedTask;
        }

        var id = _obiektId;
        var wiersze = Pola.Select(p => p.ToRow()).ToList();
        return RunAsync(() => _repo.ZapiszWartosciAsync(id, _dlaUrzadzenia, wiersze), "Parametry zapisane.");
    }
}