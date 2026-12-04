using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using YBNpgsql;
using EwidencjaHomeLab.Localization;

namespace EwidencjaHomeLab.ViewModels;

public abstract partial class ViewModelBase : ObservableObject
{
    // Korzeń przestrzeni nazw projektu (np. "EwidencjaHomeLab"); brany z kodu, żeby nie zależeć od wielkości liter.
    private static readonly string KorzenNamespace = typeof(ViewModelBase).Namespace!.Split('.')[0];

    /// <summary>Tłumaczenia dla XAML-a: {Binding L[klucz]}.</summary>
    public Loc L => Loc.Instance;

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
            Status = Loc.T("err_db", ex.MessageText);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex); // pełny stos w oknie Debug/Output IDE
            Status = Loc.T("err_generic", ex.Message, Lokalizacja(ex));
        }
    }

    /// <summary>Typ wyjątku i pierwsze miejsce w naszym kodzie (plik:linia, gdy są symbole debugowania).</summary>
    private static string Lokalizacja(Exception ex)
    {
        var ramki = new StackTrace(ex, true).GetFrames() ?? Array.Empty<StackFrame>();

        var ramka = ramki.FirstOrDefault(f =>
            f.GetMethod()?.DeclaringType?.Namespace?.StartsWith(KorzenNamespace) == true);

        var plik = ramka?.GetFileName();
        if (ramka is not null && plik is not null)
            return Loc.T("err_in", ex.GetType().Name, $"{Path.GetFileName(plik)}:{ramka.GetFileLineNumber()}");

        var typ = ramka?.GetMethod()?.DeclaringType?.Name;
        return typ is null ? ex.GetType().Name : Loc.T("err_in", ex.GetType().Name, typ);
    }

    /// <summary>Pusty/biały tekst -> null (do kolumn opcjonalnych).</summary>
    protected static string? Nz(string? s)
    {
        return string.IsNullOrWhiteSpace(s) ? null : s.Trim();
    }
}