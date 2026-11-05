using System.Diagnostics;
using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.Data;

/// <summary>
/// Koordynuje rejestrowanie zmian obiektów i powiadamianie interfejsu o raportach wymagających obsługi.
/// Formularze wywołują tę klasę po zapisaniu zmian w danych; repozytorium dopisuje je do istniejącego
/// szkicu albo tworzy nowy.
/// </summary>
/// <remarks>
/// Błędy odbiorców zdarzeń są logowane, ale nie powodują odwrócenia zakończonego zapisu danych.
/// </remarks>
/// <example>
/// <code>
/// var rejestr = new RejestrZmian(repozytorium);
/// rejestr.PotrzebnyRaport += id =&gt; OtworzRaport(id);
/// string? komunikat = await rejestr.ZglosAsync(obiektId, typRaportu, zmiany);
/// </code>
/// </example>
public sealed class RejestrZmian
{
    /// <summary>Repozytorium używane do dopisywania zmian do szkicu raportu.</summary>
    private readonly InwentarzRepository _repo;

    /// <summary>Występuje, gdy zgłoszone zmiany utworzyły nowy szkic wymagający decyzji użytkownika.</summary>
    /// <remarks>Argument zdarzenia jest identyfikatorem nowego szkicu raportu.</remarks>
    public event Action<long>? PotrzebnyRaport;

    /// <summary>Występuje po zapisaniu zmian szkicu, aby odbiorcy mogli odświeżyć listę raportów.</summary>
    public event Action? ZmienionoRaporty;

    /// <summary>Tworzy rejestr zmian korzystający ze wskazanego repozytorium.</summary>
    /// <param name="repo">Repozytorium, w którym przechowywane są szkice i zmiany.</param>
    /// <example><code>var rejestr = new RejestrZmian(repozytorium);</code></example>
    public RejestrZmian(InwentarzRepository repo) => _repo = repo;

    /// <summary>
    /// Rejestruje zmiany obiektu w raporcie. Pusta lista nie wykonuje zapisu. Jeśli dla obiektu
    /// istnieje szkic, zmiany są do niego dopisywane; w przeciwnym razie tworzony jest nowy szkic
    /// i zgłaszane jest zdarzenie <see cref="PotrzebnyRaport"/>.
    /// </summary>
    /// <param name="obiektId">Identyfikator zmienionego urządzenia lub zestawu.</param>
    /// <param name="typ">Typ raportu wymagany przez zmiany.</param>
    /// <param name="zmiany">Lista zmian zawierająca pole, poprzednią i nową wartość.</param>
    /// <returns>
    /// Komunikat do paska statusu, jeśli użytkownik powinien zostać poinformowany; w pozostałych
    /// przypadkach <see langword="null"/>. Błąd odbiorcy zdarzenia otwierającego okno raportu
    /// zwraca komunikat, ale nie unieważnia zapisanego szkicu.
    /// </returns>
    /// <example>
    /// <code>
    /// string? status = await rejestr.ZglosAsync(
    ///     urzadzenieId,
    ///     "serwis",
    ///     new[] { new Zmiana("Stan", "Sprawny", "W naprawie") });
    /// </code>
    /// </example>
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