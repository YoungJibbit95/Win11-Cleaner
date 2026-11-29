using Win11Cleaner.Core.Monitoring;
using static Win11Cleaner.Tests.TestSuite;

namespace Win11Cleaner.Tests;

public static class CpuObservationTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("CPU observations weight unequal sampling intervals by actual counter totals", () =>
        {
            var window = new CpuObservationWindow();
            var at = DateTimeOffset.UtcNow;
            window.Add(new(at, at.AddSeconds(1), 0, 100));
            window.Add(new(at.AddSeconds(1), at.AddSeconds(2), 0, 100));
            window.Add(new(at.AddSeconds(2), at.AddSeconds(8), 600, 600));
            var summary = window.Summarize(at.AddSeconds(8));
            Assert(summary is not null);
            Equal(3, summary!.Samples); Equal(75d, summary.MeanPercent);
            Equal(at, summary.From); Equal(at.AddSeconds(8), summary.To);
        });
        suite.Add("Splitting a CPU interval into more UI reads does not change its mean", () =>
        {
            var coarse = new CpuObservationWindow();
            var frequent = new CpuObservationWindow();
            var at = DateTimeOffset.UtcNow;
            for (var second = 0; second < 9; second++)
                frequent.Add(new(at.AddSeconds(second), at.AddSeconds(second + 1), second < 3 ? 100UL : 0, 100));
            for (var part = 0; part < 3; part++)
                coarse.Add(new(at.AddSeconds(part * 3), at.AddSeconds((part + 1) * 3), part == 0 ? 300UL : 0, 300));
            var first = coarse.Summarize(at.AddSeconds(9));
            var secondResult = frequent.Summarize(at.AddSeconds(9));
            Assert(first is not null && secondResult is not null);
            Equal(first!.MeanPercent, secondResult!.MeanPercent);
            Equal(first.From, secondResult.From); Equal(first.To, secondResult.To);
        });
        suite.Add("CPU observations reject incomplete or stale windows and restart after a gap", () =>
        {
            var window = new CpuObservationWindow();
            var at = DateTimeOffset.UtcNow;
            window.Add(new(at, at.AddSeconds(3), 10, 100));
            window.Add(new(at.AddSeconds(3), at.AddSeconds(6), 10, 100));
            Assert(window.Summarize(at.AddSeconds(6)) is null);
            window.Add(new(at.AddSeconds(6), at.AddSeconds(9), 10, 100));
            Assert(window.Summarize(at.AddSeconds(9)) is not null);
            Assert(window.Summarize(at.AddSeconds(18)) is null);
            Assert(window.Summarize(at.AddSeconds(8)) is null);
            window.Add(new(at.AddSeconds(10), at.AddSeconds(13), 20, 100));
            Assert(window.Summarize(at.AddSeconds(13)) is null);
            window.Add(new(at.AddSeconds(13), at.AddSeconds(16), 20, 100));
            window.Add(new(at.AddSeconds(16), at.AddSeconds(19), 20, 100));
            var restarted = window.Summarize(at.AddSeconds(19));
            Assert(restarted is not null);
            Equal(at.AddSeconds(10), restarted!.From); Equal(20d, restarted.MeanPercent);
        });
        suite.Add("Overlapping or regressing CPU intervals cannot be counted twice", () =>
        {
            var window = new CpuObservationWindow();
            var at = DateTimeOffset.UtcNow;
            for (var part = 0; part < 3; part++)
                window.Add(new(at.AddSeconds(part * 3), at.AddSeconds((part + 1) * 3), 100, 100));
            window.Add(new(at.AddSeconds(3), at.AddSeconds(6), 20, 100));
            Assert(window.Summarize(at.AddSeconds(6)) is null);
            window.Add(new(at.AddSeconds(6), at.AddSeconds(9), 20, 100));
            window.Add(new(at.AddSeconds(9), at.AddSeconds(12), 20, 100));
            var summary = window.Summarize(at.AddSeconds(12));
            Assert(summary is not null);
            Equal(3, summary!.Samples); Equal(at.AddSeconds(3), summary.From); Equal(20d, summary.MeanPercent);
        });
        suite.Add("Missing, invalid and overlong CPU intervals clear the observation", () =>
        {
            var at = DateTimeOffset.UtcNow;
            CpuObservation?[] invalid =
            [
                null,
                new(at.AddSeconds(9), at.AddSeconds(9), 10, 100),
                new(at.AddSeconds(10), at.AddSeconds(9), 10, 100),
                new(at.AddSeconds(9), at.AddSeconds(12), 0, 0),
                new(at.AddSeconds(9), at.AddSeconds(12), 101, 100),
                new(at.AddSeconds(9), at.AddSeconds(18), 10, 100)
            ];
            foreach (var interval in invalid)
            {
                var window = new CpuObservationWindow();
                for (var part = 0; part < 3; part++)
                    window.Add(new(at.AddSeconds(part * 3), at.AddSeconds((part + 1) * 3), 10, 100));
                Assert(window.Summarize(at.AddSeconds(9)) is not null);
                window.Add(interval);
                Assert(window.Summarize(at.AddSeconds(12)) is null);
            }
        });
        suite.Add("CPU age limit keeps whole measured intervals instead of inventing partial deltas", () =>
        {
            var window = new CpuObservationWindow();
            var at = DateTimeOffset.UtcNow;
            for (var part = 0; part < 12; part++)
                window.Add(new(at.AddSeconds(part * 3), at.AddSeconds((part + 1) * 3), part < 2 ? 100UL : 20, 100));
            var summary = window.Summarize(at.AddSeconds(36));
            Assert(summary is not null);
            Equal(10, summary!.Samples); Equal(at.AddSeconds(6), summary.From); Equal(20d, summary.MeanPercent);
            var aged = window.Summarize(at.AddSeconds(37));
            Assert(aged is not null);
            Equal(9, aged!.Samples); Equal(at.AddSeconds(9), aged.From); Equal(at.AddSeconds(36), aged.To);
        });
        suite.Add("Frequent CPU reads are bounded to 32 intervals", () =>
        {
            var window = new CpuObservationWindow();
            var at = DateTimeOffset.UtcNow;
            for (var part = 0; part < 40; part++)
                window.Add(new(at.AddMilliseconds(part * 250), at.AddMilliseconds((part + 1) * 250), 20, 100));
            var summary = window.Summarize(at.AddSeconds(10));
            Assert(summary is not null);
            Equal(32, summary!.Samples); Equal(at.AddSeconds(2), summary.From); Equal(20d, summary.MeanPercent);
            window.Clear();
            Assert(window.Summarize(at.AddSeconds(10)) is null);
        });
        suite.Add("CPU aggregation cannot overflow when summing valid counter deltas", () =>
        {
            var window = new CpuObservationWindow();
            var at = DateTimeOffset.UtcNow;
            for (var part = 0; part < 3; part++)
                window.Add(new(at.AddSeconds(part * 2), at.AddSeconds((part + 1) * 2), ulong.MaxValue / 2, ulong.MaxValue));
            var summary = window.Summarize(at.AddSeconds(6));
            Assert(summary is not null);
            Assert(Math.Abs(summary!.MeanPercent - 50) < 0.000001);
            window.Clear();
            for (var part = 0; part < 3; part++)
                window.Add(new(at.AddSeconds(part * 2), at.AddSeconds((part + 1) * 2), 0, 100));
            Equal(0d, window.Summarize(at.AddSeconds(6))!.MeanPercent);
        });
    }
}
