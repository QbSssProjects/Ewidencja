using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Własne parametry, ich typy, opcje list rozwijanych, typ raportu opcji statusu i dozwolone jednostki.</summary>
public partial class DefinicjeViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;

    public ObservableCollection<DefinicjaParametru> Lista { get; } = new();
    public ObservableCollection<OpcjaParametru> Opcje { get; } = new();
    public ObservableCollection<JednostkaParametru> JednostkiParametru { get; } = new();
    public ObservableCollection<Jednostka> Katalog { get; } = new();
    public ObservableCollection<Pozycja> Typy { get; } = new();
    public ObservableCollection<Pozycja> TypyRaportuStatusu { get; } = new();

    public event Action? Zmieniono;

    [ObservableProperty] private string _nowaNazwa = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NowyTypWybor))]
    [NotifyPropertyChangedFor(nameof(NowyTypPozycja))]
    private TypParametru _nowyTyp = TypParametru.Tekst;

    /// <summary>Nowa lista rozwijana domyślnie jest multi-choice; można to odznaczyć przy tworzeniu.</summary>
    [ObservableProperty] private bool _nowyWielokrotny = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpcjeWidoczne))]
    [NotifyPropertyChangedFor(nameof(JednostkiWidoczne))]
    [NotifyPropertyChangedFor(nameof(TypRaportuWidoczny))]
    [NotifyPropertyChangedFor(nameof(ZmianaWyboruWidoczna))]
    [NotifyPropertyChangedFor(nameof(PrzelacznikWyboruTekst))]
    private DefinicjaParametru? _wybrana;

    [ObservableProperty] private string _nowaOpcja = "";
    [ObservableProperty] private OpcjaParametru? _wybranaOpcja;
    [ObservableProperty] private Pozycja? _typRaportuOpcji = TypyRaportu.DlaStatusu[^1]; // "Zmiana statusu"
    [ObservableProperty] private Jednostka? _wybranaZKatalogu;
    [ObservableProperty] private JednostkaParametru? _wybranaJednostkaParametru;

    public bool OpcjeWidoczne => Wybrana?.Typ == TypParametru.Wybor;
    public bool JednostkiWidoczne => Wybrana?.Typ == TypParametru.Liczba;
    public bool TypRaportuWidoczny => Wybrana?.Rola == "status";
    public bool NowyTypWybor => NowyTyp == TypParametru.Wybor;

    /// <summary>Przełącznik multi-choice dotyczy zwykłych list; Status jest zawsze pojedynczy.</summary>
    public bool ZmianaWyboruWidoczna => Wybrana is { Typ: TypParametru.Wybor, Rola: null };

    public string PrzelacznikWyboruTekst => Wybrana?.Wielokrotny == true
        ? Loc.T("toggle_to_single")
        : Loc.T("toggle_to_multi");

    public DefinicjeViewModel(InwentarzRepository repo)
    {
        _repo = repo;
        OdswiezEtykiety();
    }

    /// <summary>Typ nowego parametru jako pozycja listy z przetłumaczoną nazwą (ComboBox wiąże ten element).</summary>
    public Pozycja? NowyTypPozycja
    {
        get => Typy.FirstOrDefault(p => p.Kod == NowyTyp.ToDb());
        set
        {
            if (value is not null) NowyTyp = TypParametruExt.FromDb(value.Kod);
        }
    }

    public object Definicje { get; }

    /// <summary>Buduje listy typów w aktualnym języku, zachowując zaznaczone pozycje (wołane też po zmianie języka).</summary>
    public void OdswiezEtykiety()
    {
        var kodTypu = NowyTyp.ToDb();
        var kodRaportu = TypRaportuOpcji?.Kod ?? "status";

        Typy.Clear();
        foreach (var t in Enum.GetValues<TypParametru>())
            Typy.Add(new Pozycja(t.ToDb(), Loc.T("ptype_" + t.ToDb())));

        TypyRaportuStatusu.Clear();
        foreach (var p in TypyRaportu.DlaStatusu)
            TypyRaportuStatusu.Add(p);

        OnPropertyChanged(nameof(NowyTypPozycja));
        TypRaportuOpcji = TypyRaportuStatusu.FirstOrDefault(p => p.Kod == kodRaportu) ?? TypyRaportuStatusu[^1];
        OnPropertyChanged(nameof(PrzelacznikWyboruTekst));
    }

    partial void OnWybranaChanged(DefinicjaParametru? value)
    {
        _ = LadujSzczegolyAsync();
    }

    private Task LadujSzczegolyAsync()
    {
        return RunAsync(async () =>
        {
            var def = Wybrana;

            var opcje = def is null
                ? new List<OpcjaParametru>()
                : (await _repo.OpcjeAsync()).Where(o => o.ParametrId == def.Id).ToList();

            var jednostki = def is null
                ? new List<JednostkaParametru>()
                : (await _repo.JednostkiParametrowAsync()).Where(j => j.ParametrId == def.Id).ToList();

            Opcje.Clear();
            foreach (var o in opcje) Opcje.Add(o);

            JednostkiParametru.Clear();
            foreach (var j in jednostki) JednostkiParametru.Add(j);
        });
    }

    public Task OdswiezAsync(long? wybierzId = null)
    {
        return RunAsync(async () =>
        {
            var definicje = await _repo.DefinicjeAsync();
            var katalog = await _repo.JednostkiAsync();

            Lista.Clear();
            foreach (var d in definicje) Lista.Add(d);

            Katalog.Clear();
            foreach (var j in katalog) Katalog.Add(j);

            Wybrana = wybierzId is null ? null : Lista.FirstOrDefault(d => d.Id == wybierzId);
            await LadujSzczegolyAsync();
        });
    }

    /// <summary>Po zmianie katalogu jednostek (zakładka Jednostki).</summary>
    public Task OdswiezKatalogAsync()
    {
        return RunAsync(async () =>
        {
            var katalog = await _repo.JednostkiAsync();

            Katalog.Clear();
            foreach (var j in katalog) Katalog.Add(j);
        });
    }

    [RelayCommand]
    private Task Odswiez()
    {
        return OdswiezAsync(Wybrana?.Id);
    }

    [RelayCommand]
    private Task Dodaj()
    {
        return RunAsync(async () =>
        {
            if (string.IsNullOrWhiteSpace(NowaNazwa))
            {
                Status = Loc.T("st_enter_param_name");
                return;
            }

            await _repo.DodajDefinicjeAsync(NowaNazwa.Trim(), NowyTyp, NowyWielokrotny);
            NowaNazwa = "";
            await OdswiezAsync();
            Zmieniono?.Invoke();
            Status = Loc.T("st_param_added");
        });
    }

    [RelayCommand]
    private Task Usun()
    {
        return RunAsync(async () =>
        {
            if (Wybrana is null) return;

            if (Wybrana.Rola is not null)
            {
                Status = Loc.T("st_builtin_nodelete");
                return;
            }

            // ON DELETE RESTRICT: baza nie pozwoli usunąć parametru, który ma wartości.
            await _repo.UsunDefinicjeAsync(Wybrana.Id);
            await OdswiezAsync();
            Zmieniono?.Invoke();
            Status = Loc.T("st_def_deleted");
        });
    }

    // ----- opcje list rozwijanych -----

    [RelayCommand]
    private Task DodajOpcje()
    {
        return RunAsync(async () =>
        {
            if (Wybrana is null || Wybrana.Typ != TypParametru.Wybor || string.IsNullOrWhiteSpace(NowaOpcja)) return;

            // typ raportu ma sens tylko dla opcji parametru Status
            var typRaportu = Wybrana.Rola == "status" ? TypRaportuOpcji?.Kod ?? "status" : null;

            await _repo.DodajOpcjeAsync(Wybrana.Id, NowaOpcja.Trim(), typRaportu);
            NowaOpcja = "";
            await LadujSzczegolyAsync();
            Zmieniono?.Invoke();
        });
    }

    [RelayCommand]
    private Task UsunOpcje()
    {
        return RunAsync(async () =>
        {
            if (WybranaOpcja is null) return;

            await _repo.UsunOpcjeAsync(WybranaOpcja.Id);
            await LadujSzczegolyAsync();
            Zmieniono?.Invoke();
        });
    }

    /// <summary>Przełącza listę między wyborem pojedynczym a wielokrotnym (multi-choice).</summary>
    [RelayCommand]
    private Task PrzelaczWielokrotny()
    {
        return RunAsync(async () =>
        {
            if (Wybrana is not { Typ: TypParametru.Wybor, Rola: null } def) return;

            var zmieniono = await _repo.ZmienWielokrotnyAsync(def.Id, !def.Wielokrotny);
            if (zmieniono == 0)
            {
                Status = Loc.T("st_cant_single");
                return;
            }

            await OdswiezAsync(def.Id);
            Zmieniono?.Invoke();
            Status = def.Wielokrotny ? Loc.T("st_list_single") : Loc.T("st_list_multi");
        });
    }

    /// <summary>Zmienia, jaki raport wywołuje zmiana statusu na zaznaczoną opcję.</summary>
    [RelayCommand]
    private Task UstawTypOpcji()
    {
        return RunAsync(async () =>
        {
            if (Wybrana is not { Rola: "status" } || WybranaOpcja is null || TypRaportuOpcji is null) return;

            await _repo.UstawTypOpcjiAsync(WybranaOpcja.Id, TypRaportuOpcji.Kod);
            await LadujSzczegolyAsync();
            Zmieniono?.Invoke();
        });
    }

    // ----- jednostki parametru -----

    [RelayCommand]
    private Task DodajJednostke()
    {
        return RunAsync(async () =>
        {
            if (Wybrana is not { Typ: TypParametru.Liczba } def || WybranaZKatalogu is null) return;

            await _repo.DodajJednostkeParametruAsync(def.Id, WybranaZKatalogu.Id);
            await OdswiezAsync(def.Id);
            Zmieniono?.Invoke();
        });
    }

    [RelayCommand]
    private Task UsunJednostke()
    {
        return RunAsync(async () =>
        {
            if (Wybrana is null || WybranaJednostkaParametru is null) return;

            var id = Wybrana.Id;
            await _repo.UsunJednostkeParametruAsync(id, WybranaJednostkaParametru.JednostkaId);
            await OdswiezAsync(id);
            Zmieniono?.Invoke();
        });
    }

    [RelayCommand]
    private Task UstawDomyslna()
    {
        return RunAsync(async () =>
        {
            if (Wybrana is null || WybranaJednostkaParametru is null) return;

            var id = Wybrana.Id;
            await _repo.UstawDomyslnaJednostkeAsync(id, WybranaJednostkaParametru.JednostkaId);
            await OdswiezAsync(id);
            Zmieniono?.Invoke();
        });
    }
}