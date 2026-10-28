using Avalonia.Controls;
using Avalonia.Interactivity;
using EwidencjaHomeLab.ViewModels;
using EwidencjaHomeLab.ViewModels;
using UstawieniaBazyViewModel = EwidencjaHomeLab.ViewModels.UstawieniaBazyViewModel;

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
    }

    private async void OtworzUstawienia(object? sender, RoutedEventArgs e) => await PokazUstawieniaAsync();

    private void Zakoncz(object? sender, RoutedEventArgs e) => Close();

    private async Task PokazUstawieniaAsync()
    {
        if (DataContext is not MainWindowViewModel main) return;

        var vm = new UstawieniaBazyViewModel(main.Ustawienia.Kopia());
        var okno = new UstawieniaBazyWindow(vm);

        if (await okno.ShowDialog<bool>(this))
            await main.ZastosujAsync(vm.DoUstawien());
    }
}