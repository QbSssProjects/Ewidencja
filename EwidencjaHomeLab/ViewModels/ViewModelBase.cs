using CommunityToolkit.Mvvm.ComponentModel;
using YBNpgsql;

namespace EwidencjaHomeLab.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    [ObservableProperty] private string _status = "";

    /// <summary>Wykonuje akcję i zamienia wyjątki (np. naruszenie UNIQUE/FK) na czytelny status.</summary>
    protected async Task RunAsync(Func<Task> action, string? okMessage = null)
    {
        try
        {
            await action();
            if (okMessage is not null) Status = okMessage;
        }
        catch (PostgresException ex)
        {
            Status = $"Błąd bazy: {ex.MessageText}";
        }
        catch (Exception ex)
        {
            Status = $"Błąd: {ex.Message}";
        }
    }

    /// <summary>Pusty/biały tekst -> null (do kolumn opcjonalnych).</summary>
    protected static string? Nz(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}