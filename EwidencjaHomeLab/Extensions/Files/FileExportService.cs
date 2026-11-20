/*using Avalonia.Platform.Storage;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.Files;

/// <summary>
/// Jedyna droga zapisu plików z rozszerzeń. Rozszerzenie podaje nazwę i bajty; ścieżkę wybiera użytkownik (okno zapisu)
/// albo host (folder eksportów rozszerzenia). Nazwy i zawartość są walidowane, istniejących plików nie nadpisujemy po cichu.
/// </summary>
internal sealed class FileExportService
{
    private static readonly HashSet<string> TextExtensions = new() { ".csv", ".tsv", ".txt", ".json", ".xml", ".md" };

    private static readonly HashSet<string> Reserved = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9"
    };

    /// <summary>Okno zapisu hosta: (proponowana nazwa, nazwa rozszerzenia) -> wybrany plik albo null (anulowano).</summary>
    public Func<string, string, Task<IStorageFile?>>? PickSaveFile { get; set; }

    /// <returns>Komunikat błędu albo null. Dozwolone: .csv .tsv .txt .json .xml .md .pdf, bez ścieżek i znaków specjalnych.</returns>
    private static string? Validate(string? fileName, byte[]? content, int maxBytes, out string name)
    {
        var nameError = ValidateName(fileName, out name);
        if (nameError is not null) return nameError;

        var extension = Path.GetExtension(name).ToLowerInvariant();

        if (content is null || content.Length == 0) return "The file is empty.";
        if (content.Length > maxBytes) return $"The file is too large (limit {maxBytes / 1024} KB).";

        return ValidateChunk(extension, content, first: true);
    }
    /// <summary>Kontrola zawartości (kawałka): PDF musi zaczynać się od %PDF-, pliki tekstowe nie mogą zawierać bajtów zerowych.</summary>
internal static string? ValidateChunk(string extension, byte[] chunk, bool first)
{
    if (extension == ".pdf")
    {
        if (first && (chunk.Length < 5 || chunk[0] != '%' || chunk[1] != 'P' || chunk[2] != 'D' || chunk[3] != 'F' || chunk[4] != '-'))
            return "Content is not a PDF.";
    }
    else if (Array.IndexOf(chunk, (byte)0) >= 0)
    {
        return "Binary content is not allowed in a text file.";
    }

    return null;
}

/// <summary>Nazwa pliku: bez ścieżek i znaków specjalnych, z dozwolonym rozszerzeniem, bez nazw zastrzeżonych.</summary>
internal static string? ValidateName(string? fileName, out string name)
{
    name = "";

    if (string.IsNullOrWhiteSpace(fileName) || fileName.Length > 100) return "Invalid file name.";

    var n = fileName.Trim();
    var invalid = Path.GetInvalidFileNameChars();
    if (n.Any(c => char.IsControl(c) || invalid.Contains(c) || c is '/' or '\\' or ':')
        || n.StartsWith('.') || n.EndsWith('.') || n.EndsWith(' '))
        return "Invalid file name.";

    var extension = Path.GetExtension(n).ToLowerInvariant();
    if (extension != ".pdf" && !TextExtensions.Contains(extension)) return "File type not allowed.";

    if (Reserved.Contains(n.Split('.')[0])) return "Reserved file name.";

    name = n;
    return null;
}

/// <summary>Dostarcza plik z pliku tymczasowego (duże pliki): okno zapisu albo folder eksportów, bez wczytywania całości do pamięci.</summary>
public async Task<(OperationResult Result, string? Path)> DeliverFileAsync(
    string extensionName, string extensionId, string name, string tempPath, FileSaveMode mode)
{
    if (mode == FileSaveMode.Ask)
    {
        if (PickSaveFile is null) return (OperationResult.Failure("error", "No save dialog available."), null);

        var file = await PickSaveFile(name, extensionName);
        if (file is null) return (OperationResult.Failure("user_rejected", "The user cancelled the save dialog."), null);

        await using var destination = await file.OpenWriteAsync();
        if (destination.CanSeek) destination.SetLength(0);
        await using var source = File.OpenRead(tempPath);
        await source.CopyToAsync(destination);

        return (OperationResult.Ok(file.Name), file.Path?.ToString());
    }

    var directory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Inwentarz", "Exports", extensionId);
    Directory.CreateDirectory(directory);

    var baseName = Path.GetFileNameWithoutExtension(name);
    var extension = Path.GetExtension(name);

    for (var i = 0; i < 100; i++)
    {
        var path = Path.Combine(directory, i == 0 ? name : $"{baseName} ({i}){extension}");

        try
        {
            await using var destination = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            await using var source = File.OpenRead(tempPath);
            await source.CopyToAsync(destination);
            return (OperationResult.Ok(Path.GetFileName(path)), path);
        }
        catch (IOException) when (File.Exists(path))
        {
            // zajęta nazwa: próbujemy następnej
        }
    }

    return (OperationResult.Failure("error", "Could not create a unique file name."), null);
}

    /// <summary>Tryb Ask: użytkownik widzi, kto zapisuje, i sam wybiera miejsce.</summary>
    public async Task<(OperationResult Result, string? Path)> SaveWithDialogAsync(
        string extensionName, string fileName, byte[] content, int maxBytes)
    {
        var error = Validate(fileName, content, maxBytes, out var name);
        if (error is not null) return (OperationResult.Failure("invalid", error), null);

        if (PickSaveFile is null) return (OperationResult.Failure("error", "No save dialog available."), null);

        var file = await PickSaveFile(name, extensionName);
        if (file is null) return (OperationResult.Failure("user_rejected", "The user cancelled the save dialog."), null);

        await using var stream = await file.OpenWriteAsync();
        if (stream.CanSeek) stream.SetLength(0);
        await stream.WriteAsync(content);

        // rozszerzenie dostaje tylko nazwę pliku, nigdy ścieżkę
        return (OperationResult.Ok(file.Name), file.Path?.ToString());
    }

    /// <summary>Tryb ExportFolder: Dokumenty\Inwentarz\Exports\&lt;id rozszerzenia&gt;. Istniejący plik nie jest nadpisywany (dopisujemy „(n)”).</summary>
    public async Task<(OperationResult Result, string? Path)> SaveToFolderAsync(
        string extensionId, string fileName, byte[] content, int maxBytes)
    {
        var error = Validate(fileName, content, maxBytes, out var name);
        if (error is not null) return (OperationResult.Failure("invalid", error), null);

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Inwentarz", "Exports", extensionId);
        Directory.CreateDirectory(directory);

        var baseName = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);

        for (var i = 0; i < 100; i++)
        {
            var path = Path.Combine(directory, i == 0 ? name : $"{baseName} ({i}){extension}");

            try
            {
                await using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await stream.WriteAsync(content);
                return (OperationResult.Ok(Path.GetFileName(path)), path);
            }
            catch (IOException) when (File.Exists(path))
            {
                // zajęta nazwa: próbujemy następnej
            }
        }

        return (OperationResult.Failure("error", "Could not create a unique file name."), null);
    }
}*/