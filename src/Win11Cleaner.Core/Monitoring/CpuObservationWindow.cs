namespace Win11Cleaner.Core.Monitoring;

/// <summary>One complete interval of CPU counter deltas, including all logical processors.</summary>
public sealed record CpuObservation(DateTimeOffset From, DateTimeOffset To, ulong BusyTicks, ulong TotalTicks);

public sealed record CpuObservationSummary(DateTimeOffset From, DateTimeOffset To, int Samples, double MeanPercent);

/// <summary>Small, bounded observation window. A missing or discontinuous measurement is never a zero.</summary>
public sealed class CpuObservationWindow
{
    private readonly Queue<CpuObservation> samples = new();
    public static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(30);
    public static readonly TimeSpan MaximumGap = TimeSpan.FromSeconds(8);

    public void Add(CpuObservation? interval)
    {
        if (interval is null || interval.From >= interval.To || interval.To - interval.From > MaximumGap
            || interval.TotalTicks == 0 || interval.BusyTicks > interval.TotalTicks)
        {
            samples.Clear();
            return;
        }
        // An overlap, missing interval or clock regression starts a new observation.
        // Never double-count counters or describe unobserved time as a continuous window.
        if (samples.Count > 0 && interval.From != samples.Last().To) samples.Clear();
        samples.Enqueue(interval);
        while (samples.Count > 32 || interval.To - samples.Peek().From > MaximumAge) samples.Dequeue();
    }

    public CpuObservationSummary? Summarize(DateTimeOffset now)
    {
        if (samples.Count == 0) return null;
        var last = samples.Last();
        if (now < last.To || now - last.To > MaximumGap) return null;
        // Keep complete intervals only. Splitting a counter delta at the age boundary
        // would invent a distribution of CPU work that was never measured.
        while (samples.Count > 0 && now - samples.Peek().From > MaximumAge) samples.Dequeue();
        if (samples.Count < 3 || last.To - samples.Peek().From < TimeSpan.FromSeconds(6)) return null;

        // UInt128 can exactly sum all 32 ulong intervals without overflow. Weight by
        // real counter time so short UI-triggered reads cannot outweigh longer reads.
        UInt128 busy = 0;
        UInt128 total = 0;
        foreach (var sample in samples)
        {
            busy += sample.BusyTicks;
            total += sample.TotalTicks;
        }
        return new(samples.Peek().From, last.To, samples.Count, (double)busy / (double)total * 100);
    }

    public void Clear() => samples.Clear();
}
