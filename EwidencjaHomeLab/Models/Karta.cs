namespace EwidencjaHomeLab.Models;

public sealed record PoleKarty(string Etykieta, string Wartosc);

/// <summary>Wszystko, co trafia do PDF-a jednego urządzenia lub zestawu.</summary>
/// <summary>Wszystko, co trafia do PDF-a jednego urządzenia lub zestawu.</summary>
public sealed record KartaDane(
    string Id,
    string Nazwa,
    string Rodzaj,                         // np. "Urządzenie · RAM" albo "Zestaw"
    IReadOnlyList<PoleKarty> Pola,
    IReadOnlyList<PoleKarty> Parametry,
    IReadOnlyList<Urzadzenie> Czlonkowie)  // tylko dla zestawów
{
    /// <summary>Pełne karty komponentów zestawu; wypełniane tylko, gdy użytkownik poprosił o szczegóły.</summary>
    public IReadOnlyList<KartaDane> Komponenty { get; init; } = Array.Empty<KartaDane>();
}

public static class Formatowanie
{
    public static readonly string[] JednostkiPojemnosci = { "B", "KB", "MB", "GB", "TB" };

    /// <summary>Największa jednostka, w której wartość dalej jest całkowita (bez utraty precyzji).</summary>
    public static (decimal Ilosc, string Jednostka) ZBajtow(long bajty)
    {
        if (bajty == 0) return (0, "B");

        decimal v = bajty;
        var idx = 0;
        while (idx < JednostkiPojemnosci.Length - 1 && v % 1024 == 0)
        {
            v /= 1024;
            idx++;
        }
        return (v, JednostkiPojemnosci[idx]);
    }

    public static string Pojemnosc(long bajty)
    {
        var (ilosc, jednostka) = ZBajtow(bajty);
        return $"{ilosc:0.##} {jednostka}";
    }

    public static string Wartosc(
        WartoscRow w, IReadOnlyList<OpcjaParametru> opcje, IReadOnlyList<JednostkaParametru> jednostki)
    {
        if (!w.MaWartosc) return "—";

        return w.Typ switch
        {
            TypParametru.Tekst => w.Tekst ?? "—",
            TypParametru.Liczba => Liczba(w, jednostki),
            TypParametru.Pojemnosc => w.Bajty is { } b ? Pojemnosc(b) : "—",
            TypParametru.TakNie => w.Bool is true ? "tak" : "nie",
            TypParametru.Data => w.Data?.ToString("dd.MM.yyyy") ?? "—",
            TypParametru.Wybor => opcje.FirstOrDefault(o => o.Id == w.OpcjaId)?.Wartosc ?? "—",
            _ => "—"
        };
    }

    private static string Liczba(WartoscRow w, IReadOnlyList<JednostkaParametru> jednostki)
    {
        var tekst = w.Liczba?.ToString("0.####") ?? "—";
        var symbol = jednostki
            .FirstOrDefault(j => j.ParametrId == w.ParametrId && j.JednostkaId == w.JednostkaId)?.Symbol;

        return symbol is null ? tekst : $"{tekst} {symbol}";
    }
}