using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Edytor parametrów współdzielony przez zakładki Urządzenia i Zestawy.</summary>
public partial class ParametryEditorViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly bool _dlaUrzadzenia;
    private string? _obiektId;

    public ObservableCollection<EwidencjaHomeLab.ViewModels.ParametrWartoscViewModel> Pola { get; } = new();

    public ParametryEditorViewModel(InwentarzRepository repo, bool dlaUrzadzenia)
    {
        _repo = repo;
        _dlaUrzadzenia = dlaUrzadzenia;
    }

    public Task PrzeladujAsync() => WczytajAsync(_obiektId);

    public async Task WczytajAsync(string? obiektId)
    {
        _obiektId = obiektId;
        Pola.Clear();
        Status = "";
        if (obiektId is null) return;

        await RunAsync(async () =>
        {
            var opcje = await _repo.OpcjeAsync();
            var wiersze = await _repo.WartosciAsync(obiektId, _dlaUrzadzenia);
            foreach (var w in wiersze)
                Pola.Add(new EwidencjaHomeLab.ViewModels.ParametrWartoscViewModel(w, opcje));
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