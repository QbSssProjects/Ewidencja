using Avalonia.Controls;
using Avalonia.Interactivity;

namespace EwidencjaHomeLab.Views;

/// <summary>Proste okno Tak / Nie / Anuluj. Wynik: true, false albo null (anulowanie lub zamknięcie okna).</summary>
public partial class PytanieWindow : Window
{
    public PytanieWindow() => InitializeComponent();

    public PytanieWindow(string tytul, string tresc) : this()
    {
        Title = tytul;
        Tresc.Text = tresc;
    }

    private void Tak(object? sender, RoutedEventArgs e) => Close(true);

    private void Nie(object? sender, RoutedEventArgs e) => Close(false);

    private void Anuluj(object? sender, RoutedEventArgs e) => Close(null);
}