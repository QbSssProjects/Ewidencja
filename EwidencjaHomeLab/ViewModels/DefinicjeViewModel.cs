using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Własne parametry, ich typy, opcje list rozwijanych, typ raportu opcji statusu i dozwolone jednostki.</summary>
public partial class DefinicjeViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;

    public ObservableCollection<DefinicjaParametru> Lista { get; } = new();
    public ObservableCollection<OpcjaParametru> Opcje { get; } = new();
    public ObservableCollection<JednostkaParametru> JednostkiParametru { get; } = new();
    public ObservableCollection<Jednostka> Katalog { get; } = new();
    public TypParametru[] Typy { get; } = Enum.GetValues<TypParametru>();
    public Pozycja[] TypyRaportuStatusu => TypyRaportu.DlaStatusu;

    public event Action? Zmieniono;

    [ObservableProperty] private string _nowaNazwa = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NowyTypWybor))]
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
        ? "Zmień na wybór pojedynczy"
        : "Zmień na wybór wielokrotny (multi-choice)";

    public DefinicjeViewModel(InwentarzRepository repo) => _repo = repo;

    partial void OnWybranaChanged(DefinicjaParametru? value) => _ = LadujSzczegolyAsync();

    private Task LadujSzczegolyAsync() => RunAsync(async () =>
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

    public Task OdswiezAsync(long? wybierzId = null) => RunAsync(async () =>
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

    /// <summary>Po zmianie katalogu jednostek (zakładka Jednostki).</summary>
    public Task OdswiezKatalogAsync() => RunAsync(async () =>
    {
        var katalog = await _repo.JednostkiAsync();

        Katalog.Clear();
        foreach (var j in katalog) Katalog.Add(j);
    });

    [RelayCommand]
    private Task Odswiez() => OdswiezAsync(Wybrana?.Id);

    [RelayCommand]
    private Task Dodaj() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(NowaNazwa))
        {
            Status = "Podaj nazwę parametru.";
            return;
        }

        await _repo.DodajDefinicjeAsync(NowaNazwa.Trim(), NowyTyp, NowyWielokrotny);
        NowaNazwa = "";
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = "Dodano definicję parametru.";
    });

    [RelayCommand]
    private Task Usun() => RunAsync(async () =>
    {
        if (Wybrana is null) return;

        if (Wybrana.Rola is not null)
        {
            Status = "Parametru wbudowanego nie można usunąć.";
            return;
        }

        // ON DELETE RESTRICT: baza nie pozwoli usunąć parametru, który ma wartości.
        await _repo.UsunDefinicjeAsync(Wybrana.Id);
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = "Usunięto definicję.";
    });

    // ----- opcje list rozwijanych -----

    [RelayCommand]
    private Task DodajOpcje() => RunAsync(async () =>
    {
        if (Wybrana is null || Wybrana.Typ != TypParametru.Wybor || string.IsNullOrWhiteSpace(NowaOpcja)) return;

        // typ raportu ma sens tylko dla opcji parametru Status
        var typRaportu = Wybrana.Rola == "status" ? TypRaportuOpcji?.Kod ?? "status" : null;

        await _repo.DodajOpcjeAsync(Wybrana.Id, NowaOpcja.Trim(), typRaportu);
        NowaOpcja = "";
        await LadujSzczegolyAsync();
        Zmieniono?.Invoke();
    });

    [RelayCommand]
    private Task UsunOpcje() => RunAsync(async () =>
    {
        if (WybranaOpcja is null) return;

        await _repo.UsunOpcjeAsync(WybranaOpcja.Id);
        await LadujSzczegolyAsync();
        Zmieniono?.Invoke();
    });

    /// <summary>Przełącza listę między wyborem pojedynczym a wielokrotnym (multi-choice).</summary>
    [RelayCommand]
    private Task PrzelaczWielokrotny() => RunAsync(async () =>
    {
        if (Wybrana is not { Typ: TypParametru.Wybor, Rola: null } def) return;

        var zmieniono = await _repo.ZmienWielokrotnyAsync(def.Id, !def.Wielokrotny);
        if (zmieniono == 0)
        {
            Status = "Nie można przełączyć na wybór pojedynczy: niektóre obiekty mają już zaznaczonych kilka opcji tego parametru.";
            return;
        }

        await OdswiezAsync(def.Id);
        Zmieniono?.Invoke();
        Status = def.Wielokrotny ? "Lista jest teraz pojedynczego wyboru." : "Lista jest teraz multi-choice.";
    });

    /// <summary>Zmienia, jaki raport wywołuje zmiana statusu na zaznaczoną opcję.</summary>
    [RelayCommand]
    private Task UstawTypOpcji() => RunAsync(async () =>
    {
        if (Wybrana is not { Rola: "status" } || WybranaOpcja is null || TypRaportuOpcji is null) return;

        await _repo.UstawTypOpcjiAsync(WybranaOpcja.Id, TypRaportuOpcji.Kod);
        await LadujSzczegolyAsync();
        Zmieniono?.Invoke();
    });

    // ----- jednostki parametru -----

    [RelayCommand]
    private Task DodajJednostke() => RunAsync(async () =>
    {
        if (Wybrana is not { Typ: TypParametru.Liczba } def || WybranaZKatalogu is null) return;

        await _repo.DodajJednostkeParametruAsync(def.Id, WybranaZKatalogu.Id);
        await OdswiezAsync(def.Id);
        Zmieniono?.Invoke();
    });

    [RelayCommand]
    private Task UsunJednostke() => RunAsync(async () =>
    {
        if (Wybrana is null || WybranaJednostkaParametru is null) return;

        var id = Wybrana.Id;
        await _repo.UsunJednostkeParametruAsync(id, WybranaJednostkaParametru.JednostkaId);
        await OdswiezAsync(id);
        Zmieniono?.Invoke();
    });

    [RelayCommand]
    private Task UstawDomyslna() => RunAsync(async () =>
    {
        if (Wybrana is null || WybranaJednostkaParametru is null) return;

        var id = Wybrana.Id;
        await _repo.UstawDomyslnaJednostkeAsync(id, WybranaJednostkaParametru.JednostkaId);
        await OdswiezAsync(id);
        Zmieniono?.Invoke();
    });
}