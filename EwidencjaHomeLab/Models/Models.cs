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

public sealed record Urzadzenie(
    string Id, string Nazwa, string? Producent, string? Model, string? NumerSeryjny, string? ZestawId)
{
    public override string ToString() => $"{Id}  {Nazwa}";
}

public sealed record DefinicjaParametru(long Id, string Nazwa, TypParametru Typ, string? Jednostka)
{
    public string Etykieta => Jednostka is null ? $"{Nazwa} ({Typ})" : $"{Nazwa} [{Jednostka}] ({Typ})";
}

public sealed record OpcjaParametru(long Id, long ParametrId, string Wartosc)
{
    public override string ToString() => Wartosc;
}

/// <summary>Wiersz "definicja + aktualna wartość" dla jednego obiektu (urządzenia lub zestawu).</summary>
public sealed record WartoscRow(
    long ParametrId, string Nazwa, TypParametru Typ, string? Jednostka,
    string? Tekst, decimal? Liczba, long? Bajty, bool? Bool, DateOnly? Data, long? OpcjaId)
{
    public bool MaWartosc =>
        Tekst is not null || Liczba.HasValue || Bajty.HasValue ||
        Bool.HasValue || Data.HasValue || OpcjaId.HasValue;
}