using System.Diagnostics;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.Data;

/// <summary>Jedno miejsce, do którego formularze zgłaszają zmiany po zapisie danych.</summary>
public sealed class RejestrZmian
{
    private readonly InwentarzRepository _repo;

    /// <summary>Powstał nowy szkic: użytkownik ma zdecydować, co z raportem.</summary>
    public event Action<long>? PotrzebnyRaport;

    /// <summary>Zmieniła się lista raportów (panel ma się odświeżyć).</summary>
    public event Action? ZmienionoRaporty;

    public RejestrZmian(InwentarzRepository repo) => _repo = repo;

    /// <returns>Komunikat do paska statusu, gdy trzeba o czymś poinformować; w przeciwnym razie null.</returns>
    public async Task<string?> ZglosAsync(string obiektId, string typ, IReadOnlyList<Zmiana> zmiany)
    {
        if (zmiany.Count == 0) return null;

        var (raportId, nowy) = await _repo.DodajZmianyDoSzkicuAsync(obiektId, typ, zmiany);

        // Błąd w obsłudze zdarzeń nie może unieważnić udanego zapisu danych.
        try
        {
            ZmienionoRaporty?.Invoke();
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }

        if (!nowy)
            return "Zapisano. Zmiany dopisano do przełożonego raportu (zakładka Raporty).";

        if (PotrzebnyRaport is null)
            return "Zapisano. Szkic raportu czeka w zakładce Raporty (okno raportu nie jest podpięte).";

        try
        {
            PotrzebnyRaport.Invoke(raportId);
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
            return $"Zapisano, ale nie udało się otworzyć okna raportu: {ex.Message}. Szkic jest w zakładce Raporty.";
        }

        return null;
    }
}