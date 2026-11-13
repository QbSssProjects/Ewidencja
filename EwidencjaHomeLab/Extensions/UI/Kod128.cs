using System.Collections.Concurrent;
using ZXing;

namespace EwidencjaHomeLab.Extensions.UI;

/// <summary>Moduły (ciemny/jasny) kodu CODE_128. To samo kodowanie ZXing, którego używa PDF (KartaPdf).</summary>
public static class Kod128
{
    private const int MaxLength = 128;
    private static readonly ConcurrentDictionary<string, bool[]> Cache = new();

    public static bool[] Moduly(string tekst)
    {
        if (string.IsNullOrWhiteSpace(tekst) || tekst.Length > MaxLength)
            throw new ArgumentException("Invalid barcode value.", nameof(tekst));

        if (Cache.Count > 2000) Cache.Clear();

        return Cache.GetOrAdd(tekst, t =>
        {
            var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 0 };
            var matrix = new MultiFormatWriter().encode(t, BarcodeFormat.CODE_128, 1, 1, hints);

            var modules = new bool[matrix.Width];
            for (var x = 0; x < matrix.Width; x++)
                modules[x] = matrix[x, 0];

            return modules;
        });
    }
}