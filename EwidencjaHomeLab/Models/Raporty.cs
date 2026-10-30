namespace EwidencjaHomeLab.Models;

/// <summary>Jedna zmiana pola: stara -> nowa wartość (null = brak wartości).</summary>
public sealed record Zmiana(string Pole, string? Stara, string? Nowa);

public sealed record Pozycja(string Kod, string Nazwa)
{
    public override string ToString() => Nazwa;
}

public static class TypyRaportu
{
    public static readonly Pozycja[] Wszystkie =
    {
        new("naprawa", "Naprawa"),
        new("scrap", "Złomowanie (scrap)"),
        new("status", "Zmiana statusu"),
        new("zmiana", "Zmiana danych")
    };

    /// <summary>Typy raportu, które można przypisać opcji statusu.</summary>
    public static readonly Pozycja[] DlaStatusu =
    {
        new("naprawa", "Naprawa"),
        new("scrap", "Złomowanie (scrap)"),
        new("status", "Zmiana statusu")
    };

    private static readonly string[] Priorytet = { "zmiana", "status", "naprawa", "scrap" };

    public static string Nazwa(string kod) => Wszystkie.FirstOrDefault(p => p.Kod == kod)?.Nazwa ?? kod;

    /// <summary>Przy dopisywaniu zmian do szkicu typ "wyższy" nie spada do niższego.</summary>
    public static string Wyzszy(string a, string b) =>
        Array.IndexOf(Priorytet, a) >= Array.IndexOf(Priorytet, b) ? a : b;
}

public enum RaportWynik { Przelozono, Odrzucono, Wygenerowano }

public sealed record Raport(
    long Id, string? Numer, string ObiektId, string? ObiektNazwa, string Typ, string Stan,
    string Tytul, string? Opis, string? Wykonawca, string? Uwagi,
    DateTime Utworzono, DateTime? Wygenerowano, DateTime? Wygasa, long LiczbaZmian)
{
    public bool Gotowy => Stan == "gotowy";
    public string TypNazwa => TypyRaportu.Nazwa(Typ);

    public string Naglowek => $"{Numer ?? $"Szkic #{Id}"} · {TypNazwa}";
    public string Podtytul => $"{ObiektId}  {ObiektNazwa ?? "(usunięty)"} · zmian: {LiczbaZmian}";

    public string Termin => Gotowy && Wygasa is { } koniec
        ? $"Wygenerowano {Wygenerowano:dd.MM.yyyy}, dostępny jeszcze {Math.Max(0, (int)Math.Ceiling((koniec - DateTime.Now).TotalDays))} dni (do {koniec:dd.MM.yyyy})"
        : $"Przełożony, utworzono {Utworzono:dd.MM.yyyy HH:mm}";
}

/// <summary>Wszystko, co potrzebne do wydrukowania raportu.</summary>
public sealed record RaportDane(Raport Raport, IReadOnlyList<Zmiana> Zmiany, KartaDane? Obiekt, DateTime Wygenerowano);