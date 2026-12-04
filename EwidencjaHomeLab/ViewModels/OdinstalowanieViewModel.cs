using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>
/// Okno odinstalowania rozszerzenia z częścią bazodanową: zachowanie danych (domyślnie) albo ich usunięcie
/// według planu (bez CASCADE, z blokadami), z kopią zapasową i jawnym potwierdzeniem.
/// </summary>
public sealed partial class OdinstalowanieViewModel : ViewModelBase
{
    private readonly UninstallPreview _p;

    public OdinstalowanieViewModel(string nazwa, string wersja, string? profil, UninstallPreview preview)
    {
        _p = preview;
        Naglowek = Loc.T("uninst_header", nazwa, wersja);
        Baza = Loc.T("uninst_database", profil ?? "—", preview.State.Schema ?? "—", preview.State.InstalledVersion);

        var plan = preview.Delete;
        Obiekty = Loc.T("uninst_objects",
            plan.CountOf(SchemaObjectType.Table), plan.CountOf(SchemaObjectType.Column),
            plan.CountOf(SchemaObjectType.Index),
            plan.CountOf(SchemaObjectType.View) + plan.CountOf(SchemaObjectType.Function) +
            plan.CountOf(SchemaObjectType.Trigger) +
            plan.CountOf(SchemaObjectType.Sequence) + plan.CountOf(SchemaObjectType.Type), plan.RecordCount);

        ListaObiektow = string.Join("\n", plan.ToDrop.Take(40).Select(o => $"• {o.ObjectType} {o.Path}")) +
                        (plan.ToDrop.Count > 40 ? "\n…" : "");
        Polecenia = string.Join("\n", plan.Statements);
        Blokady = string.Join("\n", plan.Blockers.Select(b => "• " + b));
        Ostrzezenia = string.Join("\n", plan.Warnings.Concat(preview.Keep.Warnings).Distinct().Select(w => "• " + w));
    }

    public string Naglowek { get; }
    public string Baza { get; }
    public string Obiekty { get; }
    public string ListaObiektow { get; }
    public string Polecenia { get; }
    public string Blokady { get; }
    public string Ostrzezenia { get; }

    public bool MaBlokady => Blokady.Length > 0;
    public bool MaOstrzezenia => Ostrzezenia.Length > 0;
    public bool MoznaUsunac => _p.Delete.CanExecute;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MoznaOdinstalowac))]
    private bool _zachowaj = true;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MoznaOdinstalowac), nameof(PokazOpcjeUsuwania))]
    private bool _usun;

    [ObservableProperty] private bool _kopia = true;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MoznaOdinstalowac))]
    private bool _potwierdzone;

    public bool PokazOpcjeUsuwania => Usun;

    public bool MoznaOdinstalowac => Zachowaj || (Usun && Potwierdzone && MoznaUsunac);

    public event Action<UninstallChoice?>? Zamknij;

    [RelayCommand]
    private void Odinstaluj()
    {
        if (!MoznaOdinstalowac) return;
        Zamknij?.Invoke(Usun
            ? new UninstallChoice(UninstallPolicy.DeleteData, Kopia)
            : new UninstallChoice(UninstallPolicy.KeepData, false));
    }

    [RelayCommand]
    private void Anuluj()
    {
        Zamknij?.Invoke(null);
    }
}