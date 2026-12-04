using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.ViewModels;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Edytor parametrów współdzielony przez zakładki Urządzenia i Zestawy.</summary>
public partial class ParametryEditorViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly RejestrZmian _rejestr;
    private readonly bool _dlaUrzadzenia;
    private string? _obiektId;
    private long? _rodzajId;
    private int _wersja;
    private List<OpcjaParametru> _opcje = new();
    private List<JednostkaParametru> _jednostki = new();

    public ObservableCollection<ParametrWartoscViewModel> Pola { get; } = new();

    public ParametryEditorViewModel(InwentarzRepository repo, RejestrZmian rejestr, bool dlaUrzadzenia)
    {
        _repo = repo;
        _rejestr = rejestr;
        _dlaUrzadzenia = dlaUrzadzenia;
    }

    public Task PrzeladujAsync()
    {
        return WczytajAsync(_obiektId, _rodzajId);
    }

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

            _opcje = opcje;
            _jednostki = jednostki;

            foreach (var w in wiersze)
                Pola.Add(new ParametrWartoscViewModel(w, opcje, jednostki));
        });
    }

    [RelayCommand]
    private Task Zapisz()
    {
        return RunAsync(async () =>
        {
            if (_obiektId is null)
            {
                Status = Loc.T("st_save_object_first");
                return;
            }

            var id = _obiektId;
            var wiersze = Pola.Select(p => p.ToRow()).ToList();

            // różnica między stanem z bazy a tym, co wpisano (lista zmian raportu)
            var zmiany = new List<Zmiana>();
            foreach (var p in Pola)
            {
                var stara = Formatowanie.Wartosc(p.Oryginal, _opcje, _jednostki);
                var nowa = Formatowanie.Wartosc(p.ToRow(), _opcje, _jednostki);

                if (stara != nowa)
                    zmiany.Add(new Zmiana(p.Nazwa, stara == "—" ? null : stara, nowa == "—" ? null : nowa));
            }

            // typ raportu: jeśli zmienił się Status, decyduje typ przypisany nowej opcji (naprawa, scrap...),
            // w przeciwnym razie to zwykła zmiana danych
            var typ = "zmiana";
            var statusPole = Pola.FirstOrDefault(p => p.Rola == "status");
            if (statusPole is not null)
            {
                var nowaOpcjaId = statusPole.ToRow().OpcjaId;
                if (nowaOpcjaId != statusPole.Oryginal.OpcjaId)
                    typ = _opcje.FirstOrDefault(o => o.Id == nowaOpcjaId)?.TypRaportu ?? "status";
            }

            await _repo.ZapiszWartosciAsync(id, _dlaUrzadzenia, wiersze);
            await WczytajAsync(id, _rodzajId); // stan z bazy do kolejnych porównań

            var info = await _rejestr.ZglosAsync(id, typ, zmiany);
            Status = info ?? Loc.T("st_params_saved");
        });
    }
}