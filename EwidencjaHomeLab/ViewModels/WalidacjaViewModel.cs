using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Database;
using EwidencjaHomeLab.Database.Connections;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

public enum WalidacjaAkcja
{
    Anuluj,
    Napraw,
    PolaczMimoTo,
    Polacz
}

public sealed record WalidacjaDecyzja(WalidacjaAkcja Akcja, RepairOptions Opcje);

/// <summary>Jedna różnica w raporcie walidacji.</summary>
public sealed partial class RoznicaViewModel : ObservableObject
{
    public RoznicaViewModel(SchemaFinding f)
    {
        Finding = f;
    }

    public SchemaFinding Finding { get; }

    public string Waga => Finding.Severity switch
    {
        FindingSeverity.Error => "●",
        FindingSeverity.Warning => "▲",
        _ => "ℹ"
    };

    public string Klasa => Loc.T("dc_" + Finding.Class);

    public string Obiekt => $"{Finding.ObjectType} {Finding.Path}" +
                            (Finding.Component is "core" ? "" : $"  [{Finding.Component}]");

    public string Opis => Finding.Message;

    public string Szczegoly => string.Join("\n", new[]
    {
        Finding.Expected is null ? null : Loc.T("val_expected", Finding.Expected),
        Finding.Actual is null ? null : Loc.T("val_actual", Finding.Actual),
        Finding.Note,
        Finding.Repair is { } r
            ? (r.Automatic ? Loc.T("val_repair_auto") : Loc.T("val_repair_manual")) +
              (r.RequiresBackup ? " " + Loc.T("val_requires_backup") : "")
            : null
    }.Where(s => !string.IsNullOrWhiteSpace(s)));

    public bool MaSzczegoly => Szczegoly.Length > 0;

    /// <summary>Naprawa wymagająca jawnego potwierdzenia (pole wyboru w raporcie).</summary>
    public bool Reczna => Finding.Repair is { Automatic: false };

    [ObservableProperty] private bool _zaznaczona;
}

/// <summary>Raport walidacji bazy: klasyfikacja różnic, plan napraw, skrypt dla administratora i decyzja użytkownika.</summary>
public sealed partial class WalidacjaViewModel : ViewModelBase
{
    private readonly DatabaseLifecycleService _lifecycle;

    public WalidacjaViewModel(DatabaseLifecycleService lifecycle, ConnectionProfile profil, LifecycleCheck check,
        bool trybPolaczenia)
    {
        _lifecycle = lifecycle;
        Profil = profil;
        Check = check;
        TrybPolaczenia = trybPolaczenia;

        foreach (var f in check.Report.Findings
                     .OrderByDescending(f => f.Severity)
                     .ThenBy(f => f.Class == DifferenceClass.Retained)
                     .ThenBy(f => f.Path, StringComparer.Ordinal))
        {
            var item = new RoznicaViewModel(f);
            if (f.Severity == FindingSeverity.Info) Informacje.Add(item);
            else Problemy.Add(item);
        }
    }

    public ConnectionProfile Profil { get; }
    public LifecycleCheck Check { get; }
    public bool TrybPolaczenia { get; }

    public ObservableCollection<RoznicaViewModel> Problemy { get; } = new();
    public ObservableCollection<RoznicaViewModel> Informacje { get; } = new();

    public event Action<WalidacjaDecyzja>? Zamknij;

    [ObservableProperty] private bool _kopiaPotwierdzona;
    [ObservableProperty] private bool _pokazInformacje;

    public string Naglowek => Loc.T("val_header", Profil.DisplayName, Profil.DatabaseName,
        Check.Capabilities is { } c ? $"{c.ProviderName} {c.ServerVersionNum}" : "—");

    public string Podsumowanie
    {
        get
        {
            var r = Check.Report;
            var linie = new List<string>
            {
                Loc.T("val_summary",
                    r.Findings.Count(f => f.Severity == FindingSeverity.Error),
                    r.Findings.Count(f => f.Severity == FindingSeverity.Warning),
                    r.Count(DifferenceClass.Retained), r.Count(DifferenceClass.Unknown), r.AutomaticRepairs.Count,
                    r.ManualRepairs.Count)
            };
            if (Check.NeedsInitialMigration) linie.Add(Loc.T("val_empty_db"));
            if (Check.NeedsBaseline) linie.Add(Loc.T("val_needs_baseline"));
            if (!Check.CanRunDdl) linie.Add(Loc.T("val_no_ddl"));
            foreach (var n in r.Notes)
            {
                var key = "note_" + (n.Contains(':') ? n[..n.IndexOf(':')] : n);
                linie.Add(
                    Loc.Instance.Ma(key) ? Loc.T(key, n.Contains(':') ? n[(n.IndexOf(':') + 1)..].Trim() : "") : n);
            }

            if (r.Findings.Count == 0 && !Check.NeedsInitialMigration) linie.Add(Loc.T("val_all_ok"));
            return string.Join("\n", linie);
        }
    }

    public bool MoznaNaprawic => Check.Connected && (Check.HasRepairs || Problemy.Any(p => p.Reczna)) &&
                                 (Check.CanRunDdl || Check.NeedsBaseline || Check.Report.AutomaticRepairs.All(f =>
                                     f.Repair!.Statements.All(s => s.StartsWith("GRANT"))));

    public bool MoznaPolaczyc => TrybPolaczenia && Check.CanActivate;

    /// <summary>Połączenie mimo błędów: tylko gdy struktura istnieje (pusta baza zawsze wymaga inicjalizacji).</summary>
    public bool MoznaPolaczycMimoTo =>
        TrybPolaczenia && Check.Connected && !Check.CanActivate && !Check.NeedsInitialMigration;

    public bool MaReczne => Problemy.Any(p => p.Reczna);

    public string Skrypt()
    {
        return _lifecycle.BuildAdminScript(Profil, Check);
    }

    private RepairOptions Opcje()
    {
        return new RepairOptions(KopiaPotwierdzona,
            Problemy.Where(p => p.Reczna && p.Zaznaczona).Select(p => p.Finding.Repair!.Id).ToHashSet());
    }

    [RelayCommand]
    private void Napraw()
    {
        if (Problemy.Any(p => p.Reczna && p.Zaznaczona && p.Finding.Repair!.RequiresBackup) && !KopiaPotwierdzona)
        {
            Status = Loc.T("val_backup_required");
            return;
        }

        Zamknij?.Invoke(new WalidacjaDecyzja(WalidacjaAkcja.Napraw, Opcje()));
    }

    [RelayCommand]
    private void Polacz()
    {
        Zamknij?.Invoke(new WalidacjaDecyzja(WalidacjaAkcja.Polacz, new RepairOptions()));
    }

    [RelayCommand]
    private void PolaczMimoTo()
    {
        Zamknij?.Invoke(new WalidacjaDecyzja(WalidacjaAkcja.PolaczMimoTo, new RepairOptions()));
    }

    [RelayCommand]
    private void Anuluj()
    {
        Zamknij?.Invoke(new WalidacjaDecyzja(WalidacjaAkcja.Anuluj, new RepairOptions()));
    }
}