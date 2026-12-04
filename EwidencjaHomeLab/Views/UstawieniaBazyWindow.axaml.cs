using Avalonia.Controls;
using EwidencjaHomeLab.ViewModels;


namespace EwidencjaHomeLab.Views;

public partial class UstawieniaBazyWindow : Window
{
    // Bezparametrowy konstruktor wymagany przez loader/previewer Avalonii.
    public UstawieniaBazyWindow()
    {
        InitializeComponent();
    }

    public UstawieniaBazyWindow(UstawieniaBazyViewModel vm) : this()
    {
        DataContext = vm;
        vm.Zamknij += ok => Close(ok);
    }
}