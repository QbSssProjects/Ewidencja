using Avalonia.Controls;
using Avalonia.Platform.Storage;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.ViewModels;

namespace EwidencjaHomeLab.Views;

/// <summary>Menedżer rozszerzeń.</summary>
public partial class MenedzerRozszerzenWindow : Window
{
    /// <summary>Konstruktor dla loadera/previewera Avalonii.</summary>
    public MenedzerRozszerzenWindow()
    {
        InitializeComponent();
    }

    /// <summary>Okno dla podanego modelu widoku.</summary>
    public MenedzerRozszerzenWindow(MenedzerRozszerzenViewModel vm) : this()
    {
        DataContext = vm;
        vm.Potwierdz = async tresc =>
            await new PytanieWindow(Loc.T("win_extmgr_title"), tresc).ShowDialog<bool?>(this) == true;
        vm.WybierzOdinstalowanie = async u => await new OdinstalowanieWindow(u).ShowDialog<UninstallChoice?>(this);
        vm.WybierzPlik = async () =>
        {
            var pliki = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = Loc.T("dlg_pick_extension"),
                AllowMultiple = false,
                FileTypeFilter = new[]
                    { new FilePickerFileType(Loc.T("ft_extension_package")) { Patterns = new[] { "*.zip" } } }
            });
            return pliki.Count == 1 ? pliki[0].TryGetLocalPath() : null;
        };
    }
}