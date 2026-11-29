using System.Diagnostics;
using System.Reflection;
using Win11Cleaner.Windows.Optimization;
using Win11Cleaner.Tests;
using static Win11Cleaner.Tests.TestSuite;

namespace Win11Cleaner.Windows.Tests;

public static class BackgroundTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("gaming profile saves originals before writes and restores real native settings", GamingRoundTrip);
        suite.Add("desktop profile changes EcoQoS without changing CPU priority", DesktopRoundTrip);
        suite.Add("gaming profile never raises an already idle process", PreserveIdle);
        suite.Add("foreground applications and their other processes are excluded", ForegroundExclusion);
        suite.Add("foreground guard restores the whole selected application", ForegroundRestore);
        suite.Add("production allowlist excludes the controlled test executable", ProductionExclusion);
        suite.Add("background plans are single-use and cannot overwrite settings changed after preview", ReplayAndChangedPreview);
        suite.Add("failed write-ahead persistence leaves native settings unchanged", FailedIntentSave);
        suite.Add("restored native state remains accurate when journal completion fails", FailedCompletionSave);
        suite.Add("restoration preserves an externally changed priority independently", PreserveExternalPriority);
        suite.Add("restoration preserves externally changed EcoQoS independently", PreserveExternalEco);
        suite.Add("a new service recovers durable originals after interrupted ownership", Recovery);
        suite.Add("old-session recovery never mutates a current-session process", PreviousSession);
        suite.Add("recovery cannot act on a mismatched process creation time", ReusedIdentity);
        suite.Add("crafted high-priority backup is rejected before native mutation", RejectCraftedBackup);
        suite.Add("background plan cancellation and expiry cause no changes", CancelAndExpire);
        suite.Add("background plan rejects clock rollback", ClockRollback);
        suite.Add("recovery releases ended processes without touching new processes", EndedProcess);
        suite.Add("pre-existing EcoQoS is preserved when gaming priority is restored", PreserveOriginalEco);
        suite.Add("selection rejects duplicate and excessive process identities", SelectionBounds);
    }

    private static async Task GamingRoundTrip()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var service = helper.Service(store);
        var plan = await Prepare(service, helper, BackgroundProfile.Gaming);
        var observedBeforeMutation = false;
        store.OnWrite = pending =>
        {
            if (pending.Count > 0)
            {
                Equal(helper.Original, helper.Settings());
                observedBeforeMutation = true;
            }
        };
        var applied = await service.ApplyAsync(plan);
        Equal(0, applied.FailedCount);
        Equal(1, applied.ChangedCount);
        Assert(observedBeforeMutation && service.HasActiveChanges);
        Equal(1, store.Items.Count);
        var current = helper.Settings();
        Equal(NativeProcessApi.BelowNormalPriority, current.Priority);
        Equal(1u, current.ControlMask & 1);
        Equal(1u, current.StateMask & 1);
        var restored = await service.RestoreAllAsync();
        Equal(0, restored.FailedCount);
        Equal(1, restored.RestoredCount);
        Equal(helper.Original, helper.Settings());
        Equal(0, store.Items.Count);
        Assert(!service.HasActiveChanges);
    }

    private static async Task DesktopRoundTrip()
    {
        using var helper = new Helper();
        var service = helper.Service(new MemoryStore());
        var applied = await service.ApplyAsync(await Prepare(service, helper, BackgroundProfile.Desktop));
        Equal(1, applied.ChangedCount);
        Equal(helper.Original.Priority, helper.Settings().Priority);
        Equal(1u, helper.Settings().StateMask & 1);
        await service.RestoreAllAsync();
        Equal(helper.Original, helper.Settings());
    }

    private static async Task PreserveIdle()
    {
        using var helper = new Helper();
        helper.SetPriority(NativeProcessApi.IdlePriority);
        var original = helper.Settings();
        var service = helper.Service(new MemoryStore());
        var plan = await Prepare(service, helper, BackgroundProfile.Gaming);
        Assert(!plan.Changes.Single().ChangesPriority);
        Equal(1, (await service.ApplyAsync(plan)).ChangedCount);
        Equal(NativeProcessApi.IdlePriority, helper.Settings().Priority);
        await service.RestoreAllAsync();
        Equal(original, helper.Settings());
    }

    private static async Task ForegroundExclusion()
    {
        using var helper = new Helper();
        using var foreground = new Helper();
        var service = helper.Service(new MemoryStore(), foregroundPid: () => foreground.Pid);
        var candidates = await service.InspectAsync();
        Assert(candidates.Where(candidate => candidate.Pid == helper.Pid).All(candidate => !candidate.IsEligible));
        var plan = await service.PrepareAsync(BackgroundProfile.Gaming, [helper.Candidate]);
        Equal(0, plan.PreparedCount);
        Assert(plan.Skipped.Single().Message.Contains("Vordergrund", StringComparison.Ordinal));
        await ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(plan));
        Equal(helper.Original, helper.Settings());
    }

    private static async Task ForegroundRestore()
    {
        using var helper = new Helper();
        using var anotherProcess = new Helper();
        var foregroundPid = 0;
        var service = helper.Service(new MemoryStore(), foregroundPid: () => foregroundPid);
        await service.ApplyAsync(await Prepare(service, helper, BackgroundProfile.Gaming));
        Equal(1, service.ActiveCount);
        foregroundPid = anotherProcess.Pid;
        var restored = await service.RestoreForegroundAsync();
        Equal(1, restored.RestoredCount);
        Equal(helper.Original, helper.Settings());
        Equal(anotherProcess.Original, anotherProcess.Settings());
        Equal(0, service.ActiveCount);
    }

    private static async Task ProductionExclusion()
    {
        using var helper = new Helper();
        var service = new BackgroundSessionService(new MemoryStore());
        var plan = await service.PrepareAsync(BackgroundProfile.Desktop, [helper.Candidate]);
        Equal(0, plan.PreparedCount);
        Equal(1, plan.Skipped.Count);
        Equal(helper.Original, helper.Settings());
    }

    private static async Task ReplayAndChangedPreview()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var service = helper.Service(store);
        var plan = await Prepare(service, helper, BackgroundProfile.Gaming);
        helper.SetPriority(NativeProcessApi.IdlePriority);
        var result = await service.ApplyAsync(plan);
        Equal(0, result.ChangedCount);
        Equal(BackgroundResultStatus.ExternalChange, result.Results.Single().Status);
        Equal(0, store.Items.Count);
        Equal(NativeProcessApi.IdlePriority, helper.Settings().Priority);
        await ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(plan));
    }

    private static async Task FailedIntentSave()
    {
        using var helper = new Helper();
        var store = new MemoryStore { FailWrites = true };
        var service = helper.Service(store);
        var result = await service.ApplyAsync(await Prepare(service, helper, BackgroundProfile.Gaming));
        Equal(1, result.FailedCount);
        Equal(0, result.ChangedCount);
        Equal(helper.Original, helper.Settings());
        Equal(0, service.ActiveCount);
    }

    private static async Task FailedCompletionSave()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var service = helper.Service(store);
        await service.ApplyAsync(await Prepare(service, helper, BackgroundProfile.Gaming));
        store.FailWrites = true;
        var result = await service.RestoreAllAsync();
        Equal(1, result.FailedCount);
        Equal(1, result.RestoredCount);
        Equal(helper.Original, helper.Settings());
        Equal(1, service.ActiveCount);
        Equal(1, store.Items.Count);
        store.FailWrites = false;
        var recovery = helper.Service(store);
        var recovered = await recovery.RecoverAsync();
        Equal(0, recovered.FailedCount);
        Equal(0, recovery.ActiveCount);
        Equal(helper.Original, helper.Settings());
    }

    private static async Task PreserveExternalPriority()
    {
        using var helper = new Helper();
        var service = helper.Service(new MemoryStore());
        await service.ApplyAsync(await Prepare(service, helper, BackgroundProfile.Gaming));
        helper.SetPriority(NativeProcessApi.IdlePriority);
        var result = await service.RestoreAllAsync();
        Equal(BackgroundResultStatus.ExternalChange, result.Results.Single().Status);
        Equal(NativeProcessApi.IdlePriority, helper.Settings().Priority);
        Equal(helper.Original.ControlMask & 1, helper.Settings().ControlMask & 1);
        Equal(helper.Original.StateMask & 1, helper.Settings().StateMask & 1);
        Equal(0, service.ActiveCount);
    }

    private static async Task PreserveExternalEco()
    {
        using var helper = new Helper();
        var service = helper.Service(new MemoryStore());
        await service.ApplyAsync(await Prepare(service, helper, BackgroundProfile.Gaming));
        helper.SetPower(1, 0);
        var result = await service.RestoreAllAsync();
        Equal(BackgroundResultStatus.ExternalChange, result.Results.Single().Status);
        Equal(helper.Original.Priority, helper.Settings().Priority);
        Equal(1u, helper.Settings().ControlMask & 1);
        Equal(0u, helper.Settings().StateMask & 1);
        Equal(0, service.ActiveCount);
    }

    private static async Task Recovery()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var first = helper.Service(store);
        await first.ApplyAsync(await Prepare(first, helper, BackgroundProfile.Gaming));
        var second = helper.Service(store);
        var recovered = await second.RecoverAsync();
        Equal(1, recovered.RestoredCount);
        Equal(0, recovered.FailedCount);
        Equal(helper.Original, helper.Settings());
        Equal(0, store.Items.Count);
    }

    private static async Task PreviousSession()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var first = helper.Service(store);
        await first.ApplyAsync(await Prepare(first, helper, BackgroundProfile.Gaming));
        var applied = helper.Settings();
        store.Items = [store.Items.Single() with { SessionId = store.Items.Single().SessionId + 100 }];
        var recovery = helper.Service(store);
        var result = await recovery.RecoverAsync();
        Equal(BackgroundResultStatus.Ended, result.Results.Single().Status);
        Equal(applied, helper.Settings());
        Equal(0, recovery.ActiveCount);
        await first.RestoreAllAsync();
        Equal(helper.Original, helper.Settings());
    }

    private static async Task ReusedIdentity()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var first = helper.Service(store);
        await first.ApplyAsync(await Prepare(first, helper, BackgroundProfile.Gaming));
        var applied = helper.Settings();
        store.Items = [store.Items.Single() with { StartTimeUtc = store.Items.Single().StartTimeUtc.AddTicks(-1) }];
        var recovery = helper.Service(store);
        var result = await recovery.RecoverAsync();
        Equal(BackgroundResultStatus.Ended, result.Results.Single().Status);
        Equal(applied, helper.Settings());
        Equal(0, store.Items.Count);
        await first.RestoreAllAsync();
    }

    private static async Task RejectCraftedBackup()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var source = helper.Service(store);
        var plan = await Prepare(source, helper, BackgroundProfile.Gaming);
        store.Items = [plan.Changes.Single() with { OriginalPriorityClass = 0x100 }];
        var recovery = helper.Service(store);
        await ThrowsAsync<InvalidDataException>(() => recovery.RecoverAsync());
        Equal(helper.Original, helper.Settings());
        Equal(1, store.Items.Count);
    }

    private static async Task CancelAndExpire()
    {
        using var helper = new Helper();
        var clock = new TestClock();
        var service = helper.Service(new MemoryStore(), clock);
        var plan = await Prepare(service, helper, BackgroundProfile.Gaming);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var result = await service.ApplyAsync(plan, cancellation.Token);
        Equal(0, result.ChangedCount);
        Assert(plan.IsConsumed);
        Equal(helper.Original, helper.Settings());
        var expiring = await Prepare(service, helper, BackgroundProfile.Desktop);
        clock.Advance(TimeSpan.FromMinutes(2));
        await ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(expiring));
        Equal(helper.Original, helper.Settings());
    }

    private static async Task ClockRollback()
    {
        using var helper = new Helper();
        var clock = new TestClock();
        var service = helper.Service(new MemoryStore(), clock);
        var plan = await Prepare(service, helper, BackgroundProfile.Desktop);
        clock.RollBack();
        await ThrowsAsync<InvalidOperationException>(() => service.ApplyAsync(plan));
        Equal(helper.Original, helper.Settings());
    }

    private static async Task EndedProcess()
    {
        using var helper = new Helper();
        var store = new MemoryStore();
        var service = helper.Service(store);
        await service.ApplyAsync(await Prepare(service, helper, BackgroundProfile.Desktop));
        helper.Stop();
        var result = await service.RestoreAllAsync();
        Equal(BackgroundResultStatus.Ended, result.Results.Single().Status);
        Equal(0, service.ActiveCount);
        Equal(0, store.Items.Count);
    }

    private static async Task PreserveOriginalEco()
    {
        using var helper = new Helper();
        helper.SetPower(1, 1);
        var original = helper.Settings();
        var service = helper.Service(new MemoryStore());
        var plan = await Prepare(service, helper, BackgroundProfile.Gaming);
        Assert(!plan.Changes.Single().ChangesEco && plan.Changes.Single().ChangesPriority);
        await service.ApplyAsync(plan);
        await service.RestoreAllAsync();
        Equal(original, helper.Settings());
    }

    private static async Task SelectionBounds()
    {
        using var helper = new Helper();
        var service = helper.Service(new MemoryStore());
        await ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync(BackgroundProfile.Desktop, []));
        await ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync(BackgroundProfile.Desktop, [helper.Candidate, helper.Candidate]));
        await ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync(BackgroundProfile.Desktop,
            Enumerable.Repeat(helper.Candidate, 33)));
        Equal(helper.Original, helper.Settings());
    }

    private static async Task<BackgroundPlan> Prepare(BackgroundSessionService service, Helper helper, BackgroundProfile profile)
    {
        var plan = await service.PrepareAsync(profile, [helper.Candidate]);
        Assert(plan.PreparedCount == 1 && plan.Skipped.Count == 0,
            "Controlled helper was not prepared: " + string.Join(" | ", plan.Skipped.Select(row => row.Message)));
        return plan;
    }

    private sealed class MemoryStore : IBackgroundStateStore
    {
        public IReadOnlyList<BackgroundChange> Items { get; set; } = [];
        public bool FailWrites { get; set; }
        public Action<IReadOnlyList<BackgroundChange>>? OnWrite { get; set; }
        public Task<IReadOnlyList<BackgroundChange>> ReadAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BackgroundChange>>(Items.ToArray());
        public Task WriteAsync(IReadOnlyList<BackgroundChange> pending, CancellationToken cancellationToken = default)
        {
            if (FailWrites) throw new IOException("Injected durable store failure.");
            OnWrite?.Invoke(pending);
            Items = pending.ToArray();
            return Task.CompletedTask;
        }
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        private long _timestamp;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long GetTimestamp() => _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan amount) { _now += amount; _timestamp += amount.Ticks; }
        public void RollBack() => _now -= TimeSpan.FromMinutes(1);
    }

    private sealed class Helper : IDisposable
    {
        private readonly Process _process;
        private readonly string _executable;
        public int Pid => _process.Id;
        public ProcessSettings Original { get; }
        public BackgroundCandidate Candidate { get; }

        public Helper()
        {
            _executable = Path.ChangeExtension(Assembly.GetExecutingAssembly().Location, ".exe");
            var info = new ProcessStartInfo(_executable) { UseShellExecute = false, CreateNoWindow = true };
            info.ArgumentList.Add("--background-test-helper");
            _process = Process.Start(info) ?? throw new InvalidOperationException("Could not launch controlled background helper.");
            try
            {
                using var process = Open();
                var original = process.ReadSettings();
                process.SetPower(original.ControlMask & ~1u, original.StateMask & ~1u);
                process.SetPriority(NativeProcessApi.NormalPriority);
                Original = process.ReadSettings();
                Candidate = new(process.Pid, process.StartTimeUtc, "Testhelfer", process.ExecutablePath, true, "Isolierter Testprozess");
            }
            catch { Stop(); _process.Dispose(); throw; }
        }

        public BackgroundSessionService Service(MemoryStore store, TimeProvider? clock = null, Func<int>? foregroundPid = null)
            => new(store, new SupportedBackgroundApps(_executable, "Testhelfer"), clock ?? TimeProvider.System, foregroundPid ?? (() => 0));
        public ProcessSettings Settings() { using var process = Open(); return process.ReadSettings(); }
        public void SetPriority(uint priority) { using var process = Open(); process.SetPriority(priority); }
        public void SetPower(uint control, uint state) { using var process = Open(); process.SetPower(control, state); }
        private ProcessControl Open() => ProcessControl.TryOpen(_process.Id, true, out var reason)
            ?? throw new InvalidOperationException("Controlled helper unavailable: " + reason);
        public void Stop()
        {
            if (!_process.HasExited) { _process.Kill(); _process.WaitForExit(5000); }
        }
        public void Dispose() { Stop(); _process.Dispose(); }
    }
}
