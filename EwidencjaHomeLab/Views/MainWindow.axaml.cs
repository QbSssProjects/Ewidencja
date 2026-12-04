using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using EwidencjaHomeLab.Database;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Pdf;
using EwidencjaHomeLab.ViewModels;
using QuestPDF.Fluent;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Extensions.UI;

namespace EwidencjaHomeLab.Views;

public partial class MainWindow : Window
{
    private readonly Action _odbudujMenuRozszerzen;
    private readonly Action _odbudujZakladkiRozszerzen;
    private MainWindowViewModel? _podpiety;

    public MainWindow()
    {
        InitializeComponent();
        BudujMenuJezyka();
        _odbudujMenuRozszerzen = () => Dispatcher.UIThread.Post(BudujMenuRozszerzen);
        _odbudujZakladkiRozszerzen = () => Dispatcher.UIThread.Post(BudujZakladkiRozszerzen);

        // Reakcja na zmianę języka aplikacji – odświeżenie nagłówków zakładek rozszerzeń
        Loc.Instance.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == string.Empty)
                Dispatcher.UIThread.Post(PrzebudujZakladkiRozszerzen); // host zgłasza zmianę trzykrotnie
        };

        // Kontekst danych ustawia się dopiero po konstruktorze, więc na niego czekamy.
        DataContextChanged += (_, _) => PodepnijRejestr();

        // Po otwarciu okna: jeśli nie udało się połączyć automatycznie
        // (brak profili, hasło niezapamiętane, wyłączone auto-łączenie albo błąd), od razu pokazujemy panel połączeń.
        Opened += async (_, _) =>
        {
            if (DataContext is not MainWindowViewModel main) return;

            await main.Inicjalizacja;
            if (!main.Skonfigurowane)
                await PokazUstawieniaAsync();
        };

        // Ctrl+F -> pole szybkiego wyszukiwania, Ctrl+Shift+F -> okno zaawansowane.
        KeyDown += (_, e) =>
        {
            if (e.Key != Key.F) return;

            if (e.KeyModifiers == KeyModifiers.Control)
            {
                SzukajBox.Focus();
                SzukajBox.SelectAll();
                e.Handled = true;
            }
            else if (e.KeyModifiers == (KeyModifiers.Control | KeyModifiers.Shift))
            {
                _ = PokazWyszukiwanieAsync();
                e.Handled = true;
            }
        };
    }

    private void PrzebudujZakladkiRozszerzen()
    {
        var wybrana = (Zakladki.SelectedItem as TabItem)?.Tag as ExtensionTabRegistration;
        foreach (var t in Zakladki.Items.OfType<TabItem>().Where(t => t.Tag is ExtensionTabRegistration).ToList())
            Zakladki.Items.Remove(t);
        BudujZakladkiRozszerzen();
        if (wybrana is not null)
            Zakladki.SelectedItem = Zakladki.Items.OfType<TabItem>().FirstOrDefault(t => Equals(t.Tag, wybrana)) ??
                                    Zakladki.SelectedItem;
    }

    private Task<ExtensionFormSubmission?> PokazFormularzAsync(ExtensionFormRequest request)
    {
        return Dispatcher.UIThread.InvokeAsync(async () =>
            await new ExtensionFormDialog(request).ShowDialog<ExtensionFormSubmission?>(this));
    }

    private async Task<Stream?> OtworzZapisAsync(string sugerowanaNazwa)
    {
        var plik = await Dispatcher.UIThread.InvokeAsync(async () =>
            await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
                { SuggestedFileName = sugerowanaNazwa }));
        return plik is null ? null : await plik.OpenWriteAsync();
    }

    /// <summary>Podmenu Język: jedna pozycja na każdy plik z Assets/Lang.</summary>
    private void BudujMenuJezyka()
    {
        MenuJezyk.Items.Clear();

        foreach (var jezyk in Loc.Dostepne())
        {
            var kod = jezyk.Kod;

            var pozycja = new MenuItem
            {
                Header = jezyk.Nazwa,
                ToggleType = MenuItemToggleType.Radio,
                GroupName = "jezyk",
                IsChecked = kod == Loc.Instance.Kod
            };

            pozycja.Click += async (_, _) =>
            {
                if (DataContext is MainWindowViewModel main)
                    await main.ZmienJezykAsync(kod);
            };

            MenuJezyk.Items.Add(pozycja);
        }
    }

    // ---------- raporty: okno po zapisie zmian ----------

    private void PodepnijRejestr()
    {
        if (_podpiety is not null)
        {
            _podpiety.Rejestr.PotrzebnyRaport -= NaPotrzebnyRaport;
            _podpiety.Rozszerzenia.Changed -= _odbudujMenuRozszerzen;
            _podpiety.Rozszerzenia.Tabs.Changed -= _odbudujZakladkiRozszerzen;
            _podpiety.PokazWalidacje = null;
            _podpiety.OtworzWynikRozszerzenia = null;
            _podpiety.Rozszerzenia.ShowForm = null;
            _podpiety.Rozszerzenia.OpenSaveStream = null;
        }

        _podpiety = DataContext as MainWindowViewModel;

        if (_podpiety is not null)
        {
            _podpiety.Rejestr.PotrzebnyRaport += NaPotrzebnyRaport;
            _podpiety.Rozszerzenia.Changed += _odbudujMenuRozszerzen;
            _podpiety.Rozszerzenia.Tabs.Changed += _odbudujZakladkiRozszerzen;
            _podpiety.Rozszerzenia.Confirm = ZapytajAsync;
            _podpiety.Rozszerzenia.ShowForm = PokazFormularzAsync;
            _podpiety.Rozszerzenia.OpenSaveStream = OtworzZapisAsync;
            _podpiety.PokazWalidacje = PokazWalidacjeAsync;
            _podpiety.OtworzWynikRozszerzenia = PokazWynikRozszerzenia;
            BudujMenuRozszerzen();
            BudujZakladkiRozszerzen();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        (DataContext as MainWindowViewModel)?.Rozszerzenia.StopAll(); // workery nie przeżywają aplikacji
        base.OnClosed(e);
    }

    /// <summary>
    /// Podmenu Rozszerzenia: dla każdego rozszerzenia przełącznik „Włączone” oraz przełączniki jego uprawnień
    /// (odebranie uprawnienia działa od razu, także dla działającego rozszerzenia).
    /// </summary>
    private void BudujMenuRozszerzen()
    {
        MenuRozszerzenia.Items.Clear();

        if (DataContext is not MainWindowViewModel main) return;

        var menedzer = new MenuItem { Header = Loc.T("menu_extension_manager") };
        menedzer.Click += async (_, _) => await PokazMenedzerRozszerzenAsync();
        MenuRozszerzenia.Items.Add(menedzer);
        MenuRozszerzenia.Items.Add(new Separator());

        if (main.Rozszerzenia.Extensions.Count == 0)
        {
            MenuRozszerzenia.Items.Add(new MenuItem { Header = Loc.T("ext_none"), IsEnabled = false });
            return;
        }

        foreach (var instalacja in main.Rozszerzenia.Extensions)
        {
            var ext = instalacja;

            if (ext.Manifest is null)
            {
                MenuRozszerzenia.Items.Add(new MenuItem
                    { Header = Loc.T("ext_invalid", ext.Name, ext.Error), IsEnabled = false });
                continue;
            }

            if (ext.Hidden) continue; // odinstalowane wbudowane – przywrócenie w Menedżerze rozszerzeń

            var korzen = new MenuItem { Header = $"{ext.Manifest.Name} {ext.Manifest.Version}" };
            ToolTip.SetTip(korzen, ext.Error ?? ext.Manifest.Description);

            var wlaczone = new MenuItem
            {
                Header = ext.State == ExtensionState.Failed ? Loc.T("ext_enabled_failed") : Loc.T("ext_enabled"),
                ToggleType = MenuItemToggleType.CheckBox,
                IsChecked = ext.State is ExtensionState.Running or ExtensionState.Starting
            };
            wlaczone.Click += async (_, _) => await main.Rozszerzenia.ToggleAsync(ext);
            korzen.Items.Add(wlaczone);
            korzen.Items.Add(new Separator());

            foreach (var uprawnienie in ext.Manifest.Permissions)
            {
                var p = uprawnienie;
                if (Extensions.Contracts.Permissions.NeverGranted.Contains(p)) continue;
                var wpis = new MenuItem
                {
                    Header = p,
                    ToggleType = MenuItemToggleType.CheckBox,
                    IsChecked = main.Rozszerzenia.IsGranted(ext, p)
                };
                ToolTip.SetTip(wpis, Loc.T("perm_" + p));
                wpis.Click += (_, _) => main.Rozszerzenia.SetPermission(ext, p, wpis.IsChecked);
                korzen.Items.Add(wpis);
            }

            MenuRozszerzenia.Items.Add(korzen);
        }
    }

    /// <summary>
    /// Zakładki rozszerzeń: host buduje TabItemy z deklaracji (po zakładkach wbudowanych, wg kolejności).
    /// Usunięcie rejestracji (wyłączenie, awaria, odinstalowanie) usuwa zakładkę; aktywna zakładka wraca do pierwszej.
    /// </summary>
    private void BudujZakladkiRozszerzen()
    {
        if (DataContext is not MainWindowViewModel main) return;

        var obecne = Zakladki.Items.OfType<TabItem>().Where(t => t.Tag is ExtensionTabRegistration).ToList();
        var nowe = main.Rozszerzenia.Tabs.Snapshot();
        var zaznaczona = Zakladki.SelectedItem as TabItem;

        foreach (var t in obecne.Where(t => !nowe.Contains((ExtensionTabRegistration)t.Tag!)))
        {
            if (ReferenceEquals(zaznaczona, t)) Zakladki.SelectedIndex = 0;
            Zakladki.Items.Remove(t);
        }

        foreach (var reg in nowe.Where(r => obecne.All(t => !Equals(t.Tag, r))))
        {
            var ikona = ExtensionTabRegistry.Icons.TryGetValue(reg.Definition.Icon, out var i) ? i : "✦";
            var tab = new TabItem
            {
                Header = $"{ikona} {ExtensionLoc.Instance.Resolve(reg.OwnerId, reg.Definition.Title)}",
                Tag = reg,
                Content = new ExtensionTabView(reg, main.Rozszerzenia.LoadTabRowsAsync,
                    main.Rozszerzenia.RunActionAsync)
            };
            ToolTip.SetTip(tab, Loc.T("ext_tab_tip", reg.OwnerName));
            Zakladki.Items.Add(tab);
        }
    }


    /// <summary>
    /// Wynik wyszukiwania z rozszerzenia: przełącza na zakładkę z jego tabelą i pokazuje znaleziony rekord.
    /// Filtr ustawiamy PRZED przełączeniem, żeby pierwsze wczytanie zakładki od razu miało właściwy zakres.
    /// </summary>
    private bool PokazWynikRozszerzenia(WynikWyszukiwania wynik)
    {
        if (wynik.Zrodlo is not { } zrodlo) return false;

        var zakladka = Zakladki.Items.OfType<TabItem>().FirstOrDefault(t =>
            t.Tag is ExtensionTabRegistration reg && t.Content is ExtensionTabView &&
            reg.OwnerId == zrodlo.RozszerzenieId && reg.Table == zrodlo.Tabela);
        if (zakladka is null) return false;

        ((ExtensionTabView)zakladka.Content!).ShowRecord(zrodlo.KolumnaId, wynik.Id);
        Zakladki.SelectedItem = zakladka;
        return true;
    }


    private async Task PokazMenedzerRozszerzenAsync()
    {
        if (DataContext is not MainWindowViewModel main) return;
        var vm = new MenedzerRozszerzenViewModel(main.Rozszerzenia, () => main.Baza.Active?.DisplayName);
        await new MenedzerRozszerzenWindow(vm).ShowDialog(this);
    }

    private Task<WalidacjaDecyzja> PokazWalidacjeAsync(WalidacjaViewModel vm)
    {
        return Dispatcher.UIThread.InvokeAsync(async () =>
            await new WalidacjaWindow(vm).ShowDialog<WalidacjaDecyzja?>(this) ??
            new WalidacjaDecyzja(WalidacjaAkcja.Anuluj, new RepairOptions()));
    }

    private async void WalidujBaze(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel main) await main.WalidujAktywnaAsync();
    }

    private async void Rozlacz(object? sender, RoutedEventArgs e)
    {
        if (DataContext is MainWindowViewModel main) await main.RozlaczAsync();
    }

    /// <summary>Pytanie Tak/Nie dla rozszerzeń; wołane z dowolnego wątku, okno zawsze otwiera się w wątku UI.</summary>
    private Task<bool> ZapytajAsync(string tresc)
    {
        var wynik = new TaskCompletionSource<bool>();

        Dispatcher.UIThread.Post(async () =>
        {
            try
            {
                var okno = new PytanieWindow(Loc.T("ext_dialog_title"), tresc);
                wynik.SetResult(await okno.ShowDialog<bool?>(this) == true);
            }
            catch (Exception ex)
            {
                wynik.SetException(ex);
            }
        });

        return wynik.Task;
    }

    private void NaPotrzebnyRaport(long raportId)
    {
        _ = Dispatcher.UIThread.InvokeAsync(() => PokazRaportAsync(raportId));
    }

    /// <summary>Okno raportu dla szkicu; po wygenerowaniu od razu proponuje zapis PDF-a na dysk.</summary>
    private async Task PokazRaportAsync(long raportId)
    {
        if (DataContext is not MainWindowViewModel main) return;

        try
        {
            var vm = main.NowyEdytorRaportu(raportId);
            await vm.WczytajAsync();

            var okno = new RaportWindow(vm);
            var wynik = await okno.ShowDialog<RaportWynik>(this);

            await main.Raporty.OdswiezAsync();

            if (wynik == RaportWynik.Wygenerowano)
                await PobierzRaportAsync(raportId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            main.Status = Loc.T("st_report_open_fail", ex.GetType().Name, ex.Message);
        }
    }

    private async void UzupelnijRaport(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as MainWindowViewModel)?.Raporty.WybranySzkic?.Id is { } id)
            await PokazRaportAsync(id);
    }

    private async void PobierzRaport(object? sender, RoutedEventArgs e)
    {
        if ((DataContext as MainWindowViewModel)?.Raporty.WybranyGotowy?.Id is { } id)
            await PobierzRaportAsync(id);
    }

    /// <summary>Zapisuje PDF raportu z bazy (dostępny do 30 dni od wygenerowania).</summary>
    private async Task PobierzRaportAsync(long raportId)
    {
        if (DataContext is not MainWindowViewModel main) return;

        var raport = await main.Raporty.PobierzPdfAsync(raportId);
        if (raport is not { } r) return;

        var plik = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("dlg_save_report"),
            SuggestedFileName = r.Numer.Replace('/', '-') + ".pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = new[] { FilePickerFileTypes.Pdf }
        });
        if (plik is null) return;

        try
        {
            await using (var strumien = await plik.OpenWriteAsync())
            {
                if (strumien.CanSeek) strumien.SetLength(0);
                await strumien.WriteAsync(r.Pdf);
            }

            main.Status = Loc.T("st_pdf_saved", plik.Name);
            OtworzPlik(plik);
        }
        catch (Exception ex)
        {
            main.Status = Loc.T("st_pdf_save_err", ex.Message);
        }
    }

    // ---------- menu, ustawienia, wyszukiwanie ----------

    private async void OtworzUstawienia(object? sender, RoutedEventArgs e)
    {
        await PokazUstawieniaAsync();
    }

    private async void OtworzWyszukiwanie(object? sender, RoutedEventArgs e)
    {
        await PokazWyszukiwanieAsync();
    }

    private void Zakoncz(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void SzukajKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel main) return;

        if (e.Key == Key.Enter)
        {
            main.Szybkie.WybierzPierwszy();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            main.Szybkie.Zamknij();
            e.Handled = true;
        }
    }

    private async Task PokazUstawieniaAsync()
    {
        if (DataContext is not MainWindowViewModel main) return;

        var vm = new PolaczeniaViewModel(main.Baza, main);
        await new PolaczeniaWindow(vm).ShowDialog(this);
    }

    private async Task PokazWyszukiwanieAsync()
    {
        if (DataContext is not MainWindowViewModel main) return;

        main.Szybkie.Zamknij();
        await main.Wyszukiwanie.WczytajAsync();

        var okno = new WyszukiwanieWindow(main.Wyszukiwanie);
        var wynik = await okno.ShowDialog<WynikWyszukiwania?>(this);

        if (wynik is not null)
            await main.PokazAsync(wynik);
    }

    // ---------- PDF kart urządzenia i zestawu ----------

    private async void PdfUrzadzenia(object? sender, RoutedEventArgs e)
    {
        await ZapiszPdfAsync((DataContext as MainWindowViewModel)?.Urzadzenia.Wybrane?.Id, true);
    }

    private async void PdfZestaw(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel main) return;

        var szczegoly = false;

        if (main.Zestawy.Czlonkowie.Count > 0)
        {
            var okno = new PytanieWindow(Loc.T("win_ask_set_pdf"), Loc.T("ask_set_pdf_details"));

            var odpowiedz = await okno.ShowDialog<bool?>(this);
            if (odpowiedz is null) return;

            szczegoly = odpowiedz.Value;
        }

        await ZapiszPdfAsync(main.Zestawy.Wybrany?.Id, false, szczegoly);
    }

    private async Task ZapiszPdfAsync(string? id, bool urzadzenie, bool szczegoly = false)
    {
        if (DataContext is not MainWindowViewModel main) return;

        if (id is null)
        {
            main.Status = Loc.T("st_pick_item_pdf");
            return;
        }

        var dane = await main.PrzygotujKarteAsync(id, urzadzenie, szczegoly);
        if (dane is null) return;

        var plik = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("dlg_save_card"),
            SuggestedFileName = id.Replace('/', '-') + ".pdf",
            DefaultExtension = "pdf",
            FileTypeChoices = new[] { FilePickerFileTypes.Pdf }
        });
        if (plik is null) return;

        try
        {
            await using (var strumien = await plik.OpenWriteAsync())
            {
                if (strumien.CanSeek) strumien.SetLength(0);
                await Task.Run(() => KartaPdf.Utworz(dane).GeneratePdf(strumien));
            }

            main.Status = Loc.T("st_pdf_saved", plik.Name);
            OtworzPlik(plik);
        }
        catch (Exception ex)
        {
            main.Status = Loc.T("st_pdf_gen_err", ex.Message);
        }
    }

    private static void OtworzPlik(IStorageFile plik)
    {
        if (plik.TryGetLocalPath() is not { } sciezka) return;

        try
        {
            Process.Start(new ProcessStartInfo(sciezka) { UseShellExecute = true });
        }
        catch
        {
            // brak domyślnej przeglądarki PDF, plik i tak jest zapisany
        }
    }
}