namespace EwidencjaHomeLab.Database.Extensions;

/// <summary>Pole rekordu rozszerzenia, do którego odnosi się kryterium wyszukiwania zaawansowanego.</summary>
public enum ExtensionSearchField
{
    /// <summary>Kolumna identyfikatora (<c>idColumn</c> z manifestu).</summary>
    Id,

    /// <summary>Kolumna nazwy (<c>titleColumn</c> z manifestu).</summary>
    Title
}

/// <summary>Kryterium wyszukiwania zaawansowanego zastosowane do tabeli rozszerzenia.</summary>
/// <param name="Field">Pole, którego dotyczy kryterium.</param>
/// <param name="Exact">true = równość bez względu na wielkość liter, false = zawiera fragment.</param>
/// <param name="Value">Szukana wartość (dla identyfikatora kropki są zamieniane na ukośniki).</param>
public sealed record ExtensionSearchCriterion(ExtensionSearchField Field, bool Exact, string Value);

/// <summary>Trafienie wyszukiwania w tabeli rozszerzenia.</summary>
/// <param name="Id">Wartość kolumny identyfikatora.</param>
/// <param name="Title">Wartość kolumny nazwy (gdy pusta: identyfikator).</param>
/// <param name="MatchColumn">Nazwa pierwszej kolumny, w której znaleziono frazę; null, gdy nie da się wskazać.</param>
/// <param name="MatchValue">Wartość tej kolumny.</param>
/// <param name="Rank">0 = identyfikator równy frazie, 1 = fraza w nazwie, 2 = pozostałe dopasowania.</param>
public sealed record ExtensionSearchHit(string Id, string Title, string? MatchColumn, string? MatchValue, int Rank);