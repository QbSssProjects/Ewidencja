using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EwidencjaHomeLab.Views;

/// <summary>Proste okno Tak / Nie / Anuluj. Wynik: true, false albo null (anulowanie lub zamknięcie okna).</summary>
public partial class PytanieWindow : Window
{
    public PytanieWindow()
    {
        InitializeComponent();
    }

    public PytanieWindow(string tytul, string tresc) : this()
    {
        Title = tytul;
        Tresc.Text = tresc;
        Opened += (_, _) => LimitHeight();
    }

    private void Tak(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }

    private void Nie(object? sender, RoutedEventArgs e)
    {
        Close(false);
    }

    private void Anuluj(object? sender, RoutedEventArgs e)
    {
        Close(null);
    }

    private void LimitHeight()
    {
        var screen = Screens.ScreenFromVisual(this) ?? Screens.Primary;
        if (screen is null) return;
        MaxHeight = Math.Max(240, screen.WorkingArea.Height / screen.Scaling * 0.9);
    }
}