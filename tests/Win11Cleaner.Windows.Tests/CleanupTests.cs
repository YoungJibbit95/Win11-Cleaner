using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Win11Cleaner.Core.Cleanup;
using Win11Cleaner.Tests;
using Win11Cleaner.Windows.Cleanup;
using static Win11Cleaner.Tests.TestSuite;

namespace Win11Cleaner.Windows.Tests;

public static class CleanupTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("native cleanup deletes only reviewed old files and counts actual logical lengths", ExactDeletion);
        suite.Add("native preparation protects recently created copies with old modification times", RecentCreation);
        suite.Add("native preparation skips locked files and keeps that exclusion in the final result", LockedBeforePreparation);
        suite.Add("native cleanup skips files opened after confirmation preview", LockedAfterPreparation);
        suite.Add("native cleanup skips modified files after preview", ChangedAfterPreparation);
        suite.Add("native cleanup rejects replacement files even when size and timestamps match", ReplacedAfterPreparation);
        suite.Add("native cleanup rejects renamed and recreated parent directories", ReplacedParent);
        suite.Add("native cleanup rejects a junction substituted for its root", RedirectedRoot);
        suite.Add("native cleanup rejects a junction substituted for a reviewed file", ReparseLeaf);
        suite.Add("native preparation excludes hardlinks without deleting either name", HardLink);
        suite.Add("native cleanup refuses alternate stream paths", AlternateStream);
        suite.Add("native cleanup rechecks protected attributes after preview", ProtectedAfterPreparation);
        suite.Add("native cleanup cannot replay or import a plan", ReplayAndSerialization);
        suite.Add("native cleanup refuses another service's plan", ForeignPlan);
        suite.Add("native cleanup expires source analysis and prepared plans", Expiry);
        suite.Add("native cleanup refuses clock rollback", ClockRollback);
        suite.Add("native cleanup consumes a canceled plan without changing files", PreCancelled);
        suite.Add("native cleanup cancellation returns committed work and untouched remainder", PartialCancellation);
        suite.Add("native cleanup records committed work even when progress callbacks throw", FailingProgress);
        suite.Add("native cleanup rejects empty plans and invalid selected categories", InvalidSelection);
        suite.Add("native cleanup never expands a confirmed category selection", SelectedCategoryOnly);
        suite.Add("native cleanup blocks overlapping operations and older plans after a new scan", OperationOverlap);
        suite.Add("native directory handles prevent parent replacement while held", AncestorLocks);
        suite.Add("native FileDispositionInfo matches Windows' one-byte BOOLEAN ABI", DispositionSize);
    }

    private static async Task ExactDeletion()
    {
        using var fixture = new Fixture();
        var old = fixture.CreateFile("old.tmp", "1234567");
        var nested = fixture.CreateFile(Path.Combine("nested", "old.tmp"), "abc");
        var fresh = fixture.CreateFile("fresh.tmp", "keep", daysOld: 1);
        using var outside = new Fixture();
        var outsideFile = outside.CreateFile("keep.tmp", "outside");
        var service = fixture.Service();
        var scan = await service.AnalyzeAsync();
        var plan = await service.PrepareAsync(scan.Id, ["fixture"]);
        Equal(2, plan.PreparedCount);
        Equal(10L, plan.TotalBytes);
        Assert(File.Exists(old) && File.Exists(nested), "Preparation must never delete.");
        var result = await service.ExecuteAsync(plan);
        Equal(2, result.DeletedCount);
        Equal(10L, result.DeletedBytes);
        Equal(0, result.FailedCount);
        Equal(0, result.NotAttemptedCount);
        Assert(!File.Exists(old) && !File.Exists(nested));
        Assert(File.Exists(fresh) && File.Exists(outsideFile));
        Assert(Directory.Exists(Path.GetDirectoryName(nested)), "Cleanup never deletes directories.");
    }

    private static async Task RecentCreation()
    {
        using var fixture = new Fixture();
        var recentCopy = fixture.CreateFile("copied.tmp", "keep", createdDaysOld: 0);
        var old = fixture.CreateFile("old.tmp", "remove");
        var service = fixture.Service();
        var scan = await service.AnalyzeAsync();
        Assert(scan.Candidates.Any(file => file.FullPath == recentCopy));
        var plan = await service.PrepareAsync(scan.Id, ["fixture"]);
        Equal(1, plan.PreparedCount);
        Equal(1, plan.Skipped.Count);
        Assert(plan.Skipped[0].Message.Contains("erstellt", StringComparison.Ordinal));
        var result = await service.ExecuteAsync(plan);
        Equal(1, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Assert(File.Exists(recentCopy) && !File.Exists(old));
    }

    private static async Task LockedBeforePreparation()
    {
        using var fixture = new Fixture();
        var busy = fixture.CreateFile("busy.tmp", "busy");
        var old = fixture.CreateFile("old.tmp", "old");
        var service = fixture.Service();
        var scan = await service.AnalyzeAsync();
        using var held = new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var plan = await service.PrepareAsync(scan.Id, ["fixture"]);
        Equal(1, plan.PreparedCount);
        Equal(1, plan.Skipped.Count);
        var result = await service.ExecuteAsync(plan);
        Equal(1, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Equal(3L, result.DeletedBytes);
        Assert(File.Exists(busy) && !File.Exists(old));
    }

    private static async Task LockedAfterPreparation()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("busy.tmp", "keep");
        var service = fixture.Service();
        var plan = await Prepare(service);
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var result = await service.ExecuteAsync(plan);
        Equal(0, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Equal(0L, result.DeletedBytes);
        Assert(File.Exists(path));
    }

    private static async Task ChangedAfterPreparation()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("change.tmp", "old");
        var service = fixture.Service();
        var plan = await Prepare(service);
        File.WriteAllText(path, "newer and longer");
        var result = await service.ExecuteAsync(plan);
        Equal(0, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Equal("newer and longer", File.ReadAllText(path));
    }

    private static async Task ReplacedAfterPreparation()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("replace.tmp", "same");
        var service = fixture.Service();
        var plan = await Prepare(service);
        var previous = plan.Candidates.Single();
        var identity = plan.NativeFiles.Single().Snapshot.Identity;
        File.Delete(path);
        File.WriteAllText(path, "same");
        File.SetCreationTimeUtc(path, previous.CreationTimeUtc);
        File.SetLastWriteTimeUtc(path, previous.LastWriteTimeUtc);
        using (var handle = NativeFileApi.CreateFileW(FrozenDirectoryChain.ToNativePath(path),
                   NativeFileApi.FileReadAttributes, 7, 0, NativeFileApi.OpenExisting, NativeFileApi.OpenReparsePoint, 0))
        {
            Assert(!handle.IsInvalid && NativeFileApi.GetFileInformationByHandle(handle, out _));
            NativeFileApi.GetFileInformationByHandle(handle, out var information);
            Assert(information.Identity != identity, "Fixture must replace the NTFS file identity.");
        }
        var result = await service.ExecuteAsync(plan);
        Equal(0, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Equal("same", File.ReadAllText(path));
    }

    private static async Task ReplacedParent()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("keep.tmp", "same file identity");
        var service = fixture.Service();
        var plan = await Prepare(service);
        var movedRoot = fixture.Track(fixture.Root + "-moved");
        Directory.Move(fixture.Root, movedRoot);
        Directory.CreateDirectory(fixture.Root);
        File.Move(Path.Combine(movedRoot, "keep.tmp"), path);
        var result = await service.ExecuteAsync(plan);
        Equal(0, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Assert(File.Exists(path));
    }

    private static async Task RedirectedRoot()
    {
        using var outside = new Fixture();
        using var fixture = new Fixture();
        fixture.CreateFile("keep.tmp", "reviewed");
        var outsideFile = outside.CreateFile("keep.tmp", "outside");
        var service = fixture.Service();
        var plan = await Prepare(service);
        var moved = fixture.Track(fixture.Root + "-moved");
        Directory.Move(fixture.Root, moved);
        CreateJunction(fixture.Root, outside.Root);
        fixture.TrackJunction(fixture.Root);
        var result = await service.ExecuteAsync(plan);
        Equal(0, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Equal("outside", File.ReadAllText(outsideFile));
        Assert(File.Exists(Path.Combine(moved, "keep.tmp")));
    }

    private static async Task ReparseLeaf()
    {
        using var outside = new Fixture();
        using var fixture = new Fixture();
        var path = fixture.CreateFile("link.tmp", "reviewed");
        var outsideFile = outside.CreateFile("keep.tmp", "outside");
        var service = fixture.Service();
        var plan = await Prepare(service);
        File.Delete(path);
        CreateJunction(path, outside.Root);
        fixture.TrackJunction(path);
        var result = await service.ExecuteAsync(plan);
        Equal(0, result.DeletedCount);
        Equal(1, result.SkippedCount);
        Equal("outside", File.ReadAllText(outsideFile));
        Assert((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0);
    }

    private static async Task HardLink()
    {
        using var outside = new Fixture();
        using var fixture = new Fixture();
        var path = fixture.CreateFile("linked.tmp", "shared");
        var otherName = Path.Combine(outside.Root, "keep.tmp");
        Assert(CreateHardLinkW(otherName, path, 0), $"Hardlink fixture failed: {Marshal.GetLastWin32Error()}");
        var service = fixture.Service();
        var scan = await service.AnalyzeAsync();
        var plan = await service.PrepareAsync(scan.Id, ["fixture"]);
        Equal(0, plan.PreparedCount);
        Equal(1, plan.Skipped.Count);
        Assert(plan.Skipped.Single().Message.Contains("Hardlinks", StringComparison.Ordinal));
        await ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan));
        Assert(File.Exists(path) && File.Exists(otherName));
    }

    private static void AlternateStream()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("base.tmp", "base");
        var stream = path + ":private";
        File.WriteAllText(stream, "keep");
        var candidate = new CleanupCandidate("fixture", stream, 4, DateTime.UtcNow.AddDays(-10), DateTime.UtcNow.AddDays(-10));
        using var handle = ReviewedFile.TryOpen(fixture.Target, candidate, null, DateTime.UtcNow.AddDays(-7), out _, out _);
        Assert(handle is null);
        Equal("keep", File.ReadAllText(stream));
        Equal("base", File.ReadAllText(path));
    }

    private static async Task ProtectedAfterPreparation()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("protected.tmp", "keep");
        var service = fixture.Service();
        var plan = await Prepare(service);
        File.SetAttributes(path, File.GetAttributes(path) | FileAttributes.ReadOnly);
        try
        {
            var result = await service.ExecuteAsync(plan);
            Equal(0, result.DeletedCount);
            Equal(1, result.SkippedCount);
            Assert(File.Exists(path));
        }
        finally { File.SetAttributes(path, FileAttributes.Normal); }
    }

    private static async Task ReplayAndSerialization()
    {
        using var fixture = new Fixture();
        fixture.CreateFile("old.tmp", "old");
        var service = fixture.Service();
        var plan = await Prepare(service);
        Throws<NotSupportedException>(() => JsonSerializer.Serialize(plan));
        Throws<NotSupportedException>(() => JsonSerializer.Deserialize<PreparedCleanup>("{}"));
        var first = await service.ExecuteAsync(plan);
        Equal(1, first.DeletedCount);
        Assert(plan.IsConsumed);
        await ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan));
    }

    private static async Task ForeignPlan()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("old.tmp", "keep");
        var service = fixture.Service();
        var otherService = fixture.Service();
        var plan = await Prepare(service);
        await ThrowsAsync<InvalidOperationException>(() => otherService.ExecuteAsync(plan));
        Assert(File.Exists(path) && !plan.IsConsumed);
    }

    private static async Task Expiry()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("old.tmp", "keep");
        var clock = new TestClock();
        var service = fixture.Service(clock);
        var scan = await service.AnalyzeAsync();
        clock.Advance(TimeSpan.FromMinutes(15));
        await ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync(scan.Id, ["fixture"]));
        var plan = await Prepare(service);
        clock.Advance(TimeSpan.FromMinutes(15));
        await ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan));
        Assert(File.Exists(path));
    }

    private static async Task ClockRollback()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("old.tmp", "keep");
        var clock = new TestClock();
        var service = fixture.Service(clock);
        var plan = await Prepare(service);
        clock.RollBackWallClock(TimeSpan.FromMinutes(1));
        await ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan));
        Assert(File.Exists(path));
    }

    private static async Task PreCancelled()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("old.tmp", "keep");
        var service = fixture.Service();
        var plan = await Prepare(service);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var result = await service.ExecuteAsync(plan, cancellationToken: cancellation.Token);
        Equal(0, result.DeletedCount);
        Equal(1, result.NotAttemptedCount);
        Assert(result.WasCancelled && plan.IsConsumed && File.Exists(path));
    }

    private static async Task PartialCancellation()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < 3; i++) fixture.CreateFile($"{i}.tmp", "abc");
        var service = fixture.Service();
        var plan = await Prepare(service);
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress<CleanupProgress>(value =>
        {
            if (value.DeletedBytes > 0) cancellation.Cancel();
        });
        var result = await service.ExecuteAsync(plan, progress, cancellation.Token);
        Equal(1, result.DeletedCount);
        Equal(3L, result.DeletedBytes);
        Equal(2, result.NotAttemptedCount);
        Equal(2, Directory.EnumerateFiles(fixture.Root).Count());
        Assert(result.WasCancelled);
    }

    private static async Task FailingProgress()
    {
        using var fixture = new Fixture();
        fixture.CreateFile("one.tmp", "abc");
        fixture.CreateFile("two.tmp", "defg");
        var service = fixture.Service();
        var plan = await Prepare(service);
        var result = await service.ExecuteAsync(plan,
            new InlineProgress<CleanupProgress>(_ => throw new InvalidOperationException("Broken presentation callback")));
        Equal(2, result.DeletedCount);
        Equal(7L, result.DeletedBytes);
        Equal(0, result.FailedCount);
        Equal(0, Directory.EnumerateFiles(fixture.Root).Count());
    }

    private static async Task InvalidSelection()
    {
        using var fixture = new Fixture();
        var service = fixture.Service();
        var scan = await service.AnalyzeAsync();
        await ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync(scan.Id, []));
        await ThrowsAsync<ArgumentException>(() => service.PrepareAsync(scan.Id, ["unknown"]));
        await ThrowsAsync<ArgumentException>(() => service.PrepareAsync(scan.Id, ["fixture", "fixture"]));
        await ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync(Guid.NewGuid(), ["fixture"]));
        var plan = await service.PrepareAsync(scan.Id, ["fixture"]);
        Equal(0, plan.PreparedCount);
        await ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan));
    }

    private static async Task SelectedCategoryOnly()
    {
        using var first = new Fixture();
        using var second = new Fixture();
        var removed = first.CreateFile("old.tmp", "remove");
        var retained = second.CreateFile("keep.tmp", "keep");
        var service = new NativeCleanupService([first.Target, second.Target with { Id = "other" }], TimeProvider.System);
        var scan = await service.AnalyzeAsync();
        var plan = await service.PrepareAsync(scan.Id, ["fixture"]);
        Equal(1, plan.PreparedCount);
        var result = await service.ExecuteAsync(plan);
        Equal(1, result.DeletedCount);
        Assert(!File.Exists(removed) && File.Exists(retained));
    }

    private static async Task OperationOverlap()
    {
        using var fixture = new Fixture();
        var path = fixture.CreateFile("old.tmp", "keep");
        var service = fixture.Service();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var analyzing = service.AnalyzeAsync(new InlineProgress<ScanProgress>(_ =>
        {
            entered.Set();
            if (!release.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("Overlap fixture timed out.");
        }));
        try
        {
            Assert(entered.Wait(TimeSpan.FromSeconds(5)), "Analysis never reached fixture barrier.");
            await ThrowsAsync<InvalidOperationException>(() => service.AnalyzeAsync());
        }
        finally { release.Set(); }
        await analyzing;
        var plan = await Prepare(service);
        await service.AnalyzeAsync();
        await ThrowsAsync<InvalidOperationException>(() => service.ExecuteAsync(plan));
        Assert(File.Exists(path));
    }

    private static void AncestorLocks()
    {
        using var fixture = new Fixture();
        fixture.CreateFile("old.tmp", "keep");
        var moved = fixture.Track(fixture.Root + "-moved");
        using (var chain = FrozenDirectoryChain.TryOpen(fixture.Root, null, out var reason))
        {
            Assert(chain is not null, reason);
            try
            {
                Directory.Move(fixture.Root, moved);
                throw new InvalidOperationException("Held directory was unexpectedly replaceable.");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
            using var writable = NativeFileApi.CreateFileW(FrozenDirectoryChain.ToNativePath(fixture.Root),
                0x40000000, 7, 0, NativeFileApi.OpenExisting,
                NativeFileApi.BackupSemantics | NativeFileApi.OpenReparsePoint, 0);
            Assert(writable.IsInvalid, "A directory must not become writable while the ancestor chain is frozen.");
            Assert(Directory.Exists(fixture.Root) && !Directory.Exists(moved));
        }
        Directory.Move(fixture.Root, moved);
        Directory.Move(moved, fixture.Root);
    }

    private static void DispositionSize() => Equal(1, Marshal.SizeOf<NativeFileApi.FileDisposition>());

    private static async Task<PreparedCleanup> Prepare(NativeCleanupService service)
    {
        var scan = await service.AnalyzeAsync();
        var plan = await service.PrepareAsync(scan.Id, ["fixture"]);
        Assert(plan.PreparedCount > 0, "Fixture produced no prepared files: " + string.Join(" | ", plan.Skipped.Select(file => file.Message)));
        return plan;
    }

    private static void CreateJunction(string link, string target)
    {
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Junction fixture could not start.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(10_000) || process.ExitCode != 0)
            throw new InvalidOperationException($"Junction fixture failed: {output} {error}");
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string newFileName, string existingFileName, nint securityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectoryW(string path);

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        private long _timestamp;
        public override DateTimeOffset GetUtcNow() => _now;
        public override long GetTimestamp() => _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public void Advance(TimeSpan amount) { _now += amount; _timestamp += amount.Ticks; }
        public void RollBackWallClock(TimeSpan amount) => _now -= amount;
    }

    private sealed class Fixture : IDisposable
    {
        private readonly List<string> _extraPaths = [];
        private readonly List<string> _junctions = [];
        public string Root { get; }
        public CleanupTarget Target => new("fixture", "Isolierte Testdateien", "Test", Root, TimeSpan.FromDays(7));
        public Fixture()
        {
            var path = Path.Combine(Path.GetTempPath(), "Win11Cleaner.Cleanup.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            // Hosted Windows TEMP can contain an 8.3 alias. Use the actual long path
            // for test fixtures, as the production known-folder catalog already does.
            using var handle = NativeFileApi.CreateFileW(FrozenDirectoryChain.ToNativePath(path),
                NativeFileApi.FileReadAttributes, 7, 0, NativeFileApi.OpenExisting,
                NativeFileApi.BackupSemantics | NativeFileApi.OpenReparsePoint, 0);
            if (handle.IsInvalid || !FrozenDirectoryChain.TryGetFinalPath(handle, out var canonical))
                throw new InvalidOperationException("Could not resolve the native fixture directory.");
            Root = canonical;
        }
        public NativeCleanupService Service(TimeProvider? clock = null) => new([Target], clock ?? TimeProvider.System);
        public string Track(string path) { _extraPaths.Add(path); return path; }
        public void TrackJunction(string path) => _junctions.Add(path);

        public string CreateFile(string relativePath, string contents, int daysOld = 10, int? createdDaysOld = null)
        {
            var path = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, contents);
            File.SetCreationTimeUtc(path, DateTime.UtcNow.AddDays(-(createdDaysOld ?? daysOld)));
            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
            return path;
        }

        public void Dispose()
        {
            // Unlink the junction itself even when its target no longer exists.
            // Managed recursive deletion can reject a dangling reparse-point leaf.
            for (var index = _junctions.Count - 1; index >= 0; index--)
            {
                if (RemoveDirectoryW(_junctions[index])) continue;
                var error = Marshal.GetLastWin32Error();
                if (error is not (2 or 3))
                    throw new IOException($"Could not remove test junction (Windows error {error}).");
            }
            foreach (var path in new[] { Root }.Concat(_extraPaths))
            {
                try
                {
                    var attributes = File.GetAttributes(path);
                    Directory.Delete(path, recursive: (attributes & FileAttributes.ReparsePoint) == 0);
                }
                catch (DirectoryNotFoundException) { }
                catch (FileNotFoundException) { }
            }
        }
    }
}
