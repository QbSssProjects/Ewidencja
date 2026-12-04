using Avalonia.Controls;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.Views;

/// <summary>Wybór polityki danych przy odinstalowaniu rozszerzenia.</summary>
public partial class OdinstalowanieWindow : Window
{
    /// <summary>Konstruktor dla loadera/previewera Avalonii.</summary>
    public OdinstalowanieWindow()
    {
        InitializeComponent();
    }

    /// <summary>Okno dla podanego podglądu.</summary>
    public OdinstalowanieWindow(OdinstalowanieViewModel vm) : this()
    {
        DataContext = vm;
        vm.Zamknij += wynik => Close(wynik);
    }
}