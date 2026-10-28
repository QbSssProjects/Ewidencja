using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Settings;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.ViewModels;

public sealed class MainWindowViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly DbSettingsStore _store;

    public UrzadzeniaViewModel Urzadzenia { get; }
    public ZestawyViewModel Zestawy { get; }
    public EwidencjaHomeLab.ViewModels.DefinicjeViewModel Definicje { get; }

    public DbSettings Ustawienia { get; private set; } = new();

    /// <summary>true, gdy udało się nawiązać połączenie z bazą.</summary>
    public bool Skonfigurowane => _repo.JestSkonfigurowane;

    /// <summary>Zakończenie startowego łączenia; okno czeka na nie, zanim zdecyduje, czy pokazać ustawienia.</summary>
    public Task Inicjalizacja { get; }

    public MainWindowViewModel(InwentarzRepository repo, DbSettingsStore store)
    {
        _repo = repo;
        _store = store;

        Urzadzenia = new UrzadzeniaViewModel(repo);
        Zestawy = new ZestawyViewModel(repo);
        Definicje = new EwidencjaHomeLab.ViewModels.DefinicjeViewModel(repo);

        // Zmiana definicji parametrów -> edytory parametrów muszą zobaczyć nowe pola.
        Definicje.Zmieniono += () =>
        {
            _ = Urzadzenia.Parametry.PrzeladujAsync();
            _ = Zestawy.Parametry.PrzeladujAsync();
        };

        // Zmiana zestawów -> lista wyboru zestawu w urządzeniach.
        Zestawy.Zmieniono += () => _ = Urzadzenia.OdswiezAsync(Urzadzenia.Wybrane?.Id);

        // Zmiana urządzeń -> lista członków zaznaczonego zestawu.
        Urzadzenia.Zmieniono += () => _ = Zestawy.OdswiezCzlonkowAsync();

        Inicjalizacja = InicjalizujAsync();
    }

    private async Task InicjalizujAsync()
    {
        Ustawienia = _store.Load();

        if (!Ustawienia.MoznaPolaczycAutomatycznie)
        {
            Status = "Brak połączenia z bazą. Skonfiguruj: Plik → Ustawienia bazy danych.";
            return;
        }

        await PolaczAsync(Ustawienia);
    }

    /// <summary>Wywoływane po zatwierdzeniu okna ustawień: zapisuje plik i łączy się z nową bazą.</summary>
    public Task ZastosujAsync(DbSettings ustawienia) => RunAsync(async () =>
    {
        _store.Save(ustawienia);
        await PolaczAsync(ustawienia);
    });

    private Task PolaczAsync(DbSettings ustawienia) => RunAsync(async () =>
    {
        Ustawienia = ustawienia;
        var connectionString = ustawienia.BuildConnectionString();

        Status = $"Łączenie z {ustawienia.Opis}…";
        await InwentarzRepository.TestujPolaczenieAsync(connectionString); // wyjątek trafi do statusu
        _repo.Konfiguruj(connectionString);

        await Definicje.OdswiezAsync();
        await Zestawy.OdswiezAsync();
        await Urzadzenia.OdswiezAsync();

        Status = $"Połączono: {ustawienia.Opis}";
    });
}