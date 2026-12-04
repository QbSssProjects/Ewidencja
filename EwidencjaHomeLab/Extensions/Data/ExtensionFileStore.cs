using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using EwidencjaHomeLab.Extensions.Contracts;

namespace EwidencjaHomeLab.Extensions.Data;

internal sealed class FileStoreException : Exception
{
    public FileStoreException(string code, string message) : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>
/// Magazyn plików rozszerzeń. Ścieżki powstają wyłącznie z identyfikatora rozszerzenia i losowego GUID-a;
/// nazwa przesłana przez rozszerzenie jest tylko metadaną. Rozszerzenie nigdy nie widzi ścieżek.
/// </summary>
internal sealed class ExtensionFileStore
{
    private sealed class Upload
    {
        public Upload(string extensionId, string name, string tempPath, FileStream stream, long expectedSize)
        {
            ExtensionId = extensionId;
            Name = name;
            TempPath = tempPath;
            Stream = stream;
            ExpectedSize = expectedSize;
        }

        public string ExtensionId { get; }
        public string Name { get; }
        public string TempPath { get; }
        public FileStream Stream { get; }
        public long ExpectedSize { get; }
        public long Length { get; set; }
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public SemaphoreSlim Lock { get; } = new(1, 1);
    }

    private static readonly Regex IdRegex = new("^[0-9a-f]{32}$", RegexOptions.Compiled);

    private readonly ConcurrentDictionary<string, Upload> _uploads = new();

    public static string Root =>
        Environment.GetEnvironmentVariable("EHM_EXT_FILES_ROOT") is { Length: > 0 } custom
            ? custom
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Inwentarz",
                "ext-files");

    private static string Dir(string extId)
    {
        var root = Path.GetFullPath(Root) + Path.DirectorySeparatorChar;
        var dir = Path.GetFullPath(Path.Combine(Root, extId));
        if (!dir.StartsWith(root, StringComparison.Ordinal))
            throw new FileStoreException("denied", "Invalid extension id.");
        return dir;
    }

    private static string DataPath(string extId, string fileId)
    {
        return Path.Combine(Dir(extId), fileId + ".bin");
    }

    private static string MetaPath(string extId, string fileId)
    {
        return Path.Combine(Dir(extId), fileId + ".json");
    }

    private static string CleanName(string? name)
    {
        var n = Path.GetFileName((name ?? "").Replace('\\', '/'));
        foreach (var bad in Path.GetInvalidFileNameChars()) n = n.Replace(bad, '_');
        n = n.Trim();
        if (n.Length == 0) n = "file";
        return n.Length > 200 ? n[..200] : n;
    }

    private static void CheckId(string id)
    {
        if (!IdRegex.IsMatch(id ?? "")) throw new FileStoreException("invalid", "Invalid file id.");
    }

    // ---------- zapis w kawałkach ----------

    public BeginUploadDto Begin(string extId, BeginUploadRequest r)
    {
        if (_uploads.Values.Count(u => u.ExtensionId == extId) >= FileLimits.MaxOpenUploads)
            throw new FileStoreException("rate_limited", "Too many open uploads.");
        if (r.ExpectedSize is > FileLimits.MaxFileBytes or < 0)
            throw new FileStoreException("too_large", "File exceeds the size limit.");

        var dir = Directory.CreateDirectory(Path.Combine(Dir(extId), ".uploads")).FullName;
        var id = Guid.NewGuid().ToString("N");
        var temp = Path.Combine(dir, id + ".part");
        var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true);
        _uploads[id] = new Upload(extId, CleanName(r.FileName), temp, stream, r.ExpectedSize ?? -1);
        return new BeginUploadDto(id, FileLimits.MaxChunkBytes);
    }

    public async Task AppendAsync(string extId, AppendChunkRequest r, CancellationToken ct)
    {
        if ((r.Data?.Length ?? 0) > FileLimits.MaxChunkBytes / 3 * 4 + 8)
            throw new FileStoreException("too_large", "Chunk too large.");

        byte[] data;
        try
        {
            data = Convert.FromBase64String(r.Data ?? "");
        }
        catch (FormatException)
        {
            throw new FileStoreException("invalid", "Invalid chunk encoding.");
        }

        await AppendRawAsync(extId, r.UploadId, r.Offset, data, ct);
    }

    private async Task AppendRawAsync(string extId, string uploadId, long? offset, ReadOnlyMemory<byte> data,
        CancellationToken ct)
    {
        var u = Find(extId, uploadId);
        if (data.Length is 0 or > FileLimits.MaxChunkBytes)
            throw new FileStoreException("invalid", "Invalid chunk size.");

        await u.Lock.WaitAsync(ct);
        try
        {
            if (offset is { } o && o != u.Length)
                throw new FileStoreException("invalid", $"Unexpected offset (expected {u.Length}).");
            if (u.Length + data.Length > FileLimits.MaxFileBytes)
            {
                Discard(uploadId);
                throw new FileStoreException("too_large", "File exceeds the size limit.");
            }

            await u.Stream.WriteAsync(data, ct);
            u.Hash.AppendData(data.Span);
            u.Length += data.Length;
        }
        finally
        {
            u.Lock.Release();
        }
    }

    public async Task<StoredFileDto> CommitAsync(string extId, string uploadId, CancellationToken ct)
    {
        var u = Find(extId, uploadId);
        await u.Lock.WaitAsync(ct);
        try
        {
            if (u.ExpectedSize >= 0 && u.ExpectedSize != u.Length)
            {
                Discard(uploadId);
                throw new FileStoreException("invalid", "Size does not match the declared size.");
            }

            await u.Stream.FlushAsync(ct);
            var sha = Convert.ToHexString(u.Hash.GetHashAndReset()).ToLowerInvariant();
            var (name, length, temp) = (u.Name, u.Length, u.TempPath);

            u.Stream.Dispose();
            u.Hash.Dispose();
            _uploads.TryRemove(uploadId, out _);

            var fileId = Guid.NewGuid().ToString("N");
            File.Move(temp, DataPath(extId, fileId));
            var dto = new StoredFileDto(fileId, name, length, sha, DateTimeOffset.UtcNow);
            await File.WriteAllTextAsync(MetaPath(extId, fileId), JsonSerializer.Serialize(dto, RpcJson.Options), ct);
            return dto;
        }
        finally
        {
            u.Lock.Release();
        }
    }

    public void Abort(string extId, string uploadId)
    {
        if (_uploads.TryGetValue(uploadId, out var u) && u.ExtensionId == extId) Discard(uploadId);
    }

    /// <summary>Import pliku wybranego przez użytkownika w oknie hosta (strumień idzie prosto do magazynu).</summary>
    public async Task<StoredFileDto> ImportAsync(string extId, Stream source, string name, long? maxBytes,
        CancellationToken ct)
    {
        var limit = Math.Min(maxBytes ?? FileLimits.MaxFileBytes, FileLimits.MaxFileBytes);
        var begin = Begin(extId, new BeginUploadRequest(name));
        try
        {
            var buffer = new byte[FileLimits.MaxChunkBytes];
            long total = 0;
            int n;
            while ((n = await source.ReadAsync(buffer, ct)) > 0)
            {
                total += n;
                if (total > limit) throw new FileStoreException("too_large", "File exceeds the size limit.");
                await AppendRawAsync(extId, begin.UploadId, null, buffer.AsMemory(0, n), ct);
            }

            return await CommitAsync(extId, begin.UploadId, ct);
        }
        catch
        {
            Abort(extId, begin.UploadId);
            throw;
        }
    }

    // ---------- odczyt i usuwanie ----------

    public async Task<StoredFileDto> InfoAsync(string extId, string fileId, CancellationToken ct)
    {
        CheckId(fileId);
        var meta = MetaPath(extId, fileId);
        if (!File.Exists(meta) || !File.Exists(DataPath(extId, fileId)))
            throw new FileStoreException("not_found", "File does not exist.");

        return JsonSerializer.Deserialize<StoredFileDto>(await File.ReadAllTextAsync(meta, ct), RpcJson.Options)
               ?? throw new FileStoreException("error", "Corrupted file metadata.");
    }

    public async Task<FileChunkDto> ReadAsync(string extId, ReadChunkRequest r, CancellationToken ct)
    {
        var info = await InfoAsync(extId, r.FileId, ct);
        if (r.Offset < 0 || r.Offset > info.Size || r.Length <= 0)
            throw new FileStoreException("invalid", "Invalid range.");

        var length = (int)Math.Min(Math.Min(r.Length, FileLimits.MaxChunkBytes), info.Size - r.Offset);
        await using var fs = new FileStream(DataPath(extId, r.FileId), FileMode.Open, FileAccess.Read, FileShare.Read,
            4096, true);
        fs.Seek(r.Offset, SeekOrigin.Begin);

        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await fs.ReadAsync(buffer.AsMemory(read, length - read), ct);
            if (n == 0) break;
            read += n;
        }

        return new FileChunkDto(r.Offset, Convert.ToBase64String(buffer, 0, read), r.Offset + read >= info.Size);
    }

    public async Task CopyToAsync(string extId, string fileId, Stream destination, CancellationToken ct)
    {
        await InfoAsync(extId, fileId, ct);
        await using var fs = new FileStream(DataPath(extId, fileId), FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, true);
        await fs.CopyToAsync(destination, ct);
    }

    public async Task DeleteAsync(string extId, string fileId, CancellationToken ct)
    {
        await InfoAsync(extId, fileId, ct);
        File.Delete(DataPath(extId, fileId));
        File.Delete(MetaPath(extId, fileId));
    }

    /// <summary>Przerwanie niedokończonych uploadów (zatrzymanie lub awaria workera).</summary>
    public void AbortAll(string extId)
    {
        foreach (var (id, u) in _uploads.ToArray())
            if (u.ExtensionId == extId)
                Discard(id);
    }

    /// <summary>Usunięcie wszystkich plików rozszerzenia (odinstalowanie z usunięciem danych).</summary>
    public void DropExtension(string extId)
    {
        AbortAll(extId);
        try
        {
            if (Directory.Exists(Dir(extId))) Directory.Delete(Dir(extId), true);
        }
        catch
        {
            // sprzątanie najlepszą próbą
        }
    }

    private Upload Find(string extId, string uploadId)
    {
        return _uploads.TryGetValue(uploadId ?? "", out var u) && u.ExtensionId == extId
            ? u
            : throw new FileStoreException("not_found", "Upload does not exist.");
    }

    private void Discard(string uploadId)
    {
        if (!_uploads.TryRemove(uploadId, out var u)) return;
        try
        {
            u.Stream.Dispose();
            u.Hash.Dispose();
            File.Delete(u.TempPath);
        }
        catch
        {
            // plik tymczasowy zostanie posprzątany przy kolejnej próbie
        }
    }
}