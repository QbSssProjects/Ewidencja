using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.ViewModels;
using System.Diagnostics;
using Avalonia.Platform.Storage;
using EwidencjaHomeLab.Pdf;
using QuestPDF.Fluent;

namespace EwidencjaHomeLab.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        // Po otwarciu okna: jeśli nie udało się połączyć automatycznie
        // (brak ustawień, hasło niezapamiętane albo błąd połączenia), od razu pokazujemy ustawienia.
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

    private async void OtworzUstawienia(object? sender, RoutedEventArgs e) => await PokazUstawieniaAsync();

    private async void OtworzWyszukiwanie(object? sender, RoutedEventArgs e) => await PokazWyszukiwanieAsync();

    private void Zakoncz(object? sender, RoutedEventArgs e) => Close();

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

        var vm = new UstawieniaBazyViewModel(main.Ustawienia.Kopia());
        var okno = new UstawieniaBazyWindow(vm);

        if (await okno.ShowDialog<bool>(this))
            await main.ZastosujAsync(vm.DoUstawien());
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
    
    
    private async void PdfUrzadzenia(object? sender, RoutedEventArgs e) =>
        await ZapiszPdfAsync((DataContext as MainWindowViewModel)?.Urzadzenia.Wybrane?.Id, urzadzenie: true);

    private async void PdfZestaw(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel main) return;

        var szczegoly = false;

        // pytamy tylko wtedy, gdy w zestawie są jakieś komponenty
        if (main.Zestawy.Czlonkowie.Count > 0)
        {
            var okno = new PytanieWindow(
                "Raport PDF zestawu",
                "Czy dodać szczegółowe informacje o komponentach? Każdy komponent trafi na osobną stronę, z własnym numerem i kodem kreskowym.");
            var odpowiedz = await okno.ShowDialog<bool?>(this);
            if (odpowiedz is null) return; // Anuluj albo zamknięcie okna

            szczegoly = odpowiedz.Value;
        }

        await ZapiszPdfAsync(main.Zestawy.Wybrany?.Id, urzadzenie: false, szczegoly);
    }
    private async Task ZapiszPdfAsync(string? id, bool urzadzenie, bool szczegoly = false)
    {
        if (DataContext is not MainWindowViewModel main) return;

        if (id is null)
        {
            main.Status = "Zaznacz pozycję, dla której chcesz wygenerować PDF.";
            return;
        }

        var dane = await main.PrzygotujKarteAsync(id, urzadzenie, szczegoly);
        if (dane is null) return; // powód błędu jest już w pasku statusu

        var plik = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Zapisz kartę PDF",
            SuggestedFileName = id.Replace('/', '-') + ".pdf", // ukośniki nie nadają się do nazwy pliku
            DefaultExtension = "pdf",
            FileTypeChoices = new[] { FilePickerFileTypes.Pdf }
        });
        if (plik is null) return;

        try
        {
            await using (var strumien = await plik.OpenWriteAsync())
            {
                if (strumien.CanSeek) strumien.SetLength(0); // nadpisanie krótszym plikiem nie zostawi śmieci
                await Task.Run(() => KartaPdf.Utworz(dane).GeneratePdf(strumien));
            }

            main.Status = $"Zapisano PDF: {plik.Name}";

            if (plik.TryGetLocalPath() is { } sciezka)
            {
                try { Process.Start(new ProcessStartInfo(sciezka) { UseShellExecute = true }); }
                catch { /* brak domyślnej przeglądarki PDF, plik i tak jest zapisany */ }
            }
        }
        catch (Exception ex)
        {
            main.Status = $"Błąd generowania PDF: {ex.Message}";
        }
    }
    
    
}