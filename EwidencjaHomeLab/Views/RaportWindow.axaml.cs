using Avalonia.Controls;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.Views;

public partial class RaportWindow : Window
{
    private bool _zamykane;

    public RaportWindow()
    {
        InitializeComponent();
    }

    public RaportWindow(RaportEdycjaViewModel vm) : this()
    {
        DataContext = vm;

        Action<RaportWynik> zamknij = wynik =>
        {
            _zamykane = true;
            Close(wynik);
        };
        vm.Zamknij += zamknij;
        Closed += (_, _) => vm.Zamknij -= zamknij;

        // Zamknięcie krzyżykiem = przełożenie raportu: wpisane pola zapisują się jako szkic.
        // Gdy zapis się nie uda (np. brak połączenia), okno zostaje otwarte i pokazuje błąd.
        Closing += async (_, e) =>
        {
            if (_zamykane) return;

            e.Cancel = true;
            if (await vm.ProbujZapisacSzkicAsync())
            {
                _zamykane = true;
                Close(RaportWynik.Przelozono);
            }
        };
    }
}