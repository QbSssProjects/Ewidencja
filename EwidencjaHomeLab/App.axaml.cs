using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Settings;
using EwidencjaHomeLab.ViewModels;
using MainWindow = EwidencjaHomeLab.Views.MainWindow;

namespace EwidencjaHomeLab;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Żadnych danych do bazy w kodzie: repozytorium startuje "puste",
            // a połączenie ustawia MainWindowViewModel z pliku ustawień użytkownika
            // albo z okna Plik -> Połączenia z bazą danych.
            var repo = new InwentarzRepository();
            var db = new HostDatabase(); // profile połączeń (import starego settings.json bez zapisu hasła w pliku)
            var ui = new UiSettingsStore();

            // Język musi być ustawiony przed utworzeniem okna i modeli widoku.
            Loc.Instance.Inicjalizuj(ui.Load().Jezyk);

            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(repo, db, ui)
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}