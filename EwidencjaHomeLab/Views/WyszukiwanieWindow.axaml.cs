using Avalonia.Controls;
using Avalonia.Input;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.Views;

public partial class WyszukiwanieWindow : Window
{
    public WyszukiwanieWindow()
    {
        InitializeComponent();
    }

    public WyszukiwanieWindow(WyszukiwanieViewModel vm) : this()
    {
        DataContext = vm;

        // ViewModel żyje dłużej niż okno, więc po zamknięciu odpinamy handler.
        Action<WynikWyszukiwania?> zamknij = wynik => Close(wynik);
        vm.ZamknijOkno += zamknij;
        Closed += (_, _) => vm.ZamknijOkno -= zamknij;
    }

    private void WynikDwuklik(object? sender, TappedEventArgs e)
    {
        if (DataContext is WyszukiwanieViewModel vm)
            vm.OtworzWybrany();
    }
}