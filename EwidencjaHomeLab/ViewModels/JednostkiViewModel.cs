using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Katalog jednostek. Do parametrów przypisuje się je w zakładce "Definicje parametrów".</summary>
public partial class JednostkiViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;

    public ObservableCollection<Jednostka> Lista { get; } = new();
    public object Jednostki { get; }

    public event Action? Zmieniono;

    [ObservableProperty] private Jednostka? _wybrana;
    [ObservableProperty] private string _nowySymbol = "";
    [ObservableProperty] private string _nowaNazwa = "";
    [ObservableProperty] private string _nowaGrupa = "";
    [ObservableProperty] private string _nowyMnoznik = "1";

    public JednostkiViewModel(InwentarzRepository repo) => _repo = repo;

    public Task OdswiezAsync() => RunAsync(async () =>
    {
        var lista = await _repo.JednostkiAsync();

        Lista.Clear();
        foreach (var j in lista) Lista.Add(j);
    });

    [RelayCommand]
    private Task Odswiez() => OdswiezAsync();

    [RelayCommand]
    private Task Dodaj() => RunAsync(async () =>
    {
        var symbol = NowySymbol.Trim();
        if (symbol.Length == 0)
        {
            Status = "Podaj symbol jednostki.";
            return;
        }

        if (!decimal.TryParse(NowyMnoznik.Trim().Replace(',', '.'), NumberStyles.Float,
                CultureInfo.InvariantCulture, out var mnoznik) || mnoznik <= 0)
        {
            Status = "Mnożnik musi być liczbą większą od zera.";
            return;
        }

        await _repo.DodajJednostkeAsync(symbol, Nz(NowaNazwa), Nz(NowaGrupa), mnoznik);
        NowySymbol = "";
        NowaNazwa = "";
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = $"Dodano jednostkę {symbol}.";
    });

    [RelayCommand]
    private Task Usun() => RunAsync(async () =>
    {
        if (Wybrana is null) return;

        var symbol = Wybrana.Symbol;
        await _repo.UsunJednostkeAsync(Wybrana.Id); // baza nie pozwoli usunąć jednostki przypisanej do parametru
        await OdswiezAsync();
        Zmieniono?.Invoke();
        Status = $"Usunięto jednostkę {symbol}.";
    });
}