namespace EwidencjaHomeLab.Extensions.Runtime;

/// <summary>Limity zasobów jednego rozszerzenia.</summary>
internal sealed record RuntimeLimits
{
    public int MaxActionsPerExtension { get; init; } = 3;

    /// <summary>Czas na wykonanie jednej akcji po kliknięciu (łącznie z oknem zapisu, gdy użytkownik wybiera plik).</summary>
    public TimeSpan ActionTimeout { get; init; } = TimeSpan.FromMinutes(2);

    public int FilesPerMinute { get; init; } = 20;
    public int MaxFilesPerInvocation { get; init; } = 3;

    /// <summary>Limit pliku wynika z ramki RPC (1 MB, base64 powiększa dane o 1/3): większe pliki wymagałyby przesyłania w kawałkach.</summary>
    public int MaxFileBytes { get; init; } = 512 * 1024;
    
    public int MaxMessageBytes { get; init; } = 1 << 20;
    public int MemoryLimitMb { get; init; } = 256;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);
    public TimeSpan InitializeTimeout { get; init; } = TimeSpan.FromSeconds(30);
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(5);

    public int ReadsPerMinute { get; init; } = 600;
    public int WritesPerMinute { get; init; } = 30;
    public int DeletesPerMinute { get; init; } = 5;
    public int MaxParallelRequests { get; init; } = 8;
    public int MaxColumnsPerExtension { get; init; } = 3;
    
    public int ChunksPerMinute { get; init; } = 1200;
    public int MaxChunkBytes { get; init; } = 256 * 1024;
    public int MaxUploadBytes { get; init; } = 50 * 1024 * 1024;

    /// <summary>Zmian danych w jednej akcji, gdy użytkownik zgodził się na wszystkie zmiany z tej akcji.</summary>
    public int MaxWritesPerInvocation { get; init; } = 500;
    
}