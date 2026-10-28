using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Settings;
using EwidencjaHomeLab.ViewModels;
using EwidencjaHomeLab.ViewModels;
using EwidencjaHomeLab.Views;
using MainWindow = EwidencjaHomeLab.Views.MainWindow;

namespace EwidencjaHomeLab;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Żadnych danych do bazy w kodzie: repozytorium startuje "puste",
            // a połączenie ustawia MainWindowViewModel z pliku ustawień użytkownika
            // albo z okna Plik -> Ustawienia bazy danych.
            var repo = new InwentarzRepository();
            var store = new DbSettingsStore();

            desktop.MainWindow = new MainWindow
            {
                DataContext = new MainWindowViewModel(repo, store)
            };
        }

        base.OnFrameworkInitializationCompleted();
    }
}