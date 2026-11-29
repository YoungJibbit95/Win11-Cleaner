using System.ComponentModel;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using Win11Cleaner.Tests;
using Win11Cleaner.Windows.Cleanup;
using Win11Cleaner.Windows.Startup;
using static Win11Cleaner.Tests.TestSuite;

namespace Win11Cleaner.Windows.Tests;

public static class StartupTests
{
    public static void Register(TestSuite suite)
    {
        suite.Add("startup supported user registration disables with backup and restores exactly", RoundTrip);
        suite.Add("startup stale selection cannot delete a changed registration", StaleSelection);
        suite.Add("startup restore does not overwrite an existing different registration", RestoreConflict);
        suite.Add("startup corrupt backup blocks mutation and remains unchanged", CorruptBackup);
        suite.Add("startup unknown and machine entries cannot be changed even through forged UI flags", ReadOnlyEntries);
        suite.Add("startup expanded strings, wrappers, extra arguments and unexpected paths are read-only", StrictCommands);
        suite.Add("startup missing executable makes registration read-only", MissingExecutable);
        suite.Add("startup interrupted backup reconciles an original that is still present", OriginalStillPresent);
        suite.Add("startup rejects another user's recovery state", WrongOwner);
        suite.Add("startup transaction rolls back a provisional deletion on exception", TransactionRollback);
        suite.Add("startup transaction preparation remains private and leaves no registration", TransactionMarkerIsolation);
        suite.Add("startup transaction cannot overwrite a successful concurrent external insertion", ConcurrentInsertion);
        suite.Add("startup transaction cannot delete a successful concurrent external replacement", ConcurrentReplacement);
        suite.Add("startup cancellation before mutation leaves registration and disk intact", Cancellation);
        suite.Add("startup inventory exposes its enumeration limit", EnumerationLimit);
    }

    private static async Task RoundTrip()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        var entry = (await fixture.Service.GetEntriesAsync()).Single(item => item.Id == "user:Steam");
        Assert(entry.CanDisable && entry.IsEnabled && !entry.CanRestore);
        var disabled = await fixture.Service.DisableAsync(entry);
        Assert(disabled.Succeeded && disabled.Changed, disabled.Message);
        Equal<object?>(null, fixture.Read("Steam"));
        Assert(File.Exists(fixture.BackupFile));
        var backup = (await fixture.Service.GetEntriesAsync()).Single(item => item.BackupId is not null);
        Assert(!backup.IsEnabled && backup.CanRestore && !backup.CanDisable);
        var restored = await fixture.Service.RestoreAsync(backup);
        Assert(restored.Succeeded && restored.Changed, restored.Message);
        Equal(fixture.Command, fixture.Read("Steam"));
        var again = (await fixture.Service.GetEntriesAsync()).Single(item => item.Id == "user:Steam");
        Assert(again.CanDisable && again.BackupId is null);
    }

    private static async Task StaleSelection()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        var entry = (await fixture.Service.GetEntriesAsync()).Single();
        var newer = $"\"{fixture.SteamExe}\"";
        fixture.Set("Steam", newer);
        var result = await fixture.Service.DisableAsync(entry);
        Assert(!result.Changed && !result.Succeeded);
        Equal(newer, fixture.Read("Steam"));
    }

    private static async Task RestoreConflict()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        Assert((await fixture.Service.DisableAsync((await fixture.Service.GetEntriesAsync()).Single())).Succeeded);
        var backup = (await fixture.Service.GetEntriesAsync()).Single();
        var newer = $"\"{fixture.SteamExe}\"";
        fixture.Set("Steam", newer);
        var result = await fixture.Service.RestoreAsync(backup);
        Assert(!result.Changed && !result.Succeeded);
        Equal(newer, fixture.Read("Steam"));
        var current = (await fixture.Service.GetEntriesAsync()).Single();
        Assert(current.IsEnabled && !current.CanRestore && !current.CanDisable && current.BackupId is not null);
    }

    private static async Task CorruptBackup()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        var entry = (await fixture.Service.GetEntriesAsync()).Single();
        Directory.CreateDirectory(fixture.StateDirectory);
        const string malformed = "{ interrupted backup";
        await File.WriteAllTextAsync(fixture.BackupFile, malformed);
        await ThrowsAsync<InvalidDataException>(() => fixture.Service.DisableAsync(entry));
        Equal(fixture.Command, fixture.Read("Steam"));
        Equal(malformed, await File.ReadAllTextAsync(fixture.BackupFile));
    }

    private static async Task ReadOnlyEntries()
    {
        using var fixture = new Fixture();
        fixture.Set("Windows Defender", fixture.Command);
        var unknown = (await fixture.Service.GetEntriesAsync()).Single();
        Assert(!unknown.CanDisable);
        var rejected = await fixture.Service.DisableAsync(unknown with { CanDisable = true });
        Assert(!rejected.Changed && !rejected.Succeeded);
        Equal(fixture.Command, fixture.Read("Windows Defender"));
        fixture.Set("Steam", fixture.Command);
        var known = (await fixture.Service.GetEntriesAsync()).Single(item => item.Id == "user:Steam");
        var machine = await fixture.Service.DisableAsync(known with { Id = "machine64:Steam" });
        Assert(!machine.Changed && !machine.Succeeded);
        Equal(fixture.Command, fixture.Read("Steam"));
        Assert(!File.Exists(fixture.BackupFile));
    }

    private static async Task StrictCommands()
    {
        using var fixture = new Fixture();
        var invalid = new[]
        {
            $"\"{fixture.SteamExe}\" -silent & calc.exe",
            $"\"{fixture.SteamExe}\" -silent -applaunch 123",
            $"cmd.exe /c \"{fixture.SteamExe}\" -silent",
            $"\"{Path.Combine(fixture.Root, "another.exe")}\" -silent",
            "%LOCALAPPDATA%\\Steam\\steam.exe -silent"
        };
        foreach (var command in invalid)
        {
            fixture.Set("Steam", command);
            Assert(!(await fixture.Service.GetEntriesAsync()).Single().CanDisable, command);
        }
        fixture.Set("Steam", fixture.Command, RegistryValueKind.ExpandString);
        Assert(!(await fixture.Service.GetEntriesAsync()).Single().CanDisable);
    }

    private static async Task MissingExecutable()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        File.Delete(fixture.SteamExe);
        Assert(!(await fixture.Service.GetEntriesAsync()).Single().CanDisable);
    }

    private static async Task OriginalStillPresent()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        Assert((await fixture.Service.DisableAsync((await fixture.Service.GetEntriesAsync()).Single())).Succeeded);
        // This is also the persistent state after interruption between backup and mutation.
        fixture.Set("Steam", fixture.Command);
        var service = fixture.CreateService();
        var entry = (await service.GetEntriesAsync()).Single();
        Assert(entry.IsEnabled && entry.CanRestore && entry.BackupId is not null);
        var result = await service.RestoreAsync(entry);
        Assert(result.Succeeded && !result.Changed);
        Equal(fixture.Command, fixture.Read("Steam"));
        Assert((await service.GetEntriesAsync()).Single().BackupId is null);
    }

    private static async Task WrongOwner()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        Assert((await fixture.Service.DisableAsync((await fixture.Service.GetEntriesAsync()).Single())).Succeeded);
        var backup = (await fixture.Service.GetEntriesAsync()).Single();
        var document = JsonNode.Parse(await File.ReadAllTextAsync(fixture.BackupFile))!;
        document["data"]!["backups"]![0]!["ownerSid"] = "S-1-5-0";
        await File.WriteAllTextAsync(fixture.BackupFile, document.ToJsonString());
        await ThrowsAsync<InvalidDataException>(() => fixture.Service.GetEntriesAsync());
        var result = await fixture.Service.RestoreAsync(backup);
        Assert(!result.Changed && !result.Succeeded);
        Equal<object?>(null, fixture.Read("Steam"));
    }

    private static void TransactionRollback()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        Throws<InvalidOperationException>(() => StartupRegistry.Transact(fixture.KeyPath, key =>
        {
            key.DeleteValue("Steam");
            throw new InvalidOperationException("Injected failure before commit.");
        }, CancellationToken.None));
        Equal(fixture.Command, fixture.Read("Steam"));
        Equal("Steam", fixture.ValueNames().Single());
    }

    private static void TransactionMarkerIsolation()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        var newer = $"\"{fixture.SteamExe}\"";
        Assert(StartupRegistry.Transact(fixture.KeyPath, key =>
        {
            var privateName = key.GetValueNames().Single(name => name != "Steam");
            Equal(RegistryValueKind.Binary, key.GetValueKind(privateName));
            Equal(0, ((byte[])key.GetValue(privateName)!).Length);
            Equal("Steam", fixture.ValueNames().Single());
            Equal<object?>(null, fixture.Read(privateName));
            key.SetValue("Steam", newer, RegistryValueKind.String);
            return true;
        }, CancellationToken.None));
        Equal(newer, fixture.Read("Steam"));
        Equal("Steam", fixture.ValueNames().Single());

        Assert(!StartupRegistry.Transact(fixture.KeyPath, key =>
        {
            key.DeleteValue("Steam");
            return false;
        }, CancellationToken.None));
        Equal(newer, fixture.Read("Steam"));
        Equal("Steam", fixture.ValueNames().Single());
    }

    private static async Task ConcurrentInsertion()
    {
        using var fixture = new Fixture();
        const string external = "A successful external writer owns this value.";
        var inserted = false;
        var attempted = false;
        try
        {
            await Task.Run(() => StartupRegistry.Transact(fixture.KeyPath, key =>
            {
                Assert(StartupRegistry.Read(key, "Steam") is null);
                attempted = true;
                try { fixture.Set("Steam", external); inserted = true; }
                catch (IOException) { return false; }
                // TxR must abort instead of overwriting the successful non-transacted insert.
                key.SetValue("Steam", fixture.Command, RegistryValueKind.String);
                return true;
            }, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception error) when (error is IOException or Win32Exception) { }
        Assert(attempted, "The transaction must reach the guarded read before the concurrent writer is tested.");
        if (inserted) Equal(external, fixture.Read("Steam"));
        else Equal<object?>(null, fixture.Read("Steam"));
        Assert(fixture.ValueNames().All(name => name == "Steam"));
    }

    private static async Task ConcurrentReplacement()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        const string external = "A successful external replacement must not be deleted.";
        var replaced = false;
        var attempted = false;
        try
        {
            await Task.Run(() => StartupRegistry.Transact(fixture.KeyPath, key =>
            {
                Equal(fixture.Command, StartupRegistry.Read(key, "Steam")!.Command);
                attempted = true;
                try { fixture.Set("Steam", external); replaced = true; }
                catch (IOException) { return false; }
                key.DeleteValue("Steam", throwOnMissingValue: true);
                return true;
            }, CancellationToken.None)).WaitAsync(TimeSpan.FromSeconds(15));
        }
        catch (Exception error) when (error is IOException or Win32Exception) { }
        Assert(attempted, "The transaction must reach the guarded read before the concurrent writer is tested.");
        Equal(replaced ? external : fixture.Command, fixture.Read("Steam"));
        Equal("Steam", fixture.ValueNames().Single());
    }

    private static async Task Cancellation()
    {
        using var fixture = new Fixture();
        fixture.Set("Steam", fixture.Command);
        var entry = (await fixture.Service.GetEntriesAsync()).Single();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await ThrowsAsync<OperationCanceledException>(() => fixture.Service.DisableAsync(entry, cancellation.Token));
        Equal(fixture.Command, fixture.Read("Steam"));
        Assert(!File.Exists(fixture.BackupFile));
    }

    private static async Task EnumerationLimit()
    {
        using var fixture = new Fixture();
        for (var index = 0; index < 515; index++) fixture.Set($"Unknown {index:D3}", "unrecognized.exe");
        var entries = await fixture.Service.GetEntriesAsync();
        Equal(513, entries.Count);
        Assert(entries.Any(entry => entry.IsNotice && entry.Id.StartsWith("notice:", StringComparison.Ordinal)));
        Assert(entries.All(entry => !entry.CanDisable && !entry.CanRestore));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly string parentKey = @"Software\Win11Cleaner.Tests\" + Guid.NewGuid().ToString("N");
        public string KeyPath => parentKey + @"\Run";
        public string Root { get; }
        public string StateDirectory => Path.Combine(Root, "State");
        public string BackupFile => Path.Combine(StateDirectory, "startup-backups.json");
        public string SteamExe => Path.Combine(Root, "Steam", "steam.exe");
        public string Command => $"\"{SteamExe}\" -silent";
        public StartupService Service { get; }

        public Fixture()
        {
            var path = Path.Combine(Path.GetTempPath(), "Win11Cleaner.Startup.Tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            using var handle = NativeFileApi.CreateFileW(FrozenDirectoryChain.ToNativePath(path),
                NativeFileApi.FileReadAttributes, 7, 0, NativeFileApi.OpenExisting,
                NativeFileApi.BackupSemantics | NativeFileApi.OpenReparsePoint, 0);
            if (handle.IsInvalid || !FrozenDirectoryChain.TryGetFinalPath(handle, out var canonical))
                throw new IOException("Cannot canonicalize startup fixture.");
            Root = canonical;
            Directory.CreateDirectory(Path.GetDirectoryName(SteamExe)!);
            File.WriteAllText(SteamExe, "This is an inert test file; never execute it.");
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = registry.CreateSubKey(KeyPath);
            Service = CreateService();
        }

        public StartupService CreateService() => new(StateDirectory, KeyPath,
            new StartupPolicy([new SupportedStartupApp("Steam", ["Steam"], [SteamExe], [[], ["-silent"]])]));

        public void Set(string name, string command, RegistryValueKind kind = RegistryValueKind.String)
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = registry.OpenSubKey(KeyPath, writable: true)!;
            key.SetValue(name, command, kind);
        }

        public object? Read(string name)
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = registry.OpenSubKey(KeyPath, writable: false)!;
            return key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        }

        public string[] ValueNames()
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            using var key = registry.OpenSubKey(KeyPath, writable: false)!;
            return key.GetValueNames();
        }

        public void Dispose()
        {
            using var registry = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            registry.DeleteSubKeyTree(parentKey, throwOnMissingSubKey: false);
            Directory.Delete(Root, recursive: true);
        }
    }
}
