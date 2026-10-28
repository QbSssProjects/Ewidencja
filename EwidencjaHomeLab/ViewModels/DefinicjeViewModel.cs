using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Tworzenie własnych parametrów, ich typów oraz opcji list rozwijanych.</summary>
public partial class DefinicjeViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;

    public ObservableCollection<DefinicjaParametru> Lista { get; } = new();
    public ObservableCollection<OpcjaParametru> Opcje { get; } = new();
    public TypParametru[] Typy { get; } = Enum.GetValues<TypParametru>();

    public event Action? Zmieniono;

    [ObservableProperty] private string _nowaNazwa = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JednostkaWidoczna))]
    private TypParametru _nowyTyp = TypParametru.Tekst;

    [ObservableProperty] private string _nowaJednostka = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OpcjeWidoczne))]
    private DefinicjaParametru? _wybrana;

    [ObservableProperty] private string _nowaOpcja = "";
    [ObservableProperty] private OpcjaParametru? _wybranaOpcja;

    public bool JednostkaWidoczna => NowyTyp == TypParametru.Liczba;
    public bool OpcjeWidoczne => Wybrana?.Typ == TypParametru.Wybor;

    public DefinicjeViewModel(InwentarzRepository repo) => _repo = repo;

    partial void OnWybranaChanged(DefinicjaParametru? value) => _ = LadujOpcjeAsync();

    private Task LadujOpcjeAsync() => RunAsync(async () =>
    {
        var def = Wybrana;
        var opcje = def is null
            ? new List<OpcjaParametru>()
            : (await _repo.OpcjeAsync()).Where(o => o.ParametrId == def.Id).ToList();

        Opcje.Clear();
        foreach (var o in opcje) Opcje.Add(o);
    });

    public Task OdswiezAsync() => RunAsync(async () =>
    {
        var definicje = await _repo.DefinicjeAsync();

        Lista.Clear();
        foreach (var d in definicje) Lista.Add(d);
    });

    [RelayCommand]
    private Task Odswiez() => OdswiezAsync();

    [RelayCommand]
    private Task Dodaj() => RunAsync(async () =>
    {
        if (string.IsNullOrWhiteSpace(NowaNazwa))
        {
            Status = "Podaj nazwę parametru.";
            return;
        }

        await _repo.DodajDefinicjeAsync(NowaNazwa.Trim(), NowyTyp, Nz(NowaJednostka));
        NowaNazwa = "";
        NowaJednostka = "";
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = "Dodano definicję parametru.";
    });

    [RelayCommand]
    private Task Usun() => RunAsync(async () =>
    {
        if (Wybrana is null) return;

        // ON DELETE RESTRICT: baza nie pozwoli usunąć parametru, który ma wartości.
        await _repo.UsunDefinicjeAsync(Wybrana.Id);
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = "Usunięto definicję.";
    });

    [RelayCommand]
    private Task DodajOpcje() => RunAsync(async () =>
    {
        if (Wybrana is null || Wybrana.Typ != TypParametru.Wybor || string.IsNullOrWhiteSpace(NowaOpcja)) return;

        await _repo.DodajOpcjeAsync(Wybrana.Id, NowaOpcja.Trim());
        NowaOpcja = "";
        await LadujOpcjeAsync();
        Zmieniono?.Invoke();
    });

    [RelayCommand]
    private Task UsunOpcje() => RunAsync(async () =>
    {
        if (WybranaOpcja is null) return;

        await _repo.UsunOpcjeAsync(WybranaOpcja.Id);
        await LadujOpcjeAsync();
        Zmieniono?.Invoke();
    });
}