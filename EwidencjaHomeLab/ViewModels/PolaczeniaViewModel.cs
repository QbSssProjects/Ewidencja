using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Database.Connections;
using EwidencjaHomeLab.Localization;
using EwidencjaHomeLab.Models;
using YBNpgsql;

namespace EwidencjaHomeLab.ViewModels;

/// <summary>
/// Panel połączeń: lista zapisanych profili (dropdown), dodawanie/edycja/usuwanie, test, profil domyślny,
/// połączenie i rozłączenie. Hasła trafiają do magazynu sekretów systemu, nigdy do pliku profili.
/// </summary>
public partial class PolaczeniaViewModel : ViewModelBase
{
    private readonly HostDatabase _db;
    private readonly MainWindowViewModel _main;
    private string? _edytowanyId;

    public ObservableCollection<ConnectionProfile> Profile { get; } = new();
    public ObservableCollection<Pozycja> TrybySsl { get; } = new();
    public IReadOnlyList<string> Dostawcy => DatabaseProviders.All;

    /// <summary>Okno Tak/Nie (ustawia je okno).</summary>
    public Func<string, Task<bool>>? Potwierdz { get; set; }

    public event Action? Zamknij;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(MoznaEdytowac), nameof(OpisWybranego))]
    private ConnectionProfile? _wybrany;

    [ObservableProperty] private string _hasloSesji = "";

    // ---------- formularz ----------
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(NieEdycja))]
    private bool _edycja;

    [ObservableProperty] private string _nazwa = "";
    [ObservableProperty] private string _dostawca = DatabaseProviders.PostgreSql;
    [ObservableProperty] private string _host = "localhost";
    [ObservableProperty] private decimal? _port = 5432;
    [ObservableProperty] private string _baza = "";
    [ObservableProperty] private string _uzytkownik = "";
    [ObservableProperty] private string _haslo = "";
    [ObservableProperty] private bool _zapamietajHaslo = true;
    [ObservableProperty] private string _uzytkownikMigracji = "";
    [ObservableProperty] private string _hasloMigracji = "";

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TrybSslPozycja))]
    private SslMode _trybSsl = SslMode.Prefer;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Wolny))]
    private bool _zajety;

    [ObservableProperty] private string _wynikTestu = "";

    public bool Wolny => !Zajety;
    public bool NieEdycja => !Edycja;
    public bool MoznaEdytowac => Wybrany is not null;

    public bool AutoPolaczenie
    {
        get => _db.Document.AutoConnectOnStartup;
        set
        {
            _db.Document.AutoConnectOnStartup = value;
            _db.Save();
            _db.Audit.Record("connection.settings", true, "auto_connect", value.ToString());
            OnPropertyChanged();
        }
    }

    public string SekretyInfo => _db.Profiles.Secrets.IsPersistent
        ? Loc.T("conn_secret_store", _db.Profiles.Secrets.Name)
        : Loc.T("conn_secret_session_only");

    public string AktywnyOpis => _db.Active is { } a
        ? Loc.T("conn_active", a.DisplayName, a.DatabaseName, $"{a.Host}:{a.Port}",
            a.LastSuccessfulConnectionAt?.ToLocalTime().ToString("dd.MM.yyyy HH:mm") ?? "—")
        : Loc.T("conn_not_connected");

    public string OpisWybranego => Wybrany is { } p
        ? $"{p.Provider} · {p.Description} · SSL: {p.SslMode}" +
          (p.HasMigrationAccount ? $" · {Loc.T("conn_migration_account")}: {p.MigrationUsername}" : "") +
          (_db.HasStoredSecret(p) ? "" : $"\n{Loc.T("conn_password_needed")}")
        : "";

    public Pozycja? TrybSslPozycja
    {
        get => TrybySsl.FirstOrDefault(p => p.Kod == TrybSsl.ToString());
        set
        {
            if (value is not null && Enum.TryParse<SslMode>(value.Kod, out var t)) TrybSsl = t;
        }
    }

    public PolaczeniaViewModel(HostDatabase db, MainWindowViewModel main)
    {
        _db = db;
        _main = main;
        foreach (var tryb in Enum.GetValues<SslMode>())
        {
            var klucz = "ssl_" + tryb.ToString().ToLowerInvariant();
            TrybySsl.Add(new Pozycja(tryb.ToString(), Loc.Instance.Ma(klucz) ? Loc.T(klucz) : tryb.ToString()));
        }

        Odswiez(_db.Active?.Id ?? _db.Preferred?.Id);
        _db.ActiveChanged += () => OnPropertyChanged(nameof(AktywnyOpis));
        if (Profile.Count == 0) Dodaj();
    }

    private void Odswiez(string? zaznacz)
    {
        Profile.Clear();
        foreach (var p in _db.Document.Profiles.OrderByDescending(p => p.IsDefault)
                     .ThenBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase))
            Profile.Add(p);
        Wybrany = Profile.FirstOrDefault(p => p.Id == zaznacz) ?? Profile.FirstOrDefault();
        OnPropertyChanged(nameof(AktywnyOpis));
    }

    // ---------- edycja ----------

    [RelayCommand]
    private void Dodaj()
    {
        _edytowanyId = null;
        Nazwa = "";
        Dostawca = DatabaseProviders.PostgreSql;
        Host = "localhost";
        Port = 5432;
        Baza = "";
        Uzytkownik = "";
        Haslo = "";
        ZapamietajHaslo = _db.Profiles.Secrets.IsPersistent;
        UzytkownikMigracji = "";
        HasloMigracji = "";
        TrybSsl = SslMode.Prefer;
        WynikTestu = "";
        Edycja = true;
    }

    [RelayCommand]
    private void Edytuj()
    {
        if (Wybrany is not { } p) return;
        _edytowanyId = p.Id;
        Nazwa = p.DisplayName;
        Dostawca = p.Provider;
        Host = p.Host;
        Port = p.Port;
        Baza = p.DatabaseName;
        Uzytkownik = p.Username;
        Haslo = ""; // puste = bez zmiany zapamiętanego hasła
        ZapamietajHaslo = p.SecretReference is not null;
        UzytkownikMigracji = p.MigrationUsername ?? "";
        HasloMigracji = "";
        TrybSsl = p.SslMode;
        WynikTestu = "";
        Edycja = true;
    }

    [RelayCommand]
    private void AnulujEdycje()
    {
        Edycja = false;
        WynikTestu = "";
        if (Profile.Count == 0) Zamknij?.Invoke();
    }

    private ConnectionProfile ZFormularza(ConnectionProfile? bazowy)
    {
        var p = bazowy?.Clone() ?? new ConnectionProfile();
        p.DisplayName = Nazwa.Trim();
        p.Provider = Dostawca;
        p.Host = Host.Trim();
        p.Port = (int)(Port ?? 5432);
        p.DatabaseName = Baza.Trim();
        p.Username = Uzytkownik.Trim();
        p.SslMode = TrybSsl;
        p.MigrationUsername = Nz(UzytkownikMigracji);
        return p;
    }

    [RelayCommand]
    private void ZapiszProfil()
    {
        var bazowy = _db.Find(_edytowanyId);
        var p = ZFormularza(bazowy);
        if (p.Validate() is { Count: > 0 } bledy)
        {
            Status = string.Join(" ", bledy.Select(Loc.T));
            return;
        }

        if (_db.Document.Profiles.Any(x =>
                x.Id != p.Id && string.Equals(x.DisplayName, p.DisplayName, StringComparison.CurrentCultureIgnoreCase)))
        {
            Status = Loc.T("val_profile_name_taken");
            return;
        }

        var uwagi = new List<string>();
        if (Haslo.Length > 0 || !ZapamietajHaslo)
        {
            if (Haslo.Length > 0)
            {
                p.SecretReference = _db.Profiles.StoreSecret(ConnectionProfile.RuntimeSecretKey(p.Id), Haslo,
                    ZapamietajHaslo, out var w1);
            }
            else
            {
                _db.Profiles.Secrets.Delete(ConnectionProfile.RuntimeSecretKey(p.Id));
                p.SecretReference = null;
            }

            if (Haslo.Length > 0 && ZapamietajHaslo && p.SecretReference is null)
                uwagi.Add(Loc.T("conn_secret_not_saved"));
        }

        if (!p.HasMigrationAccount)
        {
            _db.Profiles.Secrets.Delete(ConnectionProfile.MigrationSecretKey(p.Id));
            p.MigrationSecretReference = null;
        }
        else if (HasloMigracji.Length > 0)
        {
            p.MigrationSecretReference = _db.Profiles.StoreSecret(ConnectionProfile.MigrationSecretKey(p.Id),
                HasloMigracji, ZapamietajHaslo, out _);
        }

        if (bazowy is null)
        {
            if (_db.Document.Profiles.Count == 0) p.IsDefault = true;
            _db.Document.Profiles.Add(p);
        }
        else
        {
            if (_db.Active?.Id == p.Id && (bazowy.Host != p.Host || bazowy.Port != p.Port ||
                                           bazowy.DatabaseName != p.DatabaseName || bazowy.Username != p.Username))
                uwagi.Add(Loc.T("conn_reconnect_to_apply"));
            _db.Document.Profiles[_db.Document.Profiles.IndexOf(bazowy)] = p;
        }

        _db.Save();
        _db.Audit.Record(bazowy is null ? "connection.profile.add" : "connection.profile.edit", true, null,
            p.Description, p.Id);
        Haslo = HasloMigracji = "";
        Edycja = false;
        Odswiez(p.Id);
        Status = string.Join(" ", new[] { Loc.T("conn_profile_saved", p.DisplayName) }.Concat(uwagi));
    }

    [RelayCommand]
    private async Task Usun()
    {
        if (Wybrany is not { } p) return;
        if (_db.Active?.Id == p.Id)
        {
            Status = Loc.T("conn_delete_active");
            return;
        }

        if (Potwierdz is null || !await Potwierdz(Loc.T("conn_delete_confirm", p.DisplayName))) return;

        _db.Profiles.DeleteSecrets(p);
        _db.Document.Profiles.Remove(p);
        if (p.IsDefault && _db.Document.Profiles.FirstOrDefault() is { } next) next.IsDefault = true;
        _db.Save();
        _db.Audit.Record("connection.profile.delete", true, null, p.Description, p.Id);
        Odswiez(null);
        Status = Loc.T("conn_profile_deleted", p.DisplayName);
    }

    [RelayCommand]
    private void UstawDomyslny()
    {
        if (Wybrany is not { } p) return;
        foreach (var x in _db.Document.Profiles) x.IsDefault = x.Id == p.Id;
        _db.Save();
        Odswiez(p.Id);
        Status = Loc.T("conn_default_set", p.DisplayName);
    }

    // ---------- test i połączenie ----------

    [RelayCommand]
    private async Task Testuj()
    {
        ConnectionProfile p;
        string? haslo, hasloMigracji;
        if (Edycja)
        {
            p = ZFormularza(_db.Find(_edytowanyId));
            if (p.Validate() is { Count: > 0 } bledy)
            {
                Status = string.Join(" ", bledy.Select(Loc.T));
                return;
            }

            haslo = Haslo.Length > 0 ? Haslo : _db.Factory.ResolvePassword(p, ConnectionPurpose.Runtime);
            hasloMigracji = HasloMigracji.Length > 0
                ? HasloMigracji
                : _db.Factory.ResolvePassword(p, ConnectionPurpose.Migration);
        }
        else if (Wybrany is { } w)
        {
            p = w;
            haslo = HasloSesji.Length > 0 ? HasloSesji : _db.Factory.ResolvePassword(p, ConnectionPurpose.Runtime);
            hasloMigracji = _db.Factory.ResolvePassword(p, ConnectionPurpose.Migration);
        }
        else
        {
            return;
        }

        Zajety = true;
        Status = Loc.T("st_testing");
        WynikTestu = "";
        try
        {
            var r = await Task.Run(() => DatabaseCapabilityDetector.TestAsync(p, haslo, hasloMigracji));
            _db.Audit.Record("connection.test", r.Success, null, r.Error, p.Id);
            if (!r.Success)
            {
                Status = Loc.T("st_conn_fail", r.Error);
                return;
            }

            var c = r.Capabilities!;
            var linie = new List<string>
            {
                Loc.T("conn_test_engine", c.ProviderName, c.ServerVersionNum),
                Loc.T("conn_test_db", c.DatabaseName, c.CurrentUser),
                Loc.T(c.CanReadCatalog ? "conn_test_catalog_ok" : "conn_test_catalog_fail"),
                Loc.T(c.CanMigrate ? "conn_test_ddl_yes" : "conn_test_ddl_no"),
                Loc.T(c.MetaSchemaExists ? "conn_test_meta_yes" : "conn_test_meta_no")
            };
            if (c.IsSuperuser) linie.Add(Loc.T("conn_test_superuser"));
            if (r.MigrationAccountOk is { } ok)
                linie.Add(ok ? Loc.T("conn_test_migration_ok") : Loc.T("conn_test_migration_fail", r.MigrationError));
            if (!string.Equals(c.ProviderName, p.Provider, StringComparison.Ordinal))
                linie.Add(Loc.T("conn_test_provider_mismatch", p.Provider, c.ProviderName));

            WynikTestu = string.Join("\n", linie);
            Status = Loc.T("st_conn_ok");
        }
        finally
        {
            Zajety = false;
        }
    }

    [RelayCommand]
    private async Task Polacz()
    {
        if (Wybrany is not { } p) return;

        // bez hasła też próbujemy: serwer może uwierzytelniać inaczej (trust/peer/certyfikat)
        var bezHasla = HasloSesji.Length == 0 && !_db.HasStoredSecret(p);
        if (HasloSesji.Length > 0)
            _db.Profiles.SessionSecrets.TrySave(ConnectionProfile.RuntimeSecretKey(p.Id), HasloSesji, out _);

        Zajety = true;
        try
        {
            var ok = await _main.PolaczAsync(p);
            Status = ok || !bezHasla ? _main.Status : _main.Status + " " + Loc.T("conn_password_needed");
            if (ok)
            {
                HasloSesji = "";
                Zamknij?.Invoke();
            }
        }
        finally
        {
            Zajety = false;
            OnPropertyChanged(nameof(AktywnyOpis));
        }
    }

    [RelayCommand]
    private async Task Rozlacz()
    {
        await _main.RozlaczAsync();
        Status = _main.Status;
        OnPropertyChanged(nameof(AktywnyOpis));
    }

    [RelayCommand]
    private void Zamknijokno()
    {
        Zamknij?.Invoke();
    }

    /// <summary>Eksport konfiguracji profili – bez haseł i odwołań do magazynu sekretów.</summary>
    public string Eksport()
    {
        _db.Audit.Record("connection.export", true, null, $"{_db.Document.Profiles.Count} profiles");
        return _db.Profiles.Export(_db.Document);
    }
}