namespace EwidencjaHomeLab.Extensions.Runtime;

/// <summary>Limity zasobów jednego rozszerzenia.</summary>
internal sealed record RuntimeLimits
{
    public int TransfersPerMinute { get; init; } = 1200;
    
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
}