using CommunityToolkit.Mvvm.ComponentModel;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Settings;
using EwidencjaHomeLab.Localization;
using Avalonia.Threading;
using EwidencjaHomeLab.Extensions.Manager;

namespace EwidencjaHomeLab.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly DbSettingsStore _store;
    private readonly UiSettingsStore _ui;

    public RejestrZmian Rejestr { get; }
    public UrzadzeniaViewModel Urzadzenia { get; }
    public ZestawyViewModel Zestawy { get; }
    public RodzajeViewModel Rodzaje { get; }
    public DefinicjeViewModel Definicje { get; }
    public JednostkiViewModel Jednostki { get; }
    public RaportyViewModel Raporty { get; }
    public SzybkieWyszukiwanieViewModel Szybkie { get; }
    public WyszukiwanieViewModel Wyszukiwanie { get; }

    /// <summary>Extension Manager: wykrywanie, zgody użytkownika i cykl życia rozszerzeń (osobne procesy).</summary>
    public ExtensionManager Rozszerzenia { get; }


    public DbSettings Ustawienia { get; private set; } = new();

    /// <summary>Indeks aktywnej zakładki: 0 = urządzenia, 1 = zestawy (dalej rodzaje, definicje, jednostki, raporty).</summary>
    [ObservableProperty] private int _aktywnaZakladka;

    /// <summary>true, gdy udało się nawiązać połączenie z bazą.</summary>
    public bool Skonfigurowane => _repo.JestSkonfigurowane;

    /// <summary>Zakończenie startowego łączenia; okno czeka na nie, zanim zdecyduje, czy pokazać ustawienia.</summary>
    public Task Inicjalizacja { get; }

    public MainWindowViewModel(InwentarzRepository repo, DbSettingsStore store, UiSettingsStore ui)
    {
        _repo = repo;
        _store = store;
        _ui = ui;

        Rejestr = new RejestrZmian(repo);
        Urzadzenia = new UrzadzeniaViewModel(repo, Rejestr);
        Zestawy = new ZestawyViewModel(repo, Rejestr);
        Rodzaje = new RodzajeViewModel(repo);
        Definicje = new DefinicjeViewModel(repo);
        Jednostki = new JednostkiViewModel(repo);
        Raporty = new RaportyViewModel(repo);
        Szybkie = new SzybkieWyszukiwanieViewModel(repo);
        Wyszukiwanie = new WyszukiwanieViewModel(repo);

        // Zmieniła się lista raportów (nowy szkic, dopisane zmiany) -> panel raportów.
        Rejestr.ZmienionoRaporty += () => _ = Raporty.OdswiezAsync();

        // Wybór wyniku w szybkim wyszukiwaniu -> przejście do pozycji w odpowiedniej zakładce.
        Szybkie.Wybrano += wynik => _ = PokazAsync(wynik);

        // Zmiana definicji parametrów, opcji lub jednostek parametru -> edytory i lista rodzajów muszą to zobaczyć.
        Definicje.Zmieniono += () =>
        {
            _ = Urzadzenia.Parametry.PrzeladujAsync();
            _ = Zestawy.Parametry.PrzeladujAsync();
            _ = Rodzaje.PrzeladujParametryAsync();
        };

        // Zmiana katalogu jednostek -> lista do wyboru w definicjach.
        Jednostki.Zmieniono += () => _ = Definicje.OdswiezKatalogAsync();

        // Zmiana rodzajów -> lista rodzajów w urządzeniach, a parametry zestawów (rodzaj "Zestawy") w formularzu zestawu.
        Rodzaje.Zmieniono += () =>
        {
            _ = Urzadzenia.OdswiezAsync(Urzadzenia.Wybrane?.Id);
            _ = Zestawy.Parametry.PrzeladujAsync();
        };

        // Zmiana zestawów -> lista wyboru zestawu w urządzeniach.
        Zestawy.Zmieniono += () => _ = Urzadzenia.OdswiezAsync(Urzadzenia.Wybrane?.Id);

        // Zmiana urządzeń -> lista członków zaznaczonego zestawu.
        Urzadzenia.Zmieniono += () => _ = Zestawy.OdswiezCzlonkowAsync();

        // Extension Framework: rozszerzenia działają w osobnych procesach, a ten obiekt jest jedynym mostem do aplikacji.
        Rozszerzenia = new ExtensionManager(repo, Rejestr, Urzadzenia.Siatka, Urzadzenia.Akcje);
        Urzadzenia.UruchomAkcje = (przycisk, id) => Rozszerzenia.InvokeActionAsync(przycisk, id);

// Zapis z rozszerzenia -> te same odświeżenia, co po zapisie z formularza (zawsze w wątku UI).
        Rozszerzenia.AfterWrite = (zbior, _) => Dispatcher.UIThread.Post(() =>
        {
            if (zbior == "devices")
            {
                _ = Urzadzenia.OdswiezAsync(Urzadzenia.Wybrane?.Id).ToString();
                _ = Zestawy.OdswiezCzlonkowAsync().ToString();
            }
            else if (zbior == "sets")
            {
                _ = Zestawy.OdswiezAsync(Zestawy.Wybrany?.Id).ToString();
                _ = Urzadzenia.OdswiezAsync(Urzadzenia.Wybrane?.Id).ToString();
            }
        });

        Rozszerzenia.Message = tekst => Dispatcher.UIThread.Post(() => Status = tekst);

        Rozszerzenia.Discover();
        _ = Rozszerzenia.StartEnabledAsync(); // uruchamia wcześniej włączone i zatwierdzone rozszerzenia

        Inicjalizacja = InicjalizujAsync();
        _ = PetlaSprzataniaAsync();
    }

    /// <summary>Edytor raportu o podanym id (szkic) dla okna raportu.</summary>
    public RaportEdycjaViewModel NowyEdytorRaportu(long raportId) => new(_repo, raportId);

    /// <summary>Przełącza zakładkę i zaznacza znalezioną pozycję.</summary>
    public Task PokazAsync(WynikWyszukiwania wynik) => RunAsync(async () =>
    {
        if (wynik.Typ == "U")
        {
            AktywnaZakladka = 0;
            await Urzadzenia.OdswiezAsync(wynik.Id);
        }
        else
        {
            AktywnaZakladka = 1;
            await Zestawy.OdswiezAsync(wynik.Id);
        }
    });

    /// <summary>Zbiera dane do PDF-a (zapytania do bazy); sam plik tworzy okno, bo potrzebuje okna zapisu.</summary>
    public async Task<KartaDane?> PrzygotujKarteAsync(string id, bool urzadzenie, bool szczegoly = false)
    {
        KartaDane? wynik = null;

        await RunAsync(async () =>
        {
            wynik = urzadzenie
                ? await _repo.KartaUrzadzeniaAsync(id)
                : await _repo.KartaZestawuAsync(id, szczegoly);
        });

        return wynik;
    }

    /// <summary>Zapas dla pg_cron: wywołuje tę samą funkcję bazy, więc podwójne sprzątanie nic nie psuje.</summary>
    private async Task SprzatajRaportyAsync()
    {
        try
        {
            await _repo.UsunWygasleRaportyAsync();
        }
        catch
        {
            // brak połączenia albo brak funkcji w bazie: sprzątanie to dodatek, nie blokujemy pracy
        }
    }

    private async Task PetlaSprzataniaAsync()
    {
        using var zegar = new PeriodicTimer(TimeSpan.FromHours(6));
        while (await zegar.WaitForNextTickAsync())
            await SprzatajRaportyAsync();
    }

    private async Task InicjalizujAsync()
    {
        Ustawienia = _store.Load();

        if (!Ustawienia.MoznaPolaczycAutomatycznie)
        {
            Status = Loc.T("st_no_conn");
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

    /// <summary>
    /// Przełącza język. Teksty z XAML-a zmieniają się natychmiast (Loc zgłasza zmianę), a listy z etykietami
    /// liczonymi w kodzie ładują się od nowo, równolegle, z zachowaniem zaznaczenia.
    /// </summary>
    public Task ZmienJezykAsync(string kod) => RunAsync(async () =>
    {
        if (!Loc.Instance.Ustaw(kod))
        {
            Status = Loc.T("st_lang_missing", kod);
            return;
        }

        _ui.Save(new UiSettings { Jezyk = kod });
        Definicje.OdswiezEtykiety();
        Status = Loc.T("st_lang_changed", Loc.Instance.Nazwa);

        if (!Skonfigurowane) return;

        var definicjaId = Definicje.Wybrana?.Id;
        var rodzajId = Rodzaje.Wybrany?.Id;
        var zestawId = Zestawy.Wybrany?.Id;
        var urzadzenieId = Urzadzenia.Wybrane?.Id;

        await Task.WhenAll(
            Definicje.OdswiezAsync(definicjaId),
            Jednostki.OdswiezAsync(),
            Rodzaje.OdswiezAsync(rodzajId),
            Zestawy.OdswiezAsync(zestawId),
            Urzadzenia.OdswiezAsync(urzadzenieId),
            Raporty.OdswiezAsync());
    });

    private Task PolaczAsync(DbSettings ustawienia) => RunAsync(async () =>
    {
        Ustawienia = ustawienia;
        var connectionString = ustawienia.BuildConnectionString();

        Status = Loc.T("st_connecting_to", ustawienia.Opis);
        await InwentarzRepository.TestujPolaczenieAsync(connectionString); // wyjątek trafi do statusu
        _repo.Konfiguruj(connectionString);

        await SprzatajRaportyAsync();

        await Definicje.OdswiezAsync();
        await Jednostki.OdswiezAsync();
        await Rodzaje.OdswiezAsync();
        await Zestawy.OdswiezAsync();
        await Urzadzenia.OdswiezAsync();
        await Raporty.OdswiezAsync();

        Status = Loc.T("st_connected", ustawienia.Opis);
    });
}