/*using System.Collections.Concurrent;
using System.Security.Cryptography;
using EwidencjaHomeLab.Extensions.Contracts;
using EwidencjaHomeLab.Extensions.Runtime;

namespace EwidencjaHomeLab.Extensions.Files;

/// <summary>
/// Przesyłanie dużych plików w kawałkach: begin → append* → commit. Dane trafiają do pliku tymczasowego hosta
/// (nie do pamięci), każdy kawałek jest numerowany, walidowany i hashowany, a commit sprawdza rozmiar i SHA-256.
/// Zapis do miejsca docelowego robi dopiero commit, tym samym kanałem co zapis jednorazowy (okno zapisu albo folder eksportów).
/// Przerwane lub porzucone zapisy znikają razem z zakończeniem akcji lub rozszerzenia.
/// </summary>
internal sealed class FileUploadService
{
    private sealed class Upload : IDisposable
    {
        public required string Id { get; init; }
        public required string ExtensionId { get; init; }
        public required string ExtensionName { get; init; }
        public required string InvocationId { get; init; }
        public required string Name { get; init; }
        public required string Extension { get; init; }
        public required FileSaveMode Mode { get; init; }
        public required string TempPath { get; init; }
        public required FileStream Stream { get; init; }
        public IncrementalHash Hash { get; } = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        public SemaphoreSlim Gate { get; } = new(1, 1);
        public long Bytes;
        public int NextSequence;

        public void Dispose()
        {
            Stream.Dispose();
            Hash.Dispose();
            try { File.Delete(TempPath); } catch { /* plik tymczasowy zostanie usunięty przy następnym starcie */ /*}/*
        }
    }

    private readonly ConcurrentDictionary<string, Upload> _uploads = new();
    private readonly FileExportService _export;
    private readonly string _tempRoot = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Inwentarz", "ext-temp");

    public FileUploadService(FileExportService export) => _export = export;

    public OperationResult Begin(string extensionId, string extensionName, string invocationId, FileBeginRequest request)
    {
        var error = FileExportService.ValidateName(request.FileName, out var name);
        if (error is not null) return OperationResult.Failure("invalid", error);

        var directory = Path.Combine(_tempRoot, extensionId);
        Directory.CreateDirectory(directory);

        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(directory, id + ".part");

        _uploads[id] = new Upload
        {
            Id = id, ExtensionId = extensionId, ExtensionName = extensionName, InvocationId = invocationId,
            Name = name, Extension = Path.GetExtension(name).ToLowerInvariant(), Mode = request.Mode, TempPath = path,
            Stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
        };

        return OperationResult.Ok(id);
    }

    public async Task<OperationResult> AppendAsync(string extensionId, FileAppendRequest request, RuntimeLimits limits)
    {
        if (!TryGet(extensionId, request.UploadId, out var upload)) return OperationResult.Failure("not_found", "Unknown or finished upload.");

        await upload.Gate.WaitAsync();
        try
        {
            if (request.Chunk is null || request.Chunk.Length == 0 || request.Chunk.Length > limits.MaxChunkBytes)
                return Abort(upload, "invalid", "Invalid chunk size.");

            if (request.Sequence != upload.NextSequence) return Abort(upload, "invalid", "Chunk out of order.");
            if (upload.Bytes + request.Chunk.Length > limits.MaxUploadBytes) return Abort(upload, "invalid", "The file is too large.");

            var error = FileExportService.ValidateChunk(upload.Extension, request.Chunk, first: upload.NextSequence == 0);
            if (error is not null) return Abort(upload, "invalid", error);

            await upload.Stream.WriteAsync(request.Chunk);
            upload.Hash.AppendData(request.Chunk);
            upload.Bytes += request.Chunk.Length;
            upload.NextSequence++;
            return OperationResult.Ok(upload.Id);
        }
        finally
        {
            upload.Gate.Release();
        }
    }

    public async Task<(OperationResult Result, string? Path, string? Sha256)> CommitAsync(string extensionId, FileCommitRequest request)
    {
        if (!TryGet(extensionId, request.UploadId, out var upload))
            return (OperationResult.Failure("not_found", "Unknown or finished upload."), null, null);

        await upload.Gate.WaitAsync();
        try
        {
            await upload.Stream.FlushAsync();
            upload.Stream.Close();

            var sha = Convert.ToHexString(upload.Hash.GetHashAndReset());

            if (upload.Bytes == 0) return (Abort(upload, "invalid", "The file is empty."), null, null);
            if (request.TotalBytes != upload.Bytes) return (Abort(upload, "invalid", "Size check failed."), null, null);
            if (request.Sha256 is not null && !string.Equals(request.Sha256, sha, StringComparison.OrdinalIgnoreCase))
                return (Abort(upload, "invalid", "Integrity check (SHA-256) failed."), null, null);

            var (result, path) = await _export.DeliverFileAsync(upload.ExtensionName, upload.ExtensionId, upload.Name, upload.TempPath, upload.Mode);
            Remove(upload);
            return (result, path, sha);
        }
        finally
        {
            upload.Gate.Release();
        }
    }

    public OperationResult Abort(string extensionId, string uploadId)
    {
        if (!TryGet(extensionId, uploadId, out var upload)) return OperationResult.Failure("not_found", "Unknown or finished upload.");

        Remove(upload);
        return OperationResult.Ok(uploadId);
    }

    /// <summary>Koniec akcji: niedokończone zapisy znikają razem z danymi tymczasowymi.</summary>
    public void AbortInvocation(string invocationId)
    {
        foreach (var upload in _uploads.Values.Where(u => u.InvocationId == invocationId).ToList()) Remove(upload);
    }

    public void AbortExtension(string extensionId)
    {
        foreach (var upload in _uploads.Values.Where(u => u.ExtensionId == extensionId).ToList()) Remove(upload);
    }

    private bool TryGet(string extensionId, string uploadId, out Upload upload) =>
        _uploads.TryGetValue(uploadId ?? "", out upload!) && upload.ExtensionId == extensionId;

    private OperationResult Abort(Upload upload, string code, string message)
    {
        Remove(upload);
        return OperationResult.Failure(code, message);
    }

    private void Remove(Upload upload)
    {
        if (_uploads.TryRemove(upload.Id, out _)) upload.Dispose();
    }
}*/