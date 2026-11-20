/*using System.Text;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.SDK.Export;

/// <summary>Gotowy plik do zapisu przez <see cref="IExtensionFilesApi"/>. Powstaje w builderach (CSV, JSON, XML, Markdown, tekst).</summary>
public sealed record ExportFile(string FileName, byte[] Content, string ContentType)
{
    public int Size => Content.Length;
}

public static class ExportLimits
{
    /// <summary>Do tego rozmiaru plik idzie jedną wiadomością (ramka RPC 1 MB, base64 powiększa dane o 1/3).</summary>
    public const int MaxSingleMessageBytes = 512 * 1024;

    /// <summary>Limit hosta na plik przesyłany w kawałkach.</summary>
    public const int MaxFileBytes = 50 * 1024 * 1024;
}

public static class ExportFileName
{
    /// <summary>"devices" + "csv" => "devices-2026-11-15_1530.csv". Znaki spoza liter, cyfr, '-' i '_' są zamieniane na '-'.</summary>
    public static string Create(string baseName, string extension, DateTime? at = null)
    {
        var clean = new string(baseName.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').ToArray()).Trim('-');
        if (clean.Length == 0) clean = "export";

        return $"{clean}-{(at ?? DateTime.Now):yyyy-MM-dd_HHmm}.{extension.TrimStart('.')}";
    }

    /// <summary>Dopisuje rozszerzenie, gdy nazwa nie ma żadnego.</summary>
    internal static string WithExtension(string fileName, string extension) =>
        Path.HasExtension(fileName) ? fileName : fileName + extension;
}

public static class ExportFileExtensions
{
    /// <summary>
    /// Zapisuje gotowy plik: małe jedną wiadomością, duże automatycznie w kawałkach (z kontrolą SHA-256).
    /// Plik większy niż <see cref="ExportLimits.MaxFileBytes"/> jest odrzucany lokalnie, zanim trafi do hosta.
    /// </summary>
    public static async Task<OperationResult> SaveAsync(
        this IExtensionFilesApi files, ExportFile file, FileSaveMode mode = FileSaveMode.Ask, CancellationToken cancellationToken = default)
    {
        if (file.Size > ExportLimits.MaxFileBytes)
            return OperationResult.Failure(
                "invalid", $"The file is too large ({file.Size / (1024 * 1024)} MB, limit {ExportLimits.MaxFileBytes / (1024 * 1024)} MB). Narrow the data or columns.");
    
        if (file.Size <= ExportLimits.MaxSingleMessageBytes)
            return await files.SaveAsync(file.FileName, file.Content, mode, cancellationToken);
    
        await using var writer = await files.OpenWriteAsync(file.FileName, mode, cancellationToken);
        await writer.WriteAsync(file.Content, cancellationToken);
        return await writer.CommitAsync(cancellationToken);
    }

    /// <summary>Pobiera cały dataset (strona po stronie) jako tabelę eksportu. maxRows chroni przed pobieraniem ogromnych zbiorów.</summary>
    public static async Task<ExportTable> GetTableAsync(
        this IExtensionDataApi data, string dataset, IReadOnlyDictionary<string, string>? filters = null,
        int maxRows = 50_000, CancellationToken cancellationToken = default)
    {
        var rows = new List<string?[]>();
        IReadOnlyList<DatasetColumnDto>? columns = null;
        var offset = 0;
        int total;

        do
        {
            var page = await data.GetDatasetPageAsync(new DatasetRequest(dataset, offset, 500, filters), cancellationToken);
            columns ??= page.Columns;
            total = page.TotalRows;

            if (total > maxRows) throw new InvalidOperationException($"Dataset '{dataset}' has {total} rows (limit {maxRows}).");
            if (page.Rows.Count == 0) break;

            rows.AddRange(page.Rows.Select(r => r.ToArray()));
            offset += page.Rows.Count;
        }
        while (offset < total);

        return new ExportTable(columns!.Select(c => new ExportColumn(c.Id, c.Header, c.Type)).ToList(), rows);
    }

    internal static byte[] Utf8(string text, bool bom) =>
        (bom ? Encoding.UTF8.GetPreamble() : Array.Empty<byte>()).Concat(Encoding.UTF8.GetBytes(text)).ToArray();
}*/