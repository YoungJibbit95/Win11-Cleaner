using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Win11Cleaner.Core.Persistence;
using static Win11Cleaner.Tests.TestSuite;

namespace Win11Cleaner.Tests;

public static class AtomicLocalStoreTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("recovery store returns a validated empty state without creating a directory", EmptyState);
        suite.Add("recovery store round-trips validated snapshots", RoundTrip);
        suite.Add("recovery store preserves malformed data before attempted save", Corruption);
        suite.Add("recovery store rejects unsupported, duplicate, unknown and null schema fields", StrictSchema);
        suite.Add("recovery store enforces the 128 KiB limit before writes", SizeLimit);
        suite.Add("recovery store validates loaded payloads, not just saved payloads", InvalidPayload);
        suite.Add("recovery store rejects path-derived and reserved filenames", FileNames);
        suite.Add("recovery store cancellation leaves existing recovery data intact", Cancellation);
    }

    private sealed record State(int Revision, IReadOnlyList<string> Values);

    private static State Validate(State value)
    {
        if (value.Revision < 0 || value.Values is null || value.Values.Count > 32
            || value.Values.Any(text => text is null || text.Length > 100_000))
            throw new InvalidDataException("Invalid test recovery state.");
        return value with { Values = Array.AsReadOnly(value.Values.ToArray()) };
    }

    private static async Task EmptyState()
    {
        using var fixture = new Fixture();
        var path = Path.Combine(fixture.Root, "missing");
        var store = new AtomicLocalStore<State>(path, "state.json", () => new State(0, []), Validate);
        Equal(0, (await store.LoadAsync()).Revision);
        Assert(!Directory.Exists(path));
    }

    private static async Task RoundTrip()
    {
        using var fixture = new Fixture();
        var values = new List<string> { "PID 123", "Benutzer bestätigt" };
        await fixture.Store.SaveAsync(new State(1, values));
        values.Clear();
        var loaded = await fixture.Store.LoadAsync();
        Equal(1, loaded.Revision);
        Equal(2, loaded.Values.Count);
        await fixture.Store.SaveAsync(loaded with { Revision = 2 });
        Equal(2, (await fixture.Store.LoadAsync()).Revision);
        Equal(1, Directory.GetFiles(fixture.Root).Length);
    }

    private static async Task Corruption()
    {
        using var fixture = new Fixture();
        const string broken = "{ interrupted data";
        await File.WriteAllTextAsync(fixture.FilePath, broken);
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.SaveAsync(new State(1, [])));
        Equal(broken, await File.ReadAllTextAsync(fixture.FilePath));
    }

    private static async Task StrictSchema()
    {
        using var fixture = new Fixture();
        string[] invalid =
        [
            "{\"schemaVersion\":2,\"data\":{\"revision\":0,\"values\":[]}}",
            "{\"schemaVersion\":1,\"data\":null}",
            "{\"schemaVersion\":1,\"data\":{\"revision\":0,\"revision\":1,\"values\":[]}}",
            "{\"schemaVersion\":1,\"data\":{\"revision\":0,\"values\":[],\"unknown\":true}}",
            "{\"data\":{\"revision\":0,\"values\":[]}}"
        ];
        foreach (var json in invalid)
        {
            await File.WriteAllTextAsync(fixture.FilePath, json);
            await ThrowsAsync<InvalidDataException>(() => fixture.Store.LoadAsync());
            await ThrowsAsync<InvalidDataException>(() => fixture.Store.SaveAsync(new State(0, [])));
            Equal(json, await File.ReadAllTextAsync(fixture.FilePath));
        }
    }

    private static async Task SizeLimit()
    {
        using var fixture = new Fixture();
        await fixture.Store.SaveAsync(new State(1, []));
        var original = await File.ReadAllTextAsync(fixture.FilePath);
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.SaveAsync(new State(2, [new string('界', 100_000)])));
        Equal(original, await File.ReadAllTextAsync(fixture.FilePath));
        await File.WriteAllBytesAsync(fixture.FilePath, new byte[AtomicLocalStore<State>.MaximumFileBytes + 1]);
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.LoadAsync());
    }

    private static async Task InvalidPayload()
    {
        using var fixture = new Fixture();
        const string invalid = "{\"schemaVersion\":1,\"data\":{\"revision\":-1,\"values\":[]}}";
        await File.WriteAllTextAsync(fixture.FilePath, invalid);
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.LoadAsync());
        await ThrowsAsync<InvalidDataException>(() => fixture.Store.SaveAsync(new State(1, [])));
        Equal(invalid, await File.ReadAllTextAsync(fixture.FilePath));
    }

    private static void FileNames()
    {
        using var fixture = new Fixture();
        foreach (var name in new[] { "../state.json", @"C:\state.json", "state.json:stream", "history.json", ".hidden.json", "state.txt" })
            Throws<ArgumentException>(() => new AtomicLocalStore<State>(fixture.Root, name, () => new State(0, []), Validate));
    }

    private static async Task Cancellation()
    {
        using var fixture = new Fixture();
        await fixture.Store.SaveAsync(new State(1, []));
        using var source = new CancellationTokenSource();
        source.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => fixture.Store.SaveAsync(new State(2, []), source.Token));
        Equal(1, (await fixture.Store.LoadAsync()).Revision);
    }

    private sealed class Fixture : IDisposable
    {
        public string Root { get; }
        public string FilePath => Path.Combine(Root, "state.json");
        public AtomicLocalStore<State> Store { get; }
        public Fixture()
        {
            var path = Path.Combine(Path.GetTempPath(), "Win11Cleaner.State.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            Root = path;
            if (OperatingSystem.IsWindows())
            {
                using var handle = CreateFileW(@"\\?\" + path, 0x80, 7, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                var buffer = new StringBuilder(32768);
                var length = handle.IsInvalid ? 0 : GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0 || length >= buffer.Capacity) throw new IOException("Cannot canonicalize test state directory.");
                Root = buffer.ToString()[4..];
            }
            Store = new AtomicLocalStore<State>(Root, "state.json", () => new State(0, []), Validate);
        }
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);
}
