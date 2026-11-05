namespace EwidencjaHomeLab.Models;

public enum TypParametru { Tekst, Liczba, Wybor, Pojemnosc, TakNie, Data }

public static class TypParametruExt
{
    public static string ToDb(this TypParametru t) => t switch
    {
        TypParametru.Tekst => "tekst",
        TypParametru.Liczba => "liczba",
        TypParametru.Wybor => "wybor",
        TypParametru.Pojemnosc => "pojemnosc",
        TypParametru.TakNie => "tak_nie",
        TypParametru.Data => "data",
        _ => throw new ArgumentOutOfRangeException(nameof(t))
    };

    public static TypParametru FromDb(string s) => s switch
    {
        "tekst" => TypParametru.Tekst,
        "liczba" => TypParametru.Liczba,
        "wybor" => TypParametru.Wybor,
        "pojemnosc" => TypParametru.Pojemnosc,
        "tak_nie" => TypParametru.TakNie,
        "data" => TypParametru.Data,
        _ => throw new ArgumentOutOfRangeException(nameof(s), s, "Nieznany typ parametru")
    };
}

public sealed record Zestaw(string Id, string Nazwa, string? Opis)
{
    /// <summary>Pozycja "bez zestawu" w liście rozwijanej (Id puste = NULL w bazie).</summary>
    public static readonly Zestaw Brak = new("", "(brak zestawu)", null);

    public string Etykieta => Id.Length == 0 ? Nazwa : $"{Id}  {Nazwa}";
    public override string ToString() => Etykieta;
}

public sealed record RodzajUrzadzenia(long Id, string Nazwa, bool Wbudowany = false)
{
    /// <summary>Pozycja "bez rodzaju" w liście rozwijanej (Id 0 = NULL w bazie).</summary>
    public static readonly RodzajUrzadzenia Brak = new(0, "(brak rodzaju)");

    public override string ToString() => Wbudowany ? $"{Nazwa} (wbudowany)" : Nazwa;
}

public sealed record Urzadzenie(
    string Id, string Nazwa, string? Producent, string? Model, string? NumerSeryjny,
    string? ZestawId, long? RodzajId, string? RodzajNazwa)
{
    public override string ToString() =>
        RodzajNazwa is null ? $"{Id}  {Nazwa}" : $"{Id}  {Nazwa} ({RodzajNazwa})";
}

public sealed record DefinicjaParametru(long Id, string Nazwa, TypParametru Typ, string? JednostkaDomyslna)
{
    /// <summary>Rola parametru wbudowanego ("status"); null dla zwykłych parametrów.</summary>
    public string? Rola { get; init; }

    /// <summary>Lista rozwijana typu multi-choice: można zaznaczyć kilka opcji. Status jest zawsze pojedynczy.</summary>
    public bool Wielokrotny { get; init; }

    public string Etykieta =>
        (JednostkaDomyslna is null ? $"{Nazwa} ({Typ})" : $"{Nazwa} [{JednostkaDomyslna}] ({Typ})")
        + (Typ == TypParametru.Wybor && Wielokrotny ? " · wielokrotny" : "")
        + (Rola is null ? "" : " · wbudowany");
}

public sealed record OpcjaParametru(long Id, long ParametrId, string Wartosc)
{
    /// <summary>Dla opcji parametru statusu: jaki raport wywołuje zmiana na tę opcję; dla zwykłych opcji null.</summary>
    public string? TypRaportu { get; init; }

    public string Etykieta => TypRaportu is null
        ? Wartosc
        : $"{Wartosc}   →   {TypyRaportu.Nazwa(TypRaportu)}";

    public override string ToString() => Wartosc;
}

/// <summary>Jednostka z katalogu. Mnożnik przelicza ją na jednostkę bazową swojej grupy.</summary>
public sealed record Jednostka(long Id, string Symbol, string? Nazwa, string? Grupa, decimal Mnoznik)
{
    public string Etykieta =>
        Symbol
        + (Nazwa is null ? "" : $" — {Nazwa}")
        + (Grupa is null ? "" : $"   [{Grupa}, ×{Mnoznik:G29}]");

    public override string ToString() => Etykieta;
}

/// <summary>Jednostka dozwolona dla konkretnego parametru.</summary>
public sealed record JednostkaParametru(long ParametrId, long JednostkaId, string Symbol, decimal Mnoznik, bool Domyslna)
{
    public string Etykieta => Domyslna ? $"{Symbol}  (domyślna)" : Symbol;
    public override string ToString() => Symbol;
}

/// <summary>Wiersz "definicja + aktualna wartość" dla jednego obiektu (urządzenia lub zestawu).</summary>
public sealed record WartoscRow(
    long ParametrId, string Nazwa, TypParametru Typ,
    string? Tekst, decimal? Liczba, long? Bajty, bool? Bool, DateOnly? Data, long? OpcjaId, long? JednostkaId)
{
    /// <summary>Rola definicji (np. "status"); null dla zwykłych parametrów.</summary>
    public string? Rola { get; init; }

    /// <summary>Lista pozwala zaznaczyć kilka opcji (multi-choice).</summary>
    public bool Wielokrotny { get; init; }

    /// <summary>Zaznaczone opcje listy; przy wyborze wielokrotnym może ich być kilka.</summary>
    public IReadOnlyList<long> OpcjeIds { get; init; } = Array.Empty<long>();

    /// <summary>Zaznaczone opcje także dla wierszy, które znają tylko pojedynczy OpcjaId.</summary>
    public IReadOnlyList<long> WybraneOpcje =>
        OpcjeIds.Count > 0 ? OpcjeIds : OpcjaId is { } id ? new[] { id } : Array.Empty<long>();

    public bool MaWartosc =>
        Tekst is not null || Liczba.HasValue || Bajty.HasValue ||
        Bool.HasValue || Data.HasValue || OpcjaId.HasValue || OpcjeIds.Count > 0;
}