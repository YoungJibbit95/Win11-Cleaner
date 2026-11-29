using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using Win11Cleaner.Core.History;
using static Win11Cleaner.Tests.TestSuite;

namespace Win11Cleaner.Tests;

public static class HistoryTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("history missing directory loads empty without creating files", MissingDirectory);
        suite.Add("history round-trips Unicode details and exports schema version 1", RoundTrip);
        suite.Add("history accepts the maximum Windows basename length", LongBasename);
        suite.Add("history upsert completes an existing action without duplicating it", Upsert);
        suite.Add("history retains at most 200 recent entries", Retention);
        suite.Add("history retains an upserted old action despite clock skew", OldActionRetention);
        suite.Add("history prunes old entries to fit the byte budget", ByteBudget);
        suite.Add("history rejects malformed JSON and preserves original bytes", CorruptPreserved);
        suite.Add("history rejects unsupported schema without overwriting", WrongSchema);
        suite.Add("history rejects missing, unknown, duplicate and null JSON fields", StrictSchema);
        suite.Add("history rejects an oversized existing file without overwriting", OversizedFile);
        suite.Add("history validates entry counts, strings and basenames before writing", InvalidEntry);
        suite.Add("history rejects ambiguous directories", InvalidDirectories);
        suite.Add("history refuses a directory junction or symlink as its storage root", RootLink);
        suite.Add("history refuses a reparse ancestor before creating child directories", AncestorLink);
        suite.Add("history refuses linked history files and preserves the other target", LinkedFile);
        suite.Add("history refuses a directory at the fixed history filename", DirectoryAtFile);
        suite.Add("history pre-cancellation creates no files", PreCancelled);
        suite.Add("history cancellation preserves a complete journal and removes its temporary file", CancellationAtomicity);
        suite.Add("history serializes concurrent callers without losing entries", ConcurrentUpserts);
        suite.Add("history export rejects duplicate ids", DuplicateIds);
        suite.Add("history relative operations reject path components", RelativeNamesOnly);
        if (OperatingSystem.IsWindows())
        {
            suite.Add("history failed native replacement preserves the journal and removes the temp file", FailedReplacement);
            suite.Add("history held directory cannot be renamed and supports relative atomic writes", HeldDirectory);
            suite.Add("history detects in-place junction mutation before accessing another journal", MetadataReparse);
        }
    }

    private static HistoryEntry Entry(int index = 0) => new(
        Guid.NewGuid(), DateTimeOffset.UtcNow.AddMinutes(index), null,
        "cleanup", $"Bereinigung {index}", "started", 0, 0, 0, 0, []);

    private static async Task MissingDirectory()
    {
        using var fixture = new Fixture();
        var child = Path.Combine(fixture.Root, "not-created");
        Equal(0, (await new ActionHistoryStore(child).LoadAsync()).Count);
        Assert(!Directory.Exists(child));
    }

    private static async Task RoundTrip()
    {
        using var fixture = new Fixture();
        var entry = Entry() with
        {
            Summary = "Alte Dateien überprüft – keine Schätzung",
            Status = "completed",
            CompletedAt = DateTimeOffset.UtcNow,
            Bytes = 1234,
            Changed = 1,
            Details = [new HistoryDetail("älter.tmp", "deleted", "Bestätigt gelöscht.", 1234)]
        };
        await fixture.Store.UpsertAsync(entry);
        var loaded = await fixture.Store.LoadAsync();
        Equal(1, loaded.Count);
        Equal(entry.Id, loaded[0].Id);
        Equal(entry.StartedAt, loaded[0].StartedAt);
        Equal(entry.CompletedAt, loaded[0].CompletedAt);
        Equal(entry.Summary, loaded[0].Summary);
        Equal(entry.Details[0], loaded[0].Details[0]);
        var export = ActionHistoryStore.ToJson(loaded);
        using var document = JsonDocument.Parse(export);
        Equal(1, document.RootElement.GetProperty("schemaVersion").GetInt32());
        Equal(1, document.RootElement.GetProperty("entries").GetArrayLength());
        Equal(1, Directory.GetFiles(fixture.Root).Length);
        Equal("history.json", Path.GetFileName(Directory.GetFiles(fixture.Root)[0]));
    }

    private static async Task Upsert()
    {
        using var fixture = new Fixture();
        var started = Entry();
        await fixture.Store.UpsertAsync(started);
        var completed = started with { CompletedAt = DateTimeOffset.UtcNow, Status = "completed", Bytes = 42, Changed = 2 };
        await fixture.Store.UpsertAsync(completed);
        var loaded = await fixture.Store.LoadAsync();
        Equal(1, loaded.Count);
        Equal(started.Id, loaded[0].Id);
        Equal("completed", loaded[0].Status);
        Equal(42L, loaded[0].Bytes);
    }

    private static async Task LongBasename()
    {
        using var fixture = new Fixture();
        var name = new string('a', 251) + ".tmp";
        await fixture.Store.UpsertAsync(Entry() with { Details = [new HistoryDetail(name, "deleted", "Bestätigt gelöscht.")] });
        Equal(name, (await fixture.Store.LoadAsync())[0].Details[0].Name);
    }

    private static async Task Retention()
    {
        using var fixture = new Fixture();
        var seed = Enumerable.Range(0, 200).Select(Entry).ToArray();
        await File.WriteAllTextAsync(fixture.HistoryFile, ActionHistoryStore.ToJson(seed));
        var newest = Entry(201);
        await fixture.Store.UpsertAsync(newest);
        var loaded = await fixture.Store.LoadAsync();
        Equal(200, loaded.Count);
        Assert(loaded.Any(entry => entry.Id == newest.Id));
        Assert(loaded.All(entry => entry.Id != seed[0].Id));
        Assert(loaded.Zip(loaded.Skip(1)).All(pair => pair.First.StartedAt >= pair.Second.StartedAt));
    }

    private static async Task OldActionRetention()
    {
        using var fixture = new Fixture();
        var seed = Enumerable.Range(0, 200).Select(Entry).ToArray();
        await File.WriteAllTextAsync(fixture.HistoryFile, ActionHistoryStore.ToJson(seed));
        var requested = Entry(-10000);
        await fixture.Store.UpsertAsync(requested);
        var loaded = await fixture.Store.LoadAsync();
        Equal(200, loaded.Count);
        Assert(loaded.Any(entry => entry.Id == requested.Id), "Successful Upsert must persist the requested action.");
    }

    private static async Task ByteBudget()
    {
        using var fixture = new Fixture();
        var details = Enumerable.Range(0, 100).Select(index =>
            new HistoryDetail($"{index}.tmp", "skipped", new string('界', 512))).ToArray();
        var ids = new List<Guid>();
        for (var index = 0; index < 7; index++)
        {
            var entry = Entry(index) with { Details = details };
            ids.Add(entry.Id);
            await fixture.Store.UpsertAsync(entry);
        }
        Assert(new FileInfo(fixture.HistoryFile).Length <= ActionHistoryStore.MaximumFileBytes);
        var loaded = await fixture.Store.LoadAsync();
        Assert(loaded.Count > 0 && loaded.Count < 7);
        Assert(loaded.Any(entry => entry.Id == ids[^1]));
    }

    private static async Task CorruptPreserved()
    {
        using var fixture = new Fixture();
        var original = Encoding.UTF8.GetBytes("{broken: [");
        await File.WriteAllBytesAsync(fixture.HistoryFile, original);
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.LoadAsync());
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.UpsertAsync(Entry()));
        var preserved = await File.ReadAllBytesAsync(fixture.HistoryFile);
        Assert(original.SequenceEqual(preserved));
        Equal(1, Directory.GetFiles(fixture.Root).Length);
    }

    private static async Task WrongSchema()
    {
        using var fixture = new Fixture();
        const string original = "{\"schemaVersion\":2,\"entries\":[]}";
        await File.WriteAllTextAsync(fixture.HistoryFile, original);
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.UpsertAsync(Entry()));
        Equal(original, await File.ReadAllTextAsync(fixture.HistoryFile));
    }

    private static async Task StrictSchema()
    {
        using var fixture = new Fixture();
        string[] invalid =
        [
            "{\"entries\":[]}",
            "{\"schemaVersion\":1,\"entries\":[],\"unknown\":true}",
            "{\"schemaVersion\":1,\"schemaVersion\":1,\"entries\":[]}",
            "{\"schemaVersion\":1,\"entries\":null}",
            "{\"schemaVersion\":1,\"entries\":[null]}",
            "{\"schemaVersion\":1,\"entries\":[{}]}",
            "null"
        ];
        foreach (var content in invalid)
        {
            await File.WriteAllTextAsync(fixture.HistoryFile, content);
            await ThrowsAsync<InvalidDataException>(() => fixture.Store.LoadAsync());
            Equal(content, await File.ReadAllTextAsync(fixture.HistoryFile));
        }
    }

    private static async Task OversizedFile()
    {
        using var fixture = new Fixture();
        await File.WriteAllBytesAsync(fixture.HistoryFile, new byte[ActionHistoryStore.MaximumFileBytes + 1]);
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.LoadAsync());
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.UpsertAsync(Entry()));
        Equal((long)ActionHistoryStore.MaximumFileBytes + 1, new FileInfo(fixture.HistoryFile).Length);
    }

    private static async Task InvalidEntry()
    {
        using var fixture = new Fixture();
        var child = Path.Combine(fixture.Root, "not-created");
        var store = new ActionHistoryStore(child);
        var invalid = new[]
        {
            Entry() with { Id = Guid.Empty },
            Entry() with { Bytes = -1 },
            Entry() with { Failed = -1 },
            Entry() with { Summary = new string('x', 513) },
            Entry() with { Kind = new string('x', 49) },
            Entry() with { Status = "" },
            Entry() with { Details = [new HistoryDetail(new string('x', 256), "skipped", "")] },
            Entry() with { Details = [new HistoryDetail(@"C:\Users\person\private.tmp", "skipped", "")] },
            Entry() with { Details = [new HistoryDetail("../private.tmp", "skipped", "")] },
            Entry() with { Details = [new HistoryDetail("normal.tmp", "skipped", new string('x', 513))] },
            Entry() with { Details = Enumerable.Range(0, 101).Select(index => new HistoryDetail($"{index}.tmp", "skipped", "")).ToArray() }
        };
        foreach (var entry in invalid)
            await ThrowsAsync<InvalidDataException>(() => store.UpsertAsync(entry));
        Assert(!Directory.Exists(child), "Invalid entries must be rejected before writes.");
    }

    private static void InvalidDirectories()
    {
        Throws<ArgumentException>(() => new ActionHistoryStore("relative"));
        Throws<ArgumentException>(() => new ActionHistoryStore(Path.GetPathRoot(Path.GetTempPath())!));
        Throws<ArgumentException>(() => new ActionHistoryStore(@"\\server\share\history"));
        using var fixture = new Fixture();
        Throws<ArgumentException>(() => new ActionHistoryStore(Path.Combine(fixture.Root, "..", "history")));
    }

    private static async Task RootLink()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        var linked = fixture.DirectoryLink("linked", outside.Root);
        var store = new ActionHistoryStore(linked);
        await ThrowsAsync<IOException>(() => store.LoadAsync());
        await ThrowsAsync<IOException>(() => store.UpsertAsync(Entry()));
        Assert(!File.Exists(outside.HistoryFile));
    }

    private static async Task AncestorLink()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        var linked = fixture.DirectoryLink("linked", outside.Root);
        var store = new ActionHistoryStore(Path.Combine(linked, "child"));
        await ThrowsAsync<IOException>(() => store.UpsertAsync(Entry()));
        Assert(!Directory.Exists(Path.Combine(outside.Root, "child")));
    }

    private static async Task LinkedFile()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        var original = ActionHistoryStore.ToJson([Entry()]);
        await File.WriteAllTextAsync(outside.HistoryFile, original);
        if (OperatingSystem.IsWindows())
        {
            // Hard links need no elevation and ensure even non-reparse aliases are refused.
            if (!CreateHardLinkW(fixture.HistoryFile, outside.HistoryFile, IntPtr.Zero))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        else
        {
            File.CreateSymbolicLink(fixture.HistoryFile, outside.HistoryFile);
        }
        try
        {
            await ThrowsAsync<IOException>(() => fixture.Store.LoadAsync());
            await ThrowsAsync<IOException>(() => fixture.Store.UpsertAsync(Entry()));
            Equal(original, await File.ReadAllTextAsync(outside.HistoryFile));
        }
        finally { File.Delete(fixture.HistoryFile); }
    }

    private static async Task DirectoryAtFile()
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(fixture.HistoryFile);
        await ThrowsAsync<IOException>(() => fixture.Store.UpsertAsync(Entry()));
        Assert(Directory.Exists(fixture.HistoryFile));
    }

    private static async Task PreCancelled()
    {
        using var fixture = new Fixture();
        var child = Path.Combine(fixture.Root, "not-created");
        var store = new ActionHistoryStore(child);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => store.LoadAsync(cancellation.Token));
        await ThrowsAsync<OperationCanceledException>(() => store.UpsertAsync(Entry(), cancellation.Token));
        Assert(!Directory.Exists(child));
    }

    private static async Task CancellationAtomicity()
    {
        using var fixture = new Fixture();
        var original = Entry();
        await fixture.Store.UpsertAsync(original);
        var next = Entry(1) with
        {
            Details = Enumerable.Range(0, 100).Select(index =>
                new HistoryDetail($"{index}.tmp", "deleted", new string('x', 512))).ToArray()
        };
        using var cancellation = new CancellationTokenSource();
        var operation = fixture.Store.UpsertAsync(next, cancellation.Token);
        cancellation.Cancel();
        try { await operation; }
        catch (OperationCanceledException) { }
        var entries = await fixture.Store.LoadAsync();
        Assert(entries.Any(entry => entry.Id == original.Id));
        Assert(entries.Count is 1 or 2, "Cancellation must leave a complete old or complete new journal.");
        Assert(Directory.GetFiles(fixture.Root).All(path => Path.GetFileName(path) == "history.json"));
    }

    private static async Task ConcurrentUpserts()
    {
        using var fixture = new Fixture();
        var entries = Enumerable.Range(0, 20).Select(Entry).ToArray();
        await Task.WhenAll(entries.Select(entry => fixture.Store.UpsertAsync(entry)));
        var loaded = await fixture.Store.LoadAsync();
        Equal(20, loaded.Count);
        Assert(entries.All(entry => loaded.Any(saved => saved.Id == entry.Id)));
        Equal(1, Directory.GetFiles(fixture.Root).Length);
    }

    private static void DuplicateIds()
    {
        var entry = Entry();
        Throws<InvalidDataException>(() => ActionHistoryStore.ToJson([entry, entry]));
    }

    private static async Task FailedReplacement()
    {
        using var fixture = new Fixture();
        await fixture.Store.UpsertAsync(Entry());
        var original = await File.ReadAllBytesAsync(fixture.HistoryFile);
        File.SetAttributes(fixture.HistoryFile, FileAttributes.ReadOnly);
        try
        {
            await ThrowsAsync<IOException>(() => fixture.Store.UpsertAsync(Entry(1)));
            var preserved = await File.ReadAllBytesAsync(fixture.HistoryFile);
            Assert(original.SequenceEqual(preserved));
            Equal(1, Directory.GetFiles(fixture.Root).Length);
        }
        finally { File.SetAttributes(fixture.HistoryFile, FileAttributes.Normal); }
    }

    private static async Task RelativeNamesOnly()
    {
        using var fixture = new Fixture();
        using var lease = HistoryFileSystem.OpenDirectory(fixture.Root, create: false);
        await ThrowsAsync<ArgumentException>(() => HistoryFileSystem.WriteAtomicAsync(
            lease, "../outside.json", [], CancellationToken.None));
        await ThrowsAsync<ArgumentException>(() => HistoryFileSystem.ReadBoundedAsync(
            lease, Path.Combine(fixture.Root, "history.json"), 1024, CancellationToken.None));
        Equal(0, Directory.GetFiles(fixture.Root).Length);
    }

    private static async Task HeldDirectory()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        const string outsideContent = "An unrelated journal must not be replaced.";
        await File.WriteAllTextAsync(outside.HistoryFile, outsideContent);
        using var lease = HistoryFileSystem.OpenDirectory(fixture.Root, create: false);
        Throws<IOException>(() => Directory.Move(fixture.Root, fixture.Root + "-moved"));
        var data = Encoding.UTF8.GetBytes(ActionHistoryStore.ToJson([Entry()]));
        var previousDirectory = Environment.CurrentDirectory;
        try
        {
            Environment.CurrentDirectory = outside.Root;
            await HistoryFileSystem.WriteAtomicAsync(lease, "history.json", data, CancellationToken.None);
            // Exercise replacement as well as the first rename, with another current directory.
            data = Encoding.UTF8.GetBytes(ActionHistoryStore.ToJson([Entry(1)]));
            await HistoryFileSystem.WriteAtomicAsync(lease, "history.json", data, CancellationToken.None);
        }
        finally { Environment.CurrentDirectory = previousDirectory; }
        var read = await HistoryFileSystem.ReadBoundedAsync(lease, "history.json", 1024 * 1024, CancellationToken.None);
        Assert(read is not null && data.SequenceEqual(read));
        Equal(outsideContent, await File.ReadAllTextAsync(outside.HistoryFile));
        Assert(!Directory.Exists(fixture.Root + "-moved"));
    }

    private static async Task MetadataReparse()
    {
        using var fixture = new Fixture();
        using var outside = new Fixture();
        var original = ActionHistoryStore.ToJson([Entry()]);
        await File.WriteAllTextAsync(outside.HistoryFile, original);
        var journalDirectory = Path.Combine(fixture.Root, "journal");
        Directory.CreateDirectory(journalDirectory);
        using var lease = HistoryFileSystem.OpenDirectory(journalDirectory, create: false);

        // Sharing restrictions do not reliably prevent attribute-only metadata mutation.
        // Exercise that case directly, rather than assuming the directory is frozen.
        SetJunction(journalDirectory, outside.Root);
        fixture.TrackDirectoryLink(journalDirectory);
        await ThrowsAsync<IOException>(() => HistoryFileSystem.ReadBoundedAsync(
            lease, "history.json", 1024 * 1024, CancellationToken.None));
        await ThrowsAsync<IOException>(() => HistoryFileSystem.WriteAtomicAsync(
            lease, "history.json", Encoding.UTF8.GetBytes("must not escape"), CancellationToken.None));
        Equal(original, await File.ReadAllTextAsync(outside.HistoryFile));
        Equal(1, Directory.GetFiles(outside.Root).Length);
    }

    private static void SetJunction(string directory, string target)
    {
        using var handle = CreateFileW(@"\\?\" + directory, 0x100, 7, IntPtr.Zero,
            3, 0x02000000 | 0x00200000, IntPtr.Zero); // FILE_WRITE_ATTRIBUTES only.
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var substitute = Encoding.Unicode.GetBytes(@"\??\" + target);
        var display = Encoding.Unicode.GetBytes(target);
        var data = new byte[16 + substitute.Length + 2 + display.Length + 2];
        BitConverter.GetBytes(0xA0000003u).CopyTo(data, 0); // IO_REPARSE_TAG_MOUNT_POINT.
        BitConverter.GetBytes(checked((ushort)(data.Length - 8))).CopyTo(data, 4);
        BitConverter.GetBytes(checked((ushort)substitute.Length)).CopyTo(data, 10);
        BitConverter.GetBytes(checked((ushort)(substitute.Length + 2))).CopyTo(data, 12);
        BitConverter.GetBytes(checked((ushort)display.Length)).CopyTo(data, 14);
        substitute.CopyTo(data, 16);
        display.CopyTo(data, 16 + substitute.Length + 2);
        if (!DeviceIoControl(handle, 0x000900A4, data, (uint)data.Length, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not establish the in-place reparse regression fixture.");
    }

    private sealed class Fixture : IDisposable
    {
        private readonly List<string> links = [];
        public string Root { get; }
        public string HistoryFile => Path.Combine(Root, "history.json");
        public ActionHistoryStore Store { get; }

        public Fixture()
        {
            var path = Path.Combine(Path.GetTempPath(), "Win11Cleaner.History.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            Root = CanonicalFixturePath(path);
            Store = new ActionHistoryStore(Root);
        }

        public void TrackDirectoryLink(string path) => links.Add(path);

        public string DirectoryLink(string name, string target)
        {
            var path = Path.Combine(Root, name);
            if (OperatingSystem.IsWindows())
            {
                using var process = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{path}\" \"{target}\"")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
                }) ?? throw new InvalidOperationException("Could not create test junction.");
                var output = process.StandardOutput.ReadToEnd();
                var error = process.StandardError.ReadToEnd();
                if (!process.WaitForExit(10_000) || process.ExitCode != 0)
                    throw new InvalidOperationException($"Could not create test junction: {output} {error}");
            }
            else Directory.CreateSymbolicLink(path, target);
            links.Add(path);
            return path;
        }

        public void Dispose()
        {
            foreach (var link in links.AsEnumerable().Reverse())
            {
                if (OperatingSystem.IsWindows())
                {
                    if (!RemoveDirectoryW(link)) throw new Win32Exception(Marshal.GetLastWin32Error());
                }
                else File.Delete(link);
            }
            if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        }
    }

    private static string CanonicalFixturePath(string path)
    {
        if (!OperatingSystem.IsWindows()) return path;
        using var handle = CreateFileW(@"\\?\" + path, 0x80, 7, IntPtr.Zero, 3,
            0x02000000 | 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
        var buffer = new StringBuilder(32768);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length == 0 || length >= buffer.Capacity || !buffer.ToString().StartsWith(@"\\?\", StringComparison.Ordinal))
            throw new IOException("Could not canonicalize test fixture path.");
        return buffer.ToString()[4..];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveDirectoryW(string path);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLinkW(string fileName, string existingFileName, IntPtr securityAttributes);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint controlCode,
        byte[] input, uint inputSize, IntPtr output, uint outputSize, out uint returnedBytes, IntPtr overlapped);
}
