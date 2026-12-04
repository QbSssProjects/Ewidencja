using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.Views;

/// <summary>Okno zarządzania profilami połączeń.</summary>
public partial class PolaczeniaWindow : Window
{
    /// <summary>Konstruktor dla loadera/previewera Avalonii.</summary>
    public PolaczeniaWindow()
    {
        InitializeComponent();
    }

    /// <summary>Okno dla podanego modelu widoku.</summary>
    public PolaczeniaWindow(PolaczeniaViewModel vm) : this()
    {
        DataContext = vm;
        vm.Zamknij += Close;
        vm.Potwierdz = async tresc =>
            await new PytanieWindow(Loc.T("win_conn_title"), tresc).ShowDialog<bool?>(this) == true;
    }

    private async void Eksportuj(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not PolaczeniaViewModel vm) return;

        var plik = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = Loc.T("dlg_export_profiles"),
            SuggestedFileName = "ewidencja-connection-profiles.json",
            DefaultExtension = "json",
            FileTypeChoices = new[] { FilePickerFileTypes.All }
        });
        if (plik is null) return;

        await using var s = await plik.OpenWriteAsync();
        if (s.CanSeek) s.SetLength(0);
        await using var w = new StreamWriter(s);
        await w.WriteAsync(vm.Eksport());
        vm.Status = Loc.T("st_profiles_exported", plik.Name);
    }
}