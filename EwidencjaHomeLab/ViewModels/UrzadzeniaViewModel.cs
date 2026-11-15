using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Extensions.UI;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.ViewModels;

public partial class UrzadzeniaViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly RejestrZmian _rejestr;
    private bool _wypelnianie; // true, gdy formularz jest wypełniany programowo (nie przez użytkownika)

    
    /// <summary>Przyciski dodane przez rozszerzenia (rejestr + dwa miejsca: obok „Generuj PDF” i na pasku nad tabelą).</summary>
    public ExtensionActions Akcje { get; } = new();

    public ObservableCollection<ActionButtonViewModel> PrzyciskiRaportu { get; } = new();
    public ObservableCollection<ActionButtonViewModel> PrzyciskiPaska { get; } = new();

    /// <summary>Uruchamia akcję rozszerzenia dla (przycisk, id zaznaczonego urządzenia); ustawia ją okno główne.</summary>
    public Func<ActionButton, string?, Task>? UruchomAkcje { get; set; }
    
    public ObservableCollection<Urzadzenie> Lista { get; } = new();
    public ObservableCollection<Zestaw> ZestawyDoWyboru { get; } = new();
    public ObservableCollection<RodzajUrzadzenia> RodzajeDoWyboru { get; } = new();
    public ParametryEditorViewModel Parametry { get; }
    public object Urzadzenia { get; }
    /// <summary>Siatka urządzeń: kolumny aplikacji + kolumny dodane przez rozszerzenia.</summary>
    public ExtensionGrid Siatka { get; } = new("devices");

    /// <summary>Wiersze siatki: niezmienne migawki urządzeń (rozszerzenia widzą tylko je).</summary>
    public ObservableCollection<GridRow> Wiersze { get; } = new();

    [ObservableProperty] private GridRow? _wybranyWiersz;
    

    public event Action? Zmieniono;

    [ObservableProperty] private Urzadzenie? _wybrane;
    [ObservableProperty] private string _nazwa = "";
    [ObservableProperty] private string _producent = "";
    [ObservableProperty] private string _model = "";
    [ObservableProperty] private string _numerSeryjny = "";
    [ObservableProperty] private Zestaw? _wybranyZestaw = Zestaw.Brak;
    [ObservableProperty] private RodzajUrzadzenia? _wybranyRodzaj = RodzajUrzadzenia.Brak;
    
    public UrzadzeniaViewModel(InwentarzRepository repo, RejestrZmian rejestr)
    {
        
        _repo = repo;
        _rejestr = rejestr;
        Parametry = new ParametryEditorViewModel(repo, rejestr, dlaUrzadzenia: true);
        Siatka.AddAppColumn("id", "lbl_id", 110, 1000, w => w.Id);
        Siatka.AddAppColumn("nazwa", "lbl_name", 170, 1100, w => w.Tekst("nazwa"));
        Siatka.AddAppColumn("rodzaj", "lbl_kind", 100, 1200, w => w.Tekst("rodzaj_nazwa"));
        Akcje.Changed += PrzebudujPrzyciski;
    }
    
    private void PrzebudujPrzyciski()
    {
        PrzyciskiRaportu.Clear();
        PrzyciskiPaska.Clear();

        foreach (var przycisk in Akcje.Buttons)
        {
            var vm = new ActionButtonViewModel(przycisk, UruchomAkcjeAsync);
            vm.Refresh(Wybrane is not null);
            (przycisk.Placement == ActionPlacements.DevicesReport ? PrzyciskiRaportu : PrzyciskiPaska).Add(vm);
        }
    }

// id zaznaczonego urządzenia jest brane w chwili kliknięcia
    private Task UruchomAkcjeAsync(ActionButton przycisk) => UruchomAkcje?.Invoke(przycisk, Wybrane?.Id) ?? Task.CompletedTask;
    

    partial void OnWybranyWierszChanged(GridRow? value)
    {
        Wybrane = value is null ? null : Lista.FirstOrDefault(u => u.Id == value.Id);
    }
    
    partial void OnWybraneChanged(Urzadzenie? value)
    {
        Wypelnij(value);
        _ = Parametry.WczytajAsync(value?.Id, value?.RodzajId);
        foreach (var przycisk in PrzyciskiRaportu.Concat(PrzyciskiPaska)) przycisk.Refresh(value is not null);
    }

    /// <summary>Zmiana rodzaju w formularzu od razu przefiltrowuje listę parametrów (zapisane wartości zostają).</summary>
    partial void OnWybranyRodzajChanged(RodzajUrzadzenia? value)
    {
        if (_wypelnianie || Wybrane is null) return;

        _ = Parametry.WczytajAsync(Wybrane.Id, value is { Id: > 0 } ? value.Id : null);
    }

    private void Wypelnij(Urzadzenie? u)
    {
        _wypelnianie = true;
        try
        {
            Nazwa = u?.Nazwa ?? "";
            Producent = u?.Producent ?? "";
            Model = u?.Model ?? "";
            NumerSeryjny = u?.NumerSeryjny ?? "";
            WybranyZestaw = ZestawyDoWyboru.FirstOrDefault(z => z.Id == (u?.ZestawId ?? "")) ?? Zestaw.Brak;
            WybranyRodzaj = RodzajeDoWyboru.FirstOrDefault(r => r.Id == (u?.RodzajId ?? 0)) ?? RodzajUrzadzenia.Brak;
        }
        finally
        {
            _wypelnianie = false;
        }
    }

    public Task OdswiezAsync(string? wybierzId = null) => RunAsync(async () =>
    {
        var zestawy = await _repo.ZestawyAsync();
        var rodzaje = await _repo.RodzajeAsync(zWbudowanymi: false);
        var urzadzenia = await _repo.UrzadzeniaAsync();

        _wypelnianie = true; // czyszczenie list resetuje listy rozwijane, nie chcemy wtedy przeładowywać parametrów
        try
        {
            ZestawyDoWyboru.Clear();
            ZestawyDoWyboru.Add(Zestaw.Brak);
            foreach (var z in zestawy) ZestawyDoWyboru.Add(z);

            RodzajeDoWyboru.Clear();
            RodzajeDoWyboru.Add(RodzajUrzadzenia.Brak);
            foreach (var r in rodzaje) RodzajeDoWyboru.Add(r);

            Lista.Clear();
            foreach (var u in urzadzenia) Lista.Add(u);
            Wiersze.Clear();
            foreach (var u in urzadzenia) Wiersze.Add(GridRow.FromDevice(u));
            
        }
        finally
        {
            _wypelnianie = false;
        }

        Wybrane = wybierzId is null ? null : Lista.FirstOrDefault(u => u.Id == wybierzId);
        Wypelnij(Wybrane); // gdy zaznaczenie się nie zmieniło, formularz i tak odświeżamy
        Siatka.SetRows(Wiersze.ToList()); // migawka dla bramy rozszerzeń
        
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

    private string? EtykietaZestawu(string? id) =>
        id is null ? null : ZestawyDoWyboru.FirstOrDefault(z => z.Id == id)?.Etykieta ?? id;

    private string? NazwaRodzaju(long? id) =>
        id is null ? null : RodzajeDoWyboru.FirstOrDefault(r => r.Id == id)?.Nazwa;

    /// <summary>Lista zmian pól formularza względem stanu sprzed zapisu.</summary>
    private List<Zmiana> Roznice(Urzadzenie stare, string? zestawId, long? rodzajId)
    {
        var zmiany = new List<Zmiana>();

        void Porownaj(string pole, string? stara, string? nowa)
        {
            if (Nz(stara) != Nz(nowa))
                zmiany.Add(new Zmiana(pole, Nz(stara), Nz(nowa)));
        }

        Porownaj(Loc.T("lbl_name"), stare.Nazwa, Nazwa);
        Porownaj(Loc.T("lbl_kind"), stare.RodzajNazwa, NazwaRodzaju(rodzajId));
        Porownaj(Loc.T("lbl_vendor"), stare.Producent, Producent);
        Porownaj(Loc.T("lbl_model"), stare.Model, Model);
        Porownaj(Loc.T("lbl_serial"), stare.NumerSeryjny, NumerSeryjny);
        Porownaj(Loc.T("lbl_set"), EtykietaZestawu(stare.ZestawId), EtykietaZestawu(zestawId));

        return zmiany;
    }

    [RelayCommand]
    private Task Zapisz() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(Nazwa))
        {
            Status = Loc.T("st_enter_device_name");
            return;
        }

        var zestawId = WybranyZestaw is { Id.Length: > 0 } z ? z.Id : null;
        long? rodzajId = WybranyRodzaj is { Id: > 0 } r ? r.Id : null;

        var poprzedni = Wybrane; // stan sprzed zapisu; null przy nowym urządzeniu
        var zmiany = poprzedni is null ? new List<Zmiana>() : Roznice(poprzedni, zestawId, rodzajId);

        string id;
        if (poprzedni is null)
        {
            id = await _repo.DodajUrzadzenieAsync(
                Nazwa.Trim(), Nz(Producent), Nz(Model), Nz(NumerSeryjny), zestawId, rodzajId);
        }
        else
        {
            id = poprzedni.Id;
            await _repo.ZapiszUrzadzenieAsync(
                id, Nazwa.Trim(), Nz(Producent), Nz(Model), Nz(NumerSeryjny), zestawId, rodzajId);
        }

        await OdswiezAsync(id);
        Zmieniono?.Invoke();

        var info = await _rejestr.ZglosAsync(id, "zmiana", zmiany);
        Status = info ?? Loc.T("st_saved", id);
    });

    [RelayCommand]
    private Task Usun() => RunAsync(async () =>
    {
        if (Wybrane is null) return;

        var id = Wybrane.Id;
        await _repo.UsunUrzadzenieAsync(id);
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = Loc.T("st_deleted", id);
    });
}