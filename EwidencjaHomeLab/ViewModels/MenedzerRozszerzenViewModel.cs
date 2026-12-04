using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Database.Schema;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Manager;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>Wiersz listy rozszerzeń.</summary>
public sealed class RozszerzenieWiersz
{
    public RozszerzenieWiersz(InstalledExtension ext)
    {
        Ext = ext;
    }

    public InstalledExtension Ext { get; }
    public string Nazwa => Ext.Manifest?.Name ?? Ext.Name;
    public string Wersja => Ext.Manifest?.Version ?? "—";
    public string Zrodlo => Loc.T(Ext.Source == ExtensionSource.User ? "ext_source_user" : "ext_source_bundled");

    public string Stan =>
        Ext.Hidden ? Loc.T("ext_state_hidden") : Loc.T("ext_state_" + Ext.State.ToString().ToLowerInvariant());
}

/// <summary>Uprawnienie rozszerzenia w panelu szczegółów (przełącznik działa od razu).</summary>
public sealed partial class UprawnienieWiersz : ObservableObject
{
    private readonly Action<bool> _set;

    public UprawnienieWiersz(string nazwa, bool przyznane, bool dozwolone, Action<bool> set)
    {
        Nazwa = nazwa;
        _przyznane = przyznane;
        Dozwolone = dozwolone;
        _set = set;
    }

    public string Nazwa { get; }
    public string Opis => Loc.T("perm_" + Nazwa) + (Dozwolone ? "" : " " + Loc.T("perm_never_granted"));
    public bool Dozwolone { get; }

    [ObservableProperty] private bool _przyznane;

    partial void OnPrzyznaneChanged(bool value)
    {
        _set(value);
    }
}

/// <summary>Dane pozostawione w aktywnej bazie przez rozszerzenie, którego pakietu już nie ma.</summary>
public sealed record PozostawioneDane(
    string ExtensionId,
    string? Schema,
    string SchemaVersion,
    DateTimeOffset UpdatedAt)
{
    public override string ToString()
    {
        return $"{ExtensionId} · {Schema} · v{SchemaVersion} · {UpdatedAt.ToLocalTime():dd.MM.yyyy}";
    }
}

/// <summary>
/// Menedżer rozszerzeń: lista, instalacja z pliku, aktualizacja, włączanie, uprawnienia, stan schematu w aktywnej bazie,
/// aktualizacja schematu, odinstalowanie i dane pozostawione.
/// </summary>
public sealed partial class MenedzerRozszerzenViewModel : ViewModelBase
{
    private readonly ExtensionManager _m;
    private readonly Func<string?> _profil;

    public MenedzerRozszerzenViewModel(ExtensionManager m, Func<string?> profil)
    {
        _m = m;
        _profil = profil;
        _m.Changed += () => Dispatcher.UIThread.Post(Przeladuj);
        Przeladuj();
    }

    public ObservableCollection<RozszerzenieWiersz> Lista { get; } = new();
    public ObservableCollection<UprawnienieWiersz> Uprawnienia { get; } = new();
    public ObservableCollection<PozostawioneDane> Pozostawione { get; } = new();

    public Func<string, Task<bool>>? Potwierdz { get; set; }
    public Func<OdinstalowanieViewModel, Task<UninstallChoice?>>? WybierzOdinstalowanie { get; set; }
    public Func<Task<string?>>? WybierzPlik { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(JestWybrany), nameof(MoznaWlaczyc), nameof(MoznaPrzywrocic), nameof(TekstWlacz))]
    private RozszerzenieWiersz? _wybrany;

    [ObservableProperty] private PozostawioneDane? _wybranePozostawione;
    [ObservableProperty] private string _szczegoly = "";
    [ObservableProperty] private string _schemat = "";
    [ObservableProperty] private string _historia = "";
    [ObservableProperty] private bool _moznaAktualizowacSchemat;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Wolny))]
    private bool _zajety;

    public bool Wolny => !Zajety;
    public bool JestWybrany => Wybrany is not null;
    public bool MoznaWlaczyc => Wybrany?.Ext is { Manifest: not null, Hidden: false };
    public bool MoznaPrzywrocic => Wybrany?.Ext.Hidden == true;
    public bool MaPozostawione => Pozostawione.Count > 0;

    public string TekstWlacz => Wybrany?.Ext.State is ExtensionState.Running or ExtensionState.Starting
        ? Loc.T("btn_disable")
        : Loc.T("btn_enable");

    public string BazaOpis => _profil() is { } p ? Loc.T("extmgr_active_db", p) : Loc.T("extmgr_no_db");

    private void Przeladuj()
    {
        var id = Wybrany?.Ext.Id;
        Lista.Clear();
        foreach (var e in _m.Extensions) Lista.Add(new RozszerzenieWiersz(e));
        Wybrany = Lista.FirstOrDefault(r => r.Ext.Id == id) ?? Lista.FirstOrDefault();
        OnPropertyChanged(nameof(BazaOpis));
        _ = WczytajPozostawioneAsync();
    }

    partial void OnWybranyChanged(RozszerzenieWiersz? value)
    {
        _ = WczytajSzczegolyAsync(value);
    }

    private async Task WczytajSzczegolyAsync(RozszerzenieWiersz? w)
    {
        Uprawnienia.Clear();
        Schemat = "";
        Historia = "";
        MoznaAktualizowacSchemat = false;
        if (w is null)
        {
            Szczegoly = "";
            return;
        }

        var e = w.Ext;
        if (e.Manifest is not { } m)
        {
            Szczegoly = Loc.T("ext_invalid", e.Name, e.Error);
            return;
        }

        Szczegoly = string.Join("\n", new[]
        {
            $"{m.Name} {m.Version} · {m.Id}",
            Loc.T("extmgr_author", m.Author ?? "—"),
            m.Description,
            Loc.T("extmgr_api", m.ApiVersion),
            Loc.T("extmgr_location", e.Directory),
            e.Error is null ? null : Loc.T("extmgr_error", e.Error)
        }.Where(s => !string.IsNullOrWhiteSpace(s)));

        foreach (var p in m.Permissions)
        {
            var perm = p;
            Uprawnienia.Add(new UprawnienieWiersz(perm, _m.IsGranted(e, perm), !Permissions.NeverGranted.Contains(perm),
                v => _m.SetPermission(e, perm, v)));
        }

        try
        {
            var h = await _m.HistoryAsync(e.Id);
            if (ReferenceEquals(w, Wybrany))
                Historia = h.Count == 0 ? Loc.T("extmgr_no_history") : string.Join("\n", h);
        }
        catch
        {
            Historia = Loc.T("extmgr_no_history");
        }

        if (m.Database is null)
        {
            Schemat = Loc.T("extmgr_no_schema");
            return;
        }

        if (!_m.HasActiveDatabase)
        {
            Schemat = Loc.T("extmgr_schema_no_db", m.Database.Schema, m.Database.SchemaVersion);
            return;
        }

        try
        {
            var state = await _m.SchemaStateAsync(e);
            var obiekty = state.State is "NotInstalled"
                ? Array.Empty<ExtensionSchemaObjectDto>()
                : await _m.OwnedObjectsAsync(e.Id);
            if (!ReferenceEquals(w, Wybrany)) return;

            var licz = string.Join(", ", obiekty.GroupBy(o => o.ObjectType).Select(g => $"{g.Key}: {g.Count()}"));
            Schemat = Loc.T("extmgr_schema", state.Schema, state.InstalledVersion, state.TargetVersion,
                Loc.T("schema_state_" + state.State),
                licz.Length == 0 ? "—" : licz);
            MoznaAktualizowacSchemat = state.State == "MigrationRequired";
        }
        catch (Exception ex)
        {
            Schemat = Loc.T("ext_schema_unavailable") + " " + ex.Message;
        }
    }

    private async Task WczytajPozostawioneAsync()
    {
        Pozostawione.Clear();
        try
        {
            foreach (var i in await _m.InstallationsAsync())
                if (i.State == InstallState.Retained && _m.Extensions.All(e => e.Id != i.ExtensionId || e.Hidden))
                    Pozostawione.Add(new PozostawioneDane(i.ExtensionId, i.SchemaName, i.SchemaVersion, i.UpdatedAt));
        }
        catch
        {
            // brak dostępu do ehm_meta: sekcja zostaje pusta
        }

        OnPropertyChanged(nameof(MaPozostawione));
    }

    private async Task Wykonaj(Func<Task> akcja)
    {
        Zajety = true;
        try
        {
            await akcja();
        }
        catch (Exception ex)
        {
            Status = ex.Message;
        }
        finally
        {
            Zajety = false;
        }
    }

    [RelayCommand]
    private void Odswiez()
    {
        _m.Discover();
        Status = "";
    }

    [RelayCommand]
    private Task WlaczWylacz()
    {
        return Wykonaj(async () =>
        {
            if (Wybrany?.Ext is not { } e) return;
            await _m.ToggleAsync(e);
            Status = e.Error ?? Loc.T("ext_state_" + e.State.ToString().ToLowerInvariant());
            await WczytajSzczegolyAsync(Wybrany);
        });
    }

    [RelayCommand]
    private Task Zainstaluj()
    {
        return Wykonaj(async () =>
        {
            if (WybierzPlik is null || await WybierzPlik() is not { } plik) return;
            Status = Loc.T("st_installing");
            Status = await _m.InstallAsync(plik);
        });
    }

    [RelayCommand]
    private Task AktualizujSchemat()
    {
        return Wykonaj(async () =>
        {
            if (Wybrany?.Ext is not { } e || Potwierdz is null) return;
            var plan = await _m.PreviewMigrationsAsync(e);
            if (plan.Steps.Count == 0) return;

            var destrukcyjna = plan.Steps.Any(s => s.Destructive);
            var kroki = string.Join("\n", plan.Steps.Select(s =>
                $"• {s.Id} ({s.From} → {s.To}){(s.Destructive ? " ⚠" : "")}\n    " +
                string.Join("\n    ", s.Operations.Take(10))));
            if (!await Potwierdz(Loc.T(destrukcyjna ? "extmgr_confirm_destructive" : "extmgr_confirm_migrate", e.Name,
                    kroki))) return;

            var r = await _m.ApplyMigrationsAsync(e, destrukcyjna);
            Status = r.Success
                ? Loc.T("ext_migration_done", e.Name, r.SchemaVersion)
                : Loc.T("ext_migration_failed", r.Error);
            await WczytajSzczegolyAsync(Wybrany);
        });
    }

    [RelayCommand]
    private Task Odinstaluj()
    {
        return Wykonaj(async () =>
        {
            if (Wybrany?.Ext is not { } e || Potwierdz is null) return;

            UninstallChoice? wybor = null;
            var podglad = e.Manifest is null ? null : await _m.PreviewUninstallAsync(e.Id, e.Package);
            if (podglad is not null && WybierzOdinstalowanie is not null)
            {
                wybor = await WybierzOdinstalowanie(new OdinstalowanieViewModel(e.Manifest!.Name, e.Manifest.Version,
                    _profil(), podglad));
                if (wybor is null) return;
            }
            else
            {
                var tekst = Loc.T("extmgr_confirm_uninstall", Wybrany.Nazwa);
                if (e.Manifest?.Database is not null && !_m.HasActiveDatabase)
                    tekst += "\n\n" + Loc.T("extmgr_uninstall_no_db");
                if (e.Source == ExtensionSource.Bundled) tekst += "\n\n" + Loc.T("extmgr_uninstall_bundled");
                if (!await Potwierdz(tekst)) return;
            }

            Status = await _m.UninstallAsync(e, wybor);
        });
    }

    [RelayCommand]
    private void Przywroc()
    {
        if (Wybrany?.Ext is { Hidden: true } e) _m.Restore(e);
    }

    [RelayCommand]
    private Task UsunPozostawione()
    {
        return Wykonaj(async () =>
        {
            if (WybranePozostawione is not { } d || WybierzOdinstalowanie is null) return;
            var podglad = await _m.PreviewUninstallAsync(d.ExtensionId, null);
            if (podglad is null) return;

            var vm = new OdinstalowanieViewModel(d.ExtensionId, "—", _profil(), podglad)
                { Zachowaj = false, Usun = true };
            var wybor = await WybierzOdinstalowanie(vm);
            if (wybor is not { Policy: UninstallPolicy.DeleteData }) return;

            Status = await _m.DeleteRetainedAsync(d.ExtensionId, wybor.Backup);
            await WczytajPozostawioneAsync();
        });
    }
}