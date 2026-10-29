using System.Text.Json;
using System.Text.Json.Serialization;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.Models;

public enum ZakresWyszukiwania { Wszystko, Urzadzenia, Zestawy }

public enum PoleWyszukiwania { Id, Nazwa, Producent, Model, NumerSeryjny, Opis, Parametr }

public enum OperatorWyszukiwania { Zawiera, Rowna, Wieksze, WiekszeRowne, Mniejsze, MniejszeRowne }

/// <summary>Jeden wiersz w oknie zaawansowanym. Wartość trzymana jako tekst (kultura niezależna).</summary>
public sealed class Kryterium
{
    public PoleWyszukiwania Pole { get; set; } = PoleWyszukiwania.Nazwa;
    public long? ParametrId { get; set; }
    public TypParametru ParametrTyp { get; set; } = TypParametru.Tekst;
    public OperatorWyszukiwania Operator { get; set; } = OperatorWyszukiwania.Zawiera;
    public string Wartosc { get; set; } = "";
    public string Jednostka { get; set; } = "GB";
}

public sealed class DefinicjaWyszukiwania
{
    private static readonly JsonSerializerOptions Opcje = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public ZakresWyszukiwania Zakres { get; set; } = ZakresWyszukiwania.Wszystko;
    public bool Wszystkie { get; set; } = true; // true = AND, false = OR
    public List<Kryterium> Kryteria { get; set; } = new();

    public string ToJson() => JsonSerializer.Serialize(this, Opcje);

    public static DefinicjaWyszukiwania FromJson(string json) =>
        JsonSerializer.Deserialize<DefinicjaWyszukiwania>(json, Opcje) ?? new DefinicjaWyszukiwania();
}

public sealed record WynikWyszukiwania(string Id, string Typ, string Nazwa, string? Dopasowanie)
{
    public string Rodzaj => Typ == "U" ? "Urządzenie" : "Zestaw";
    public bool MaDopasowanie => !string.IsNullOrEmpty(Dopasowanie);
}

public sealed record ZapisaneWyszukiwanie(long Id, string Nazwa, string Json)
{
    public override string ToString() => Nazwa;
}