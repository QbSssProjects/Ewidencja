using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Models;
using EwidencjaHomeLab.Settings;
using YBNpgsql;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

public partial class UstawieniaBazyViewModel : ViewModelBase
{
    /// <summary>Tryby SSL z przetłumaczonymi nazwami (Kod = nazwa wartości SslMode).</summary>
    public ObservableCollection<Pozycja> TrybySsl { get; } = new();

    /// <summary>true = zapisz i zamknij, false = anuluj.</summary>
    public event Action<bool>? Zamknij;

    [ObservableProperty] private string _host = "";
    [ObservableProperty] private decimal? _port = 5432;
    [ObservableProperty] private string _database = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _zapamietajHaslo;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(TrybSslPozycja))]
    private SslMode _trybSsl = SslMode.Prefer;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(Wolny))]
    private bool _zajety;

    public bool Wolny => !Zajety;

    /// <summary>Wybrany tryb SSL jako pozycja listy (ComboBox wiąże ten element).</summary>
    public Pozycja? TrybSslPozycja
    {
        get => TrybySsl.FirstOrDefault(p => p.Kod == TrybSsl.ToString());
        set
        {
            if (value is not null && Enum.TryParse<SslMode>(value.Kod, out var tryb))
                TrybSsl = tryb;
        }
    }

    public UstawieniaBazyViewModel(DbSettings s)
    {
        foreach (var tryb in Enum.GetValues<SslMode>())
        {
            var klucz = "ssl_" + tryb.ToString().ToLowerInvariant();
            TrybySsl.Add(new Pozycja(tryb.ToString(), Loc.Instance.Ma(klucz) ? Loc.T(klucz) : tryb.ToString()));
        }

        Host = s.Host;
        Port = s.Port;
        Database = s.Database;
        Username = s.Username;
        Password = s.Password ?? "";
        ZapamietajHaslo = s.ZapamietajHaslo;
        TrybSsl = s.TrybSsl;
    }

    public DbSettings DoUstawien()
    {
        return new DbSettings
        {
            Host = Host.Trim(),
            Port = (int)(Port ?? 5432),
            Database = Database.Trim(),
            Username = Username.Trim(),
            Password = Password,
            ZapamietajHaslo = ZapamietajHaslo,
            TrybSsl = TrybSsl
        };
    }

    private string? Waliduj()
    {
        if (string.IsNullOrWhiteSpace(Host)) return Loc.T("val_host");
        if (Port is not { } p || p < 1 || p > 65535) return Loc.T("val_port");
        if (string.IsNullOrWhiteSpace(Database)) return Loc.T("val_database");
        if (string.IsNullOrWhiteSpace(Username)) return Loc.T("val_user");
        return null;
    }

    private async Task<bool> SprawdzAsync()
    {
        if (Waliduj() is { } blad)
        {
            Status = blad;
            return false;
        }

        Zajety = true;
        Status = Loc.T("st_testing");
        try
        {
            await InwentarzRepository.TestujPolaczenieAsync(DoUstawien().BuildConnectionString());
            Status = Loc.T("st_conn_ok");
            return true;
        }
        catch (Exception ex)
        {
            Status = Loc.T("st_conn_fail", ex.Message);
            return false;
        }
        finally
        {
            Zajety = false;
        }
    }

    [RelayCommand]
    private async Task Testuj()
    {
        await SprawdzAsync();
    }

    [RelayCommand]
    private async Task Zapisz()
    {
        if (await SprawdzAsync())
            Zamknij?.Invoke(true);
    }

    [RelayCommand]
    private void Anuluj()
    {
        Zamknij?.Invoke(false);
    }
}