using Win11Cleaner.Tests;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.Windows.Tests;

public static class MonitoringTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("System CPU excludes idle time already included in kernel time", () =>
        {
            var percent = CpuUsageCalculator.SystemPercent(100, 150, 50, 180, 250, 70);
            TestSuite.Assert(percent.HasValue);
            TestSuite.Assert(Math.Abs(percent.GetValueOrDefault() - 100.0 / 3) < 0.00001);
        });

        suite.Add("Unchanged or reset CPU counters are unavailable rather than invented zero", () =>
        {
            TestSuite.Equal<double?>(null, CpuUsageCalculator.SystemPercent(10, 20, 30, 10, 20, 30));
            TestSuite.Equal<double?>(null, CpuUsageCalculator.SystemPercent(10, 20, 30, 9, 25, 40));
            TestSuite.Equal<double?>(null, CpuUsageCalculator.SystemPercent(10, 20, 30, 50, 21, 31));
            TestSuite.Equal<double?>(null, CpuUsageCalculator.SystemPercent(10, 20, 30, 15, 21, 40));
            TestSuite.Equal<double?>(null, CpuUsageCalculator.SystemPercent(0, 0, 0, 0, ulong.MaxValue, ulong.MaxValue));
        });

        suite.Add("System CPU observations retain exact counter deltas and their measured interval", () =>
        {
            var from = DateTimeOffset.UtcNow;
            var to = from.AddSeconds(3);
            var interval = CpuUsageCalculator.SystemObservation(from, to, 100, 150, 50, 180, 250, 70);
            TestSuite.Assert(interval is not null);
            TestSuite.Equal(from, interval!.From); TestSuite.Equal(to, interval.To);
            TestSuite.Equal(40UL, interval.BusyTicks); TestSuite.Equal(120UL, interval.TotalTicks);
            TestSuite.Assert(CpuUsageCalculator.SystemObservation(from, from, 100, 150, 50, 180, 250, 70) is null);
            TestSuite.Assert(CpuUsageCalculator.SystemObservation(to, from, 100, 150, 50, 180, 250, 70) is null);
            TestSuite.Assert(CpuUsageCalculator.SystemObservation(from, to, 100, 150, 50, 99, 250, 70) is null);
            TestSuite.Assert(CpuUsageCalculator.SystemObservation(from, to, 0, 0, 0, 0, ulong.MaxValue, ulong.MaxValue) is null);
        });

        suite.Add("Process CPU is normalized over all logical processors and real elapsed time", () =>
        {
            var percent = CpuUsageCalculator.ProcessPercent(TimeSpan.FromSeconds(10),
                TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(2), 8);
            TestSuite.Equal<double?>(12.5, percent);
            TestSuite.Equal<double?>(null, CpuUsageCalculator.ProcessPercent(TimeSpan.FromSeconds(12),
                TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), 8));
            TestSuite.Equal<double?>(null, CpuUsageCalculator.ProcessPercent(TimeSpan.Zero,
                TimeSpan.FromSeconds(1), TimeSpan.Zero, 8));
        });

        suite.Add("Native system snapshot reports actual memory and an unknown initial CPU sample", () =>
        {
            var monitor = new SystemMonitor();
            var first = monitor.Capture();
            TestSuite.Equal<double?>(null, first.CpuPercent);
            TestSuite.Assert(first.CpuObservation is null);
            TestSuite.Assert(first.TotalMemoryBytes > 0, first.Error ?? "Missing physical memory.");
            TestSuite.Assert(first.AvailableMemoryBytes <= first.TotalMemoryBytes);
            TestSuite.Assert(first.MeasuredAt > DateTimeOffset.Now.AddMinutes(-1));
            var second = monitor.Capture();
            TestSuite.Assert(second.CpuPercent is null or >= 0 and <= 100);
            TestSuite.Equal(second.CpuPercent.HasValue, second.CpuObservation is not null);
            if (second.CpuObservation is { } interval)
            {
                TestSuite.Assert(interval.From < interval.To && interval.TotalTicks > 0 && interval.BusyTicks <= interval.TotalTicks);
                TestSuite.Equal<double?>((double)interval.BusyTicks / interval.TotalTicks * 100, second.CpuPercent);
            }
            if (second.DiskTotalBytes is { } total)
                TestSuite.Assert(total > 0 && second.DiskFreeBytes is { } free && free >= 0 && free <= total);
            monitor.Reset();
            var reset = monitor.Capture();
            TestSuite.Equal<double?>(null, reset.CpuPercent);
            TestSuite.Assert(reset.CpuObservation is null);
        });

        suite.Add("Process snapshots carry a stable identity and never authorize process closure", () =>
        {
            var monitor = new ProcessMonitor();
            var first = monitor.Capture();
            TestSuite.Assert(first.Any(process => process.Pid == Environment.ProcessId),
                monitor.Error ?? "Current test process missing from read-only snapshot.");
            TestSuite.Assert(first.All(process => process.CpuPercent is null));
            TestSuite.Assert(first.All(process => !process.CanRequestClose));
            TestSuite.Assert(first.All(process => process.StartTimeUtc.Kind == DateTimeKind.Utc));
            var second = monitor.Capture();
            TestSuite.Assert(second.All(process => process.CpuPercent is null or >= 0 and <= 100));
            TestSuite.Assert(second.All(process => process.WorkingSetBytes >= 0));
            monitor.Reset();
            TestSuite.Assert(monitor.Capture().All(process => process.CpuPercent is null));
        });

        suite.Add("Cleanup targets stay inside the current user's local data folder", () =>
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.DoNotVerify);
            var targets = CleanupTargets.CreateDefault();
            TestSuite.Assert(targets.Count == 0 || targets.Count == 3);
            foreach (var target in targets)
            {
                TestSuite.Assert(target.RootPath.StartsWith(local + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase));
                TestSuite.Assert(target.MinimumAge >= TimeSpan.FromDays(7));
            }
        });
    }
}
