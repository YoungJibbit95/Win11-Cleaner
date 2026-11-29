namespace Win11Cleaner.Windows.Monitoring;

public sealed record SystemSnapshot(
    DateTimeOffset MeasuredAt,
    double? CpuPercent,
    ulong TotalMemoryBytes,
    ulong AvailableMemoryBytes,
    long? DiskTotalBytes,
    long? DiskFreeBytes,
    string DiskName,
    string? Error)
{
    public bool IsMemoryAvailable => TotalMemoryBytes > 0;
}

public sealed record ProcessSnapshot(
    int Pid,
    DateTime StartTimeUtc,
    string Name,
    double? CpuPercent,
    long WorkingSetBytes,
    bool CanRequestClose);

/// <summary>Counter arithmetic shared by the native readers and deterministic tests.</summary>
public static class CpuUsageCalculator
{
    public static double? SystemPercent(
        ulong previousIdle, ulong previousKernel, ulong previousUser,
        ulong idle, ulong kernel, ulong user)
    {
        // Kernel time includes idle time. A reset/invalid sample must not look like 0%.
        if (idle < previousIdle || kernel < previousKernel || user < previousUser)
            return null;

        var idleDelta = idle - previousIdle;
        var kernelDelta = kernel - previousKernel;
        var userDelta = user - previousUser;
        var totalDelta = (double)kernelDelta + userDelta;
        if (totalDelta <= 0 || idleDelta > totalDelta)
            return null;

        return Math.Clamp((totalDelta - idleDelta) / totalDelta * 100, 0, 100);
    }

    public static double? ProcessPercent(TimeSpan previousCpu, TimeSpan cpu,
        TimeSpan elapsed, int logicalProcessors)
    {
        if (logicalProcessors <= 0 || elapsed <= TimeSpan.Zero || cpu < previousCpu)
            return null;

        return Math.Clamp((cpu - previousCpu).TotalSeconds /
            elapsed.TotalSeconds / logicalProcessors * 100, 0, 100);
    }
}
