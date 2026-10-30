using EwidencjaHomeLab.Models;

namespace EwidencjaHomeLab.Data;

public sealed class RejestrZmian
{
    private readonly InwentarzRepository _repo;

    /// <summary>Powstał nowy szkic: użytkownik ma zdecydować, co z raportem.</summary>
    public event Action<long>? PotrzebnyRaport;

    /// <summary>Zmieniła się lista raportów (panel ma się odświeżyć).</summary>
    public event Action? ZmienionoRaporty;

    public RejestrZmian(InwentarzRepository repo) => _repo = repo;

    /// <returns>Komunikat do paska statusu, gdy zmiany dopisano do przełożonego szkicu; w przeciwnym razie null.</returns>
    public async Task<string?> ZglosAsync(string obiektId, string typ, IReadOnlyList<Zmiana> zmiany)
    {
        if (zmiany.Count == 0) return null;

        var (raportId, nowy) = await _repo.DodajZmianyDoSzkicuAsync(obiektId, typ, zmiany);
        ZmienionoRaporty?.Invoke();

        if (!nowy)
            return "Zapisano. Zmiany dopisano do przełożonego raportu (zakładka Raporty).";

        PotrzebnyRaport?.Invoke(raportId);
        return null;
    }
}