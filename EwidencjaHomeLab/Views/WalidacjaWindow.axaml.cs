using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using EwidencjaHomeLab.Database;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.Views;

/// <summary>Raport walidacji schematu i decyzja: naprawa, połączenie, skrypt dla administratora.</summary>
public partial class WalidacjaWindow : Window
{
    /// <summary>Konstruktor dla loadera/previewera Avalonii.</summary>
    public WalidacjaWindow()
    {
        InitializeComponent();
    }

    /// <summary>Okno dla podanego raportu.</summary>
    public WalidacjaWindow(WalidacjaViewModel vm) : this()
    {
        DataContext = vm;
        vm.Zamknij += d => Close(d);
    }

    private async void ZapiszSkrypt(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not WalidacjaViewModel vm) return;

        var plik = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("dlg_save_script"),
            SuggestedFileName = $"ehm-repair-{vm.Profil.DatabaseName}-{DateTime.Now:yyyyMMdd-HHmm}.sql",
            DefaultExtension = "sql",
            FileTypeChoices = new[] { new FilePickerFileType("SQL") { Patterns = new[] { "*.sql" } } }
        });
        if (plik is null) return;

        await using var s = await plik.OpenWriteAsync();
        if (s.CanSeek) s.SetLength(0);
        await using var w = new StreamWriter(s);
        await w.WriteAsync(vm.Skrypt());
        vm.Status = Loc.T("st_script_saved", plik.Name);
    }
}