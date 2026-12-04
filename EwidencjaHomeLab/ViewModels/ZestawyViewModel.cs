using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

public partial class ZestawyViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly RejestrZmian _rejestr;
    private long? _rodzajZestawuId; // wbudowany rodzaj "Zestawy" określa, jakie parametry mają zestawy

    public ObservableCollection<Zestaw> Lista { get; } = new();
    public ObservableCollection<Urzadzenie> Czlonkowie { get; } = new();
    public ParametryEditorViewModel Parametry { get; }
    public object Zestawy { get; }

    public event Action? Zmieniono;

    [ObservableProperty] private Zestaw? _wybrany;
    [ObservableProperty] private string _nazwa = "";
    [ObservableProperty] private string _opis = "";

    public ZestawyViewModel(InwentarzRepository repo, RejestrZmian rejestr)
    {
        _repo = repo;
        _rejestr = rejestr;
        Parametry = new ParametryEditorViewModel(repo, rejestr, false);
    }

    partial void OnWybranyChanged(Zestaw? value)
    {
        Wypelnij(value);
        _ = LadujZaleznoscAsync(value?.Id);
    }

    private void Wypelnij(Zestaw? z)
    {
        Nazwa = z?.Nazwa ?? "";
        Opis = z?.Opis ?? "";
    }

    private async Task LadujZaleznoscAsync(string? id)
    {
        await Parametry.WczytajAsync(id, _rodzajZestawuId);
        await OdswiezCzlonkowAsync();
    }

    /// <summary>Lista urządzeń przypisanych do zaznaczonego zestawu.</summary>
    public Task OdswiezCzlonkowAsync()
    {
        return RunAsync(async () =>
        {
            var id = Wybrany?.Id;
            var lista = id is null ? new List<Urzadzenie>() : await _repo.UrzadzeniaAsync(id);

            Czlonkowie.Clear();
            foreach (var u in lista) Czlonkowie.Add(u);
        });
    }

    public Task OdswiezAsync(string? wybierzId = null)
    {
        return RunAsync(async () =>
        {
            var zestawy = await _repo.ZestawyAsync();
            _rodzajZestawuId = await _repo.RodzajZestawuIdAsync();

            Lista.Clear();
            foreach (var z in zestawy) Lista.Add(z);

            Wybrany = wybierzId is null ? null : Lista.FirstOrDefault(z => z.Id == wybierzId);
            Wypelnij(Wybrany);
        });
    }

    [RelayCommand]
    private Task Odswiez()
    {
        return OdswiezAsync(Wybrany?.Id);
    }

    [RelayCommand]
    private void Nowy()
    {
        Wybrany = null;
        Wypelnij(null);
        Status = "";
    }

    [RelayCommand]
    private Task Zapisz()
    {
        return RunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(Nazwa))
            {
                Status = Loc.T("st_enter_set_name");
                return;
            }

            var poprzedni = Wybrany; // stan sprzed zapisu; null przy nowym zestawie
            var zmiany = new List<Zmiana>();
            if (poprzedni is not null)
            {
                if (poprzedni.Nazwa != Nazwa.Trim())
                    zmiany.Add(new Zmiana(Loc.T("lbl_name"), poprzedni.Nazwa, Nazwa.Trim()));

                if (Nz(poprzedni.Opis) != Nz(Opis))
                    zmiany.Add(new Zmiana(Loc.T("lbl_desc"), Nz(poprzedni.Opis), Nz(Opis)));
            }

            string id;
            if (poprzedni is null)
            {
                id = await _repo.DodajZestawAsync(Nazwa.Trim(), Nz(Opis));
            }
            else
            {
                id = poprzedni.Id;
                await _repo.ZapiszZestawAsync(id, Nazwa.Trim(), Nz(Opis));
            }

            await OdswiezAsync(id);
            Zmieniono?.Invoke();

            var info = await _rejestr.ZglosAsync(id, "zmiana", zmiany);
            Status = info ?? Loc.T("st_saved", id);
        });
    }

    [RelayCommand]
    private Task Usun()
    {
        return RunAsync(async () =>
        {
            if (Wybrany is null) return;

            var id = Wybrany.Id;
            await _repo.UsunZestawAsync(id); // urządzenia zostają, ich zestaw_id -> NULL
            await OdswiezAsync();
            Zmieniono?.Invoke();
            Status = Loc.T("st_deleted", id);
        });
    }
}