using CommunityToolkit.Mvvm.ComponentModel;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Settings;
using EwidencjaHomeLab.Localization;
using Avalonia.Threading;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Database;
using EwidencjaHomeLab.Database.Connections;

namespace EwidencjaHomeLab.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly InwentarzRepository _repo;
    private readonly HostDatabase _db;
    private readonly UiSettingsStore _ui;
    private int _laczenie;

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


    /// <summary>Profile połączeń, sekrety, audyt i cykl życia schematu.</summary>
    public HostDatabase Baza => _db;

    /// <summary>Okno raportu walidacji (ustawia je okno główne). Brak = połączenie z różnicami jest odrzucane.</summary>
    public Func<WalidacjaViewModel, Task<WalidacjaDecyzja>>? PokazWalidacje { get; set; }

    /// <summary>Opis aktywnego profilu na pasku stanu.</summary>
    public string AktywnyProfilOpis => _db.Active is { } a
        ? Loc.T("st_active_profile", a.DisplayName, a.DatabaseName, $"{a.Host}:{a.Port}")
        : Loc.T("conn_not_connected");

    /// <summary>Indeks aktywnej zakładki: 0 = urządzenia, 1 = zestawy (dalej rodzaje, definicje, jednostki, raporty).</summary>
    [ObservableProperty] private int _aktywnaZakladka;

    /// <summary>true, gdy udało się nawiązać połączenie z bazą.</summary>
    public bool Skonfigurowane => _repo.JestSkonfigurowane;

    /// <summary>Zakończenie startowego łączenia; okno czeka na nie, zanim zdecyduje, czy pokazać ustawienia.</summary>
    public Task Inicjalizacja { get; }

    public MainWindowViewModel(InwentarzRepository repo, HostDatabase db, UiSettingsStore ui)
    {
        _repo = repo;
        _db = db;
        _ui = ui;
        _db.ActiveChanged += () => Dispatcher.UIThread.Post(() =>
        {
            OnPropertyChanged(nameof(AktywnyProfilOpis));
            OnPropertyChanged(nameof(Skonfigurowane));
        });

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
        Rozszerzenia = new ExtensionManager(repo, Rejestr, Urzadzenia.Siatka, db);

        // Wyszukiwarki (szybka i zaawansowana) szukają też w danych rozszerzeń, które zadeklarowały sekcję "search".
        Szybkie.Rozszerzenia = Rozszerzenia.SzukajSzybkoAsync;
        Wyszukiwanie.Rozszerzenia = Rozszerzenia.SzukajAsync;


// Zapis z rozszerzenia -> te same odświeżenia, co po zapisie z formularza (zawsze w wątku UI).
        Rozszerzenia.AfterWrite = (zbior, _) => Dispatcher.UIThread.Post(() =>
        {
            if (zbior != "devices") return;
            //ToString może sprawiać problemy
            _ = Urzadzenia.OdswiezAsync(Urzadzenia.Wybrane?.Id).ToString();
            _ = Zestawy.OdswiezCzlonkowAsync().ToString();
        });

        Rozszerzenia.Message = tekst => Dispatcher.UIThread.Post(() => Status = tekst);

        Rozszerzenia.Discover();
        _db.Lifecycle.Packages = Rozszerzenia.Packages;

        // rozszerzenia startują po aktywacji bazy (ich schemat zależy od bazy), patrz AktywujAsync
        Inicjalizacja = InicjalizujAsync();
        _ = PetlaSprzataniaAsync();
    }

    /// <summary>Edytor raportu o podanym id (szkic) dla okna raportu.</summary>
    public RaportEdycjaViewModel NowyEdytorRaportu(long raportId)
    {
        return new RaportEdycjaViewModel(_repo, raportId);
    }

    /// <summary>
    /// Wynik z rozszerzenia otwiera widok (zakładki rozszerzeń buduje okno główne, nie ViewModel).
    /// Zwraca true, gdy znalazła się zakładka z tabelą wyniku.
    /// </summary>
    public Func<WynikWyszukiwania, bool>? OtworzWynikRozszerzenia { get; set; }

    /// <summary>Przełącza zakładkę i zaznacza znalezioną pozycję.</summary>
    /// <summary>Przełącza zakładkę i zaznacza znalezioną pozycję.</summary>
    public Task PokazAsync(WynikWyszukiwania wynik)
    {
        return RunAsync(async () =>
        {
            if (wynik.Zrodlo is not null)
            {
                if (OtworzWynikRozszerzenia?.Invoke(wynik) != true)
                    Status = Loc.T("st_ext_result_no_tab", wynik.Zrodlo.Etykieta);
                return;
            }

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
    }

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

    /// <summary>
    /// Start: ostatni profil jest tylko zaznaczany. Łączymy się sami wyłącznie wtedy, gdy użytkownik włączył
    /// automatyczne łączenie, a hasło profilu jest zapamiętane w magazynie systemowym.
    /// </summary>
    private async Task InicjalizujAsync()
    {
        var p = _db.Preferred;
        if (p is null || !_db.Document.AutoConnectOnStartup || !_db.HasStoredSecret(p))
        {
            Status = p is null ? Loc.T("st_no_profiles") : Loc.T("st_no_conn_profile", p.DisplayName);
            return;
        }

        await PolaczAsync(p);
    }

    /// <summary>
    /// Przełączenie aktywnej bazy (sekcja 3.6), atomowe z punktu widzenia UI: połączenie → rozpoznanie silnika →
    /// walidacja (i ewentualna kontrolowana naprawa) → dopiero wtedy nowa baza staje się aktywnym kontekstem,
    /// a poprzednie połączenie jest zwalniane. Błąd na dowolnym etapie nie zmienia aktywnego kontekstu.
    /// </summary>
    public async Task<bool> PolaczAsync(ConnectionProfile p)
    {
        if (Interlocked.Exchange(ref _laczenie, 1) == 1) return false;
        try
        {
            Status = Loc.T("st_connecting_to", p.DisplayName);
            var check = await Task.Run(() => _db.Lifecycle.CheckAsync(p));
            if (!check.Connected)
            {
                Status = Loc.T("st_conn_fail", check.Error);
                _db.Audit.Record("connection.switch", false, "connect_failed", check.Error, p.Id);
                return false;
            }

            for (var runda = 0;; runda++)
            {
                var bezNapraw = check.CanActivate && check.Report.AutomaticRepairs.Count == 0 &&
                                check.Report.ManualRepairs.Count == 0;
                if (bezNapraw)
                {
                    if (check.NeedsBaseline)
                        check = (await Task.Run(() => _db.Lifecycle.RepairAsync(p, check, new RepairOptions())))
                            .After; // tylko metadane
                    break;
                }

                if (PokazWalidacje is null || runda > 3)
                {
                    Status = Loc.T("st_validation_blocked");
                    return false;
                }

                var decyzja = await PokazWalidacje(new WalidacjaViewModel(_db.Lifecycle, p, check, true));
                if (decyzja.Akcja == WalidacjaAkcja.Anuluj)
                {
                    _db.Audit.Record("connection.switch", false, "cancelled_by_user", null, p.Id);
                    Status = _db.Active is null
                        ? Loc.T("st_switch_cancelled")
                        : Loc.T("st_switch_cancelled_kept", _db.Active.DisplayName);
                    return false;
                }

                if (decyzja.Akcja == WalidacjaAkcja.Polacz) break;
                if (decyzja.Akcja == WalidacjaAkcja.PolaczMimoTo)
                {
                    _db.Audit.Record("connection.accept_differences", true, null,
                        string.Join("; ", check.Report.Problems.Take(20).Select(f => f.ToString())), p.Id);
                    break;
                }

                Status = Loc.T("st_repairing");
                var wynik = await Task.Run(() => _db.Lifecycle.RepairAsync(p, check, decyzja.Opcje));
                check = wynik.After;
                if (!check.Connected)
                {
                    Status = Loc.T("st_conn_fail", check.Error);
                    return false;
                }

                if (wynik.Error is not null) Status = Loc.T("st_repair_partial", wynik.Error);
                if (check.CanActivate && check.Report.AutomaticRepairs.Count == 0 &&
                    check.Report.ManualRepairs.Count == 0) break;
            }

            await AktywujAsync(p, check);
            return true;
        }
        catch (Exception ex)
        {
            Status = Loc.T("st_conn_fail", SecretRedactor.Describe(ex));
            return false;
        }
        finally
        {
            Interlocked.Exchange(ref _laczenie, 0);
        }
    }

    private async Task AktywujAsync(ConnectionProfile p, LifecycleCheck check)
    {
        // rozszerzenia pracują na aktywnej bazie: zatrzymujemy je przed podmianą kontekstu
        await Rozszerzenia.StopAllAsync();

        _repo.Konfiguruj(_db.Factory.Build(p, ConnectionPurpose.Runtime)); // zwalnia poprzednie źródło połączeń
        p.LastUsedAt = p.LastSuccessfulConnectionAt = DateTimeOffset.UtcNow;
        _db.Document.LastSelectedProfileId = p.Id;
        _db.Save();
        _db.SetActive(p, check);
        _db.Audit.Record("connection.switch", true, check.Report.HasErrors ? "accepted_with_errors" : "ok",
            p.Description, p.Id);

        await SprzatajRaportyAsync();
        await Definicje.OdswiezAsync();
        await Jednostki.OdswiezAsync();
        await Rodzaje.OdswiezAsync();
        await Zestawy.OdswiezAsync();
        await Urzadzenia.OdswiezAsync();
        await Raporty.OdswiezAsync();

        await Rozszerzenia.OnDatabaseActivatedAsync();
        Status = Loc.T("st_connected_profile", p.DisplayName, p.Description);
    }

    /// <summary>Rozłączenie: zatrzymuje rozszerzenia, zwalnia źródło połączeń i czyści kontekst aktywnej bazy.</summary>
    public async Task RozlaczAsync()
    {
        if (_db.Active is not { } p) return;
        await Rozszerzenia.StopAllAsync();
        _repo.Rozlacz();
        _db.SetActive(null, null);
        _db.Audit.Record("connection.disconnect", true, null, null, p.Id);
        Status = Loc.T("st_disconnected", p.DisplayName);
    }

    /// <summary>Walidacja na żądanie (panel diagnostyczny) dla aktywnej bazy.</summary>
    public async Task WalidujAktywnaAsync()
    {
        if (_db.Active is not { } p)
        {
            Status = Loc.T("st_no_conn");
            return;
        }

        Status = Loc.T("st_validating");
        var check = await Task.Run(() => _db.Lifecycle.CheckAsync(p));
        while (PokazWalidacje is not null && check.Connected)
        {
            var decyzja = await PokazWalidacje(new WalidacjaViewModel(_db.Lifecycle, p, check, false));
            if (decyzja.Akcja != WalidacjaAkcja.Napraw) break;
            Status = Loc.T("st_repairing");
            check = (await Task.Run(() => _db.Lifecycle.RepairAsync(p, check, decyzja.Opcje))).After;
        }

        _db.LastCheck = check;
        Status = check.Connected
            ? Loc.T("st_validation_done", check.Report.Problems.Count())
            : Loc.T("st_conn_fail", check.Error);
    }

    /// <summary>
    /// Przełącza język. Teksty z XAML-a zmieniają się natychmiast (Loc zgłasza zmianę), a listy z etykietami
    /// liczonymi w kodzie ładują się od nowo, równolegle, z zachowaniem zaznaczenia.
    /// </summary>
    public Task ZmienJezykAsync(string kod)
    {
        return RunAsync(async () =>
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
    }
}