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
            TestSuite.Assert(first.TotalMemoryBytes > 0, first.Error ?? "Missing physical memory.");
            TestSuite.Assert(first.AvailableMemoryBytes <= first.TotalMemoryBytes);
            TestSuite.Assert(first.MeasuredAt > DateTimeOffset.Now.AddMinutes(-1));
            var second = monitor.Capture();
            TestSuite.Assert(second.CpuPercent is null or >= 0 and <= 100);
            if (second.DiskTotalBytes is { } total)
                TestSuite.Assert(total > 0 && second.DiskFreeBytes is { } free && free >= 0 && free <= total);
            monitor.Reset();
            TestSuite.Equal<double?>(null, monitor.Capture().CpuPercent);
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
