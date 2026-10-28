using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EwidencjaHomeLab.Data;
using EwidencjaHomeLab.Settings;
using EwidencjaHomeLab.ViewModels;
using YBNpgsql;

namespace EwidencjaHomeLab.ViewModels;

public partial class UstawieniaBazyViewModel : ViewModelBase
{
    public SslMode[] TrybySsl { get; } = Enum.GetValues<SslMode>();

    /// <summary>true = zapisz i zamknij, false = anuluj.</summary>
    public event Action<bool>? Zamknij;

    [ObservableProperty] private string _host = "";
    [ObservableProperty] private decimal? _port = 5432;
    [ObservableProperty] private string _database = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _password = "";
    [ObservableProperty] private bool _zapamietajHaslo;
    [ObservableProperty] private SslMode _trybSsl = SslMode.Prefer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Wolny))]
    private bool _zajety;

    public bool Wolny => !Zajety;

    public UstawieniaBazyViewModel(DbSettings s)
    {
        Host = s.Host;
        Port = s.Port;
        Database = s.Database;
        Username = s.Username;
        Password = s.Password ?? "";
        ZapamietajHaslo = s.ZapamietajHaslo;
        TrybSsl = s.TrybSsl;
    }

    public DbSettings DoUstawien() => new()
    {
        Host = Host.Trim(),
        Port = (int)(Port ?? 5432),
        Database = Database.Trim(),
        Username = Username.Trim(),
        Password = Password,
        ZapamietajHaslo = ZapamietajHaslo,
        TrybSsl = TrybSsl
    };

    private string? Waliduj()
    {
        if (string.IsNullOrWhiteSpace(Host)) return "Podaj adres serwera.";
        if (Port is not { } p || p < 1 || p > 65535) return "Port musi być liczbą od 1 do 65535.";
        if (string.IsNullOrWhiteSpace(Database)) return "Podaj nazwę bazy.";
        if (string.IsNullOrWhiteSpace(Username)) return "Podaj nazwę użytkownika.";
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
        Status = "Łączenie…";
        try
        {
            await InwentarzRepository.TestujPolaczenieAsync(DoUstawien().BuildConnectionString());
            Status = "Połączenie działa.";
            return true;
        }
        catch (Exception ex)
        {
            Status = $"Nie udało się połączyć: {ex.Message}";
            return false;
        }
        finally
        {
            Zajety = false;
        }
    }

    [RelayCommand]
    private async Task Testuj() => await SprawdzAsync();

    [RelayCommand]
    private async Task Zapisz()
    {
        if (await SprawdzAsync())
            Zamknij?.Invoke(true);
    }

    [RelayCommand]
    private void Anuluj() => Zamknij?.Invoke(false);
}