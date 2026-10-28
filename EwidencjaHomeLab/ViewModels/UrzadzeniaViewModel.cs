using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.ViewModels;

public partial class UrzadzeniaViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;

    public ObservableCollection<Urzadzenie> Lista { get; } = new();
    public ObservableCollection<Zestaw> ZestawyDoWyboru { get; } = new();
    public EwidencjaHomeLab.ViewModels.ParametryEditorViewModel Parametry { get; }

    public event Action? Zmieniono;

    [ObservableProperty] private Urzadzenie? _wybrane;
    [ObservableProperty] private string _nazwa = "";
    [ObservableProperty] private string _producent = "";
    [ObservableProperty] private string _model = "";
    [ObservableProperty] private string _numerSeryjny = "";
    [ObservableProperty] private Zestaw? _wybranyZestaw = Zestaw.Brak;

    public UrzadzeniaViewModel(InwentarzRepository repo)
    {
        _repo = repo;
        Parametry = new EwidencjaHomeLab.ViewModels.ParametryEditorViewModel(repo, dlaUrzadzenia: true);
    }

    partial void OnWybraneChanged(Urzadzenie? value)
    {
        Wypelnij(value);
        _ = Parametry.WczytajAsync(value?.Id);
    }

    private void Wypelnij(Urzadzenie? u)
    {
        Nazwa = u?.Nazwa ?? "";
        Producent = u?.Producent ?? "";
        Model = u?.Model ?? "";
        NumerSeryjny = u?.NumerSeryjny ?? "";
        WybranyZestaw = ZestawyDoWyboru.FirstOrDefault(z => z.Id == (u?.ZestawId ?? "")) ?? Zestaw.Brak;
    }

    public Task OdswiezAsync(string? wybierzId = null) => RunAsync(async () =>
    {
        var zestawy = await _repo.ZestawyAsync();
        var urzadzenia = await _repo.UrzadzeniaAsync();

        ZestawyDoWyboru.Clear();
        ZestawyDoWyboru.Add(Zestaw.Brak);
        foreach (var z in zestawy) ZestawyDoWyboru.Add(z);

        Lista.Clear();
        foreach (var u in urzadzenia) Lista.Add(u);

        Wybrane = wybierzId is null ? null : Lista.FirstOrDefault(u => u.Id == wybierzId);
        Wypelnij(Wybrane); // gdy zaznaczenie się nie zmieniło, formularz i tak odświeżamy
    });

    [RelayCommand]
    private Task Odswiez() => OdswiezAsync(Wybrane?.Id);

    [RelayCommand]
    private void Nowy()
    {
        Wybrane = null;
        Wypelnij(null);
        Status = "";
    }

    [RelayCommand]
    private Task Zapisz() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(Nazwa))
        {
            Status = "Podaj nazwę urządzenia.";
            return;
        }

        var zestawId = WybranyZestaw is { Id.Length: > 0 } z ? z.Id : null;
        string id;

        if (Wybrane is null)
        {
            id = await _repo.DodajUrzadzenieAsync(
                Nazwa.Trim(), Nz(Producent), Nz(Model), Nz(NumerSeryjny), zestawId);
        }
        else
        {
            id = Wybrane.Id;
            await _repo.ZapiszUrzadzenieAsync(
                id, Nazwa.Trim(), Nz(Producent), Nz(Model), Nz(NumerSeryjny), zestawId);
        }

        await OdswiezAsync(id);
        Zmieniono?.Invoke();
        Status = $"Zapisano {id}.";
    });

    [RelayCommand]
    private Task Usun() => RunAsync(async () =>
    {
        if (Wybrane is null) return;

        var id = Wybrane.Id;
        await _repo.UsunUrzadzenieAsync(id);
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = $"Usunięto {id}.";
    });
}