using System.Diagnostics;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Win11Cleaner.Core.Cleanup;
using static Win11Cleaner.Tests.TestSuite;

namespace Win11Cleaner.Tests;

public static class ScanTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("scan includes only old files and leaves all content intact", OldFilesOnly);
        suite.Add("scan traverses nested folders once and reports exact logical byte sizes", NestedFiles);
        suite.Add("scan normalizes duplicate and overlapping roots without double-counting", Overlap);
        suite.Add("scan rejects duplicate category ids", DuplicateIds);
        suite.Add("scan rejects filesystem and user-profile roots", DangerousRoots);
        suite.Add("path boundary check rejects sibling prefixes and traversal", PrefixBoundary);
        suite.Add("path validation rejects ambiguous, relative, device and network paths", InvalidPaths);
        suite.Add("scan refuses a junction or symlink as its target", RootLink);
        suite.Add("scan refuses reparse ancestors above the target", AncestorLink);
        suite.Add("scan skips nested links and cannot follow a directory cycle", NestedLink);
        suite.Add("scan skips read-only files", ReadOnlyFile);
        suite.Add("scan reports missing roots without crashing", MissingRoot);
        suite.Add("scan caps the number of examined files", FileLimit);
        suite.Add("scan caps candidate memory and marks the result partial", CandidateLimit);
        suite.Add("scan bounds depth rather than overflowing the stack", DepthLimit);
        suite.Add("scan caps directory traversal", DirectoryLimit);
        suite.Add("scan applies a time budget", TimeLimit);
        suite.Add("scan caps issue memory", IssueLimit);
        suite.Add("scan respects pre-cancellation", PreCancelled);
        suite.Add("scan cancellation during progress never returns a partial plan", MidScanCancellation);
        suite.Add("scan options reject impossible limits", InvalidOptions);
        suite.Add("scan supports an empty target catalog", EmptyCatalog);
    }

    private static async Task OldFilesOnly()
    {
        using var fixture = new Fixture();
        var old = fixture.File("old.tmp", "old content", daysOld: 10);
        var recent = fixture.File("recent.tmp", "recent content", daysOld: 1);
        var future = fixture.File("future.tmp", "future content", daysOld: -1);
        var result = await new CleanupScanner().ScanAsync([fixture.Target()]);
        Equal(1, result.Candidates.Count);
        Equal(old, result.Candidates[0].FullPath);
        Equal(11L, result.TotalBytes);
        Assert(System.IO.File.Exists(old) && System.IO.File.Exists(recent) && System.IO.File.Exists(future));
        Equal("old content", System.IO.File.ReadAllText(old));
        Assert(!result.Truncated);
        Assert(result.Id != Guid.Empty);
        Assert(result.CreatedAt <= DateTimeOffset.UtcNow);
    }

    private static async Task NestedFiles()
    {
        using var fixture = new Fixture();
        fixture.File("a.tmp", "a");
        fixture.File(Path.Combine("nested", "b.tmp"), "bbb");
        fixture.File(Path.Combine("nested", "more", "empty.tmp"), string.Empty);
        var progress = new List<ScanProgress>();
        var result = await new CleanupScanner().ScanAsync([fixture.Target()], new InlineProgress(progress.Add));
        Equal(3, result.Candidates.Count);
        Equal(4L, result.TotalBytes);
        Equal(3, progress[^1].VisitedFiles);
        Equal(3, progress[^1].CandidateFiles);
        Equal(4L, progress[^1].CandidateBytes);
        Assert(result.Candidates.All(candidate => candidate.TargetId == "fixture"));
    }

    private static async Task Overlap()
    {
        using var fixture = new Fixture();
        fixture.File("root.tmp", "root");
        var nested = Path.Combine(fixture.Root, "nested");
        fixture.File(Path.Combine("nested", "child.tmp"), "child");
        var target = fixture.Target();
        var result = await new CleanupScanner().ScanAsync([
            target with { Id = "nested", RootPath = nested },
            target,
            target with { Id = "duplicate", RootPath = fixture.Root + Path.DirectorySeparatorChar }
        ]);
        Equal(2, result.Candidates.Count);
        Equal(9L, result.TotalBytes);
        Assert(result.Candidates.All(candidate => candidate.TargetId == "fixture"));
        Equal(2, result.Issues.Count(issue => issue.Kind == ScanIssueKind.InvalidTarget));
    }

    private static async Task DuplicateIds()
    {
        using var fixture = new Fixture();
        fixture.File("old.tmp", "old");
        var result = await new CleanupScanner().ScanAsync([fixture.Target(), fixture.Target()]);
        Equal(1, result.Candidates.Count);
        Assert(result.Issues.Any(issue => issue.Kind == ScanIssueKind.InvalidTarget));
    }

    private static async Task DangerousRoots()
    {
        using var fixture = new Fixture();
        var target = fixture.Target();
        var volume = Path.GetPathRoot(fixture.Root)!;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var result = await new CleanupScanner().ScanAsync([
            target with { RootPath = volume }, target with { Id = "profile", RootPath = profile }
        ]);
        Equal(0, result.Candidates.Count);
        Equal(2, result.Issues.Count(issue => issue.Kind == ScanIssueKind.InvalidTarget));
    }

    private static void PrefixBoundary()
    {
        using var fixture = new Fixture();
        Assert(PathSafety.IsWithinRoot(fixture.Root, Path.Combine(fixture.Root, "file.tmp")));
        Assert(!PathSafety.IsWithinRoot(fixture.Root, fixture.Root));
        Assert(!PathSafety.IsWithinRoot(fixture.Root, fixture.Root + "-other" + Path.DirectorySeparatorChar + "file.tmp"));
        Assert(!PathSafety.IsWithinRoot(fixture.Root, Path.Combine(fixture.Root, "..", "escape.tmp")));
    }

    private static void InvalidPaths()
    {
        string[] invalid = [string.Empty, " ", ".", "relative/path", @"\\server\share\temp", @"\\?\C:\Temp", "//server/share/temp"];
        foreach (var value in invalid)
            Assert(!PathSafety.TryNormalizeRoot(value, out _, out _), $"Accepted invalid root: {value}");
        using var fixture = new Fixture();
        Assert(!PathSafety.TryNormalizeRoot(Path.Combine(fixture.Root, "..", "other"), out _, out _));
        Assert(!PathSafety.TryNormalizeRoot(Path.Combine(fixture.Root, "file:stream"), out _, out _));
        Assert(PathSafety.TryNormalizeRoot(fixture.Root, out var normalized, out _));
        Equal(fixture.Root, normalized);
    }

    private static async Task RootLink()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        outside.File("keep.tmp", "outside");
        var link = fixture.Link("link", outside.Root);
        var result = await new CleanupScanner().ScanAsync([fixture.Target() with { RootPath = link }]);
        Equal(0, result.Candidates.Count);
        Assert(result.Issues.Any(issue => issue.Kind == ScanIssueKind.LinkSkipped));
    }

    private static async Task AncestorLink()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        outside.File(Path.Combine("child", "keep.tmp"), "outside");
        var link = fixture.Link("link", outside.Root);
        var result = await new CleanupScanner().ScanAsync([fixture.Target() with { RootPath = Path.Combine(link, "child") }]);
        Equal(0, result.Candidates.Count);
        Assert(result.Issues.Any(issue => issue.Kind == ScanIssueKind.LinkSkipped));
    }

    private static async Task NestedLink()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        fixture.File("included.tmp", "inside");
        outside.File("keep.tmp", "outside");
        fixture.Link("escape", outside.Root);
        fixture.Link("cycle", fixture.Root);
        var result = await new CleanupScanner().ScanAsync([fixture.Target()]);
        Equal(1, result.Candidates.Count);
        Equal(6L, result.TotalBytes);
        Equal(2, result.Issues.Count(issue => issue.Kind == ScanIssueKind.LinkSkipped));
        Assert(!result.Truncated);
    }

    private static async Task ReadOnlyFile()
    {
        using var fixture = new Fixture();
        var path = fixture.File("readonly.tmp", "protected");
        System.IO.File.SetAttributes(path, System.IO.File.GetAttributes(path) | FileAttributes.ReadOnly);
        try
        {
            var result = await new CleanupScanner().ScanAsync([fixture.Target()]);
            Equal(0, result.Candidates.Count);
            Assert(result.Issues.Any(issue => issue.Kind == ScanIssueKind.Protected));
        }
        finally
        {
            System.IO.File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    private static async Task MissingRoot()
    {
        using var fixture = new Fixture();
        var result = await new CleanupScanner().ScanAsync([fixture.Target() with { RootPath = Path.Combine(fixture.Root, "missing") }]);
        Equal(0, result.Candidates.Count);
        Assert(result.Issues.Any(issue => issue.Kind == ScanIssueKind.Missing));
    }

    private static async Task FileLimit()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < 8; i++) fixture.File($"{i}.tmp", "x", daysOld: 1);
        ScanProgress? last = null;
        var result = await new CleanupScanner(new ScanOptions { MaxFiles = 3 }).ScanAsync(
            [fixture.Target()], new InlineProgress(value => last = value));
        Assert(result.Truncated);
        Equal(3, last!.VisitedFiles);
        Equal(0, result.Candidates.Count);
    }

    private static async Task CandidateLimit()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < 8; i++) fixture.File($"{i}.tmp", "x");
        var result = await new CleanupScanner(new ScanOptions { MaxCandidates = 3 }).ScanAsync([fixture.Target()]);
        Assert(result.Truncated);
        Equal(3, result.Candidates.Count);
        Equal(3L, result.TotalBytes);
        Assert(result.Issues.Any(issue => issue.Kind == ScanIssueKind.LimitReached));
    }

    private static async Task DepthLimit()
    {
        using var fixture = new Fixture();
        fixture.File(Path.Combine("child", "more", "deep.tmp"), "x");
        var result = await new CleanupScanner(new ScanOptions { MaxDepth = 1 }).ScanAsync([fixture.Target()]);
        Assert(result.Truncated);
        Equal(0, result.Candidates.Count);
    }

    private static async Task DirectoryLimit()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < 8; i++) Directory.CreateDirectory(Path.Combine(fixture.Root, $"dir{i}"));
        var result = await new CleanupScanner(new ScanOptions { MaxDirectories = 2 }).ScanAsync([fixture.Target()]);
        Assert(result.Truncated);
        Equal(0, result.Candidates.Count);
    }

    private static async Task TimeLimit()
    {
        using var fixture = new Fixture();
        var result = await new CleanupScanner(new ScanOptions { MaxDuration = TimeSpan.FromTicks(1) }).ScanAsync([fixture.Target()]);
        Assert(result.Truncated);
        Assert(result.Issues.Any(issue => issue.Kind == ScanIssueKind.LimitReached));
    }

    private static async Task IssueLimit()
    {
        using var fixture = new Fixture();
        var targets = Enumerable.Range(0, 20).Select(i => fixture.Target() with
        {
            Id = $"missing{i}", RootPath = Path.Combine(fixture.Root, $"missing{i}")
        });
        var result = await new CleanupScanner(new ScanOptions { MaxIssues = 3 }).ScanAsync(targets);
        Equal(3, result.Issues.Count);
    }

    private static async Task PreCancelled()
    {
        using var fixture = new Fixture();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => new CleanupScanner().ScanAsync(
            [fixture.Target()], cancellationToken: cancellation.Token));
    }

    private static async Task MidScanCancellation()
    {
        using var fixture = new Fixture();
        for (var i = 0; i < 10; i++) fixture.File($"{i}.tmp", "x");
        using var cancellation = new CancellationTokenSource();
        var progress = new InlineProgress(value =>
        {
            if (value.CandidateFiles > 0) cancellation.Cancel();
        });
        var scanner = new CleanupScanner(new ScanOptions { ProgressInterval = TimeSpan.Zero });
        await ThrowsAsync<OperationCanceledException>(() => scanner.ScanAsync([fixture.Target()], progress, cancellation.Token));
        Equal(10, Directory.EnumerateFiles(fixture.Root).Count());
    }

    private static void InvalidOptions()
    {
        Throws<ArgumentOutOfRangeException>(() => new CleanupScanner(new ScanOptions { MaxFiles = 0 }));
        Throws<ArgumentOutOfRangeException>(() => new CleanupScanner(new ScanOptions { MaxDuration = TimeSpan.Zero }));
        Throws<ArgumentOutOfRangeException>(() => new CleanupScanner(new ScanOptions { ProgressInterval = TimeSpan.FromSeconds(-1) }));
    }

    private static async Task EmptyCatalog()
    {
        var result = await new CleanupScanner().ScanAsync([]);
        Equal(0, result.Candidates.Count);
        Equal(0, result.Issues.Count);
        Assert(!result.Truncated);
    }

    private static void CreateDirectoryLink(string link, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(link, target);
            return;
        }
        // Junction creation does not require Developer Mode or symlink privileges.
        using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        }) ?? throw new InvalidOperationException("Could not create test junction.");
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        if (!process.WaitForExit(10_000) || process.ExitCode != 0)
            throw new InvalidOperationException($"Could not create test junction: {output} {error}");
    }

    private sealed class InlineProgress(Action<ScanProgress> report) : IProgress<ScanProgress>
    {
        public void Report(ScanProgress value) => report(value);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly List<string> directoryLinks = [];
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "Win11Cleaner.Tests", Guid.NewGuid().ToString("N"));

        public Fixture() => Directory.CreateDirectory(Root);

        public CleanupTarget Target() => new("fixture", "Testdateien", "Isolierte Testdaten", Root, TimeSpan.FromDays(7));

        public string Link(string name, string target)
        {
            var path = Path.Combine(Root, name);
            CreateDirectoryLink(path, target);
            directoryLinks.Add(path);
            return path;
        }

        public string File(string relativePath, string contents, int daysOld = 10)
        {
            var path = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            System.IO.File.WriteAllText(path, contents);
            System.IO.File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddDays(-daysOld));
            return path;
        }

        public void Dispose()
        {
            // Unlink junctions themselves before recursive teardown, including dangling links
            // whose target fixture has already been disposed. Never enumerate through them.
            foreach (var link in directoryLinks.AsEnumerable().Reverse())
            {
                if (OperatingSystem.IsWindows())
                {
                    if (!RemoveDirectoryW(link))
                        throw new Win32Exception(Marshal.GetLastWin32Error(), $"Could not remove fixture junction {link}.");
                }
                else
                {
                    System.IO.File.Delete(link);
                }
            }
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RemoveDirectoryW(string path);
    }
}
