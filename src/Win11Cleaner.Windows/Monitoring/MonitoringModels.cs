using Win11Cleaner.Core.Monitoring;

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
    public CpuObservation? CpuObservation { get; init; }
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
        return TrySystemDeltas(previousIdle, previousKernel, previousUser, idle, kernel, user,
            out var busy, out var total) ? (double)busy / total * 100 : null;
    }

    public static CpuObservation? SystemObservation(DateTimeOffset from, DateTimeOffset to,
        ulong previousIdle, ulong previousKernel, ulong previousUser,
        ulong idle, ulong kernel, ulong user)
    {
        if (from >= to || !TrySystemDeltas(previousIdle, previousKernel, previousUser, idle, kernel, user,
                out var busy, out var total)) return null;
        return new(from, to, busy, total);
    }

    private static bool TrySystemDeltas(ulong previousIdle, ulong previousKernel, ulong previousUser,
        ulong idle, ulong kernel, ulong user, out ulong busy, out ulong total)
    {
        busy = 0;
        total = 0;
        // Kernel time includes idle time. A reset/invalid sample must not look like 0%.
        if (idle < previousIdle || kernel < previousKernel || user < previousUser)
            return false;

        var idleDelta = idle - previousIdle;
        var kernelDelta = kernel - previousKernel;
        var userDelta = user - previousUser;
        if (idleDelta > kernelDelta || kernelDelta > ulong.MaxValue - userDelta) return false;
        total = kernelDelta + userDelta;
        if (total == 0) return false;
        busy = total - idleDelta;
        return true;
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
