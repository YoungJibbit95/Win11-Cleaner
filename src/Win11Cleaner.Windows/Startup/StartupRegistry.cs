using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Win11Cleaner.Windows.Startup;

internal static class StartupRegistry
{
    internal const string RunPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const uint QueryValue = 1;
    private const uint SetValue = 2;
    private const uint View64 = 0x100;

    internal static IReadOnlyList<RegistryStartupValue> Enumerate(RegistryHive hive, RegistryView view, string path)
    {
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using var key = root.OpenSubKey(path, writable: false);
        if (key is null) return [];
        var entries = new List<RegistryStartupValue>();
        var reachedLimit = true;
        // Enumerate bounded names instead of allocating GetValueNames() for an arbitrary key.
        for (uint index = 0; index < 512; index++)
        {
            var name = new StringBuilder(512);
            var length = (uint)name.Capacity;
            var error = RegEnumValueW(key.Handle, index, name, ref length, IntPtr.Zero, out _, IntPtr.Zero, IntPtr.Zero);
            if (error == 259) { reachedLimit = false; break; }
            if (error == 234) continue; // Oversized names are outside the supported catalog.
            if (error != 0) throw new IOException("Die Autostarteinträge konnten nicht gelesen werden.", new Win32Exception(error));
            var value = Read(key, name.ToString());
            if (value is not null) entries.Add(value);
        }
        if (reachedLimit)
        {
            var probe = new StringBuilder(512);
            var length = (uint)probe.Capacity;
            var error = RegEnumValueW(key.Handle, 512, probe, ref length, IntPtr.Zero, out _, IntPtr.Zero, IntPtr.Zero);
            if (error != 259)
                entries.Add(new RegistryStartupValue("Anzeige begrenzt", RegistryValueKind.Unknown, null,
                    "Pro Registrierungspfad werden höchstens 512 Einträge angezeigt. Weitere Einträge sind über Windows erreichbar.", true));
        }
        return entries.AsReadOnly();
    }

    internal static RegistryStartupValue? Read(RegistryKey key, string name)
    {
        uint size = 0;
        var error = RegQueryValueExW(key.Handle, name, IntPtr.Zero, out var type, null, ref size);
        if (error == 2) return null;
        if (error != 0) throw new IOException("Der Autostarteintrag konnte nicht geprüft werden.", new Win32Exception(error));
        if (type != (uint)RegistryValueKind.String || size > 4096)
            return new RegistryStartupValue(name, (RegistryValueKind)type, null, "Unbekannter Werttyp oder zu lange Startanweisung. Nur Anzeige.");
        var buffer = new byte[size];
        error = RegQueryValueExW(key.Handle, name, IntPtr.Zero, out type, buffer, ref size);
        if (error == 2) return null;
        if (error == 234 || type != (uint)RegistryValueKind.String)
            return new RegistryStartupValue(name, (RegistryValueKind)type, null, "Der Eintrag wurde während der Abfrage geändert. Bitte neu laden.");
        if (error != 0) throw new IOException("Der Autostarteintrag konnte nicht geprüft werden.", new Win32Exception(error));
        try
        {
            var command = new UnicodeEncoding(false, false, true).GetString(buffer, 0, checked((int)size));
            if (command.EndsWith('\0')) command = command[..^1];
            return new RegistryStartupValue(name, RegistryValueKind.String, command, null);
        }
        catch (DecoderFallbackException)
        {
            return new RegistryStartupValue(name, (RegistryValueKind)type, null, "Die Startanweisung ist ungültig. Nur Anzeige.");
        }
    }

    /// <summary>Native transaction; unsupported or conflicting writes fail without a non-transactional fallback.</summary>
    internal static bool Transact(string subkey, Func<RegistryKey, bool> change, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var transaction = CreateTransaction(IntPtr.Zero, IntPtr.Zero, 0, 0, 0, 5000, "Win11 Cleaner Autostart");
        if (transaction.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error(), "Windows unterstützt die sichere Autostartänderung nicht.");
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        var error = RegOpenKeyTransactedW(root.Handle, subkey, 0,
            QueryValue | SetValue | (Environment.Is64BitOperatingSystem ? View64 : 0), out var handle, transaction, IntPtr.Zero);
        if (error != 0)
        {
            handle.Dispose();
            throw new Win32Exception(error, "Der Autostartschlüssel konnte nicht atomar geöffnet werden.");
        }
        using (handle)
        using (var key = RegistryKey.FromHandle(handle, RegistryView.Registry64))
        {
            // TxR reads alone do not protect a subsequent conditional write. Enlist the
            // key for writing first, so a concurrent external writer aborts this transaction.
            // This private, empty binary value is never a startup command or committed.
            var marker = "__Win11CleanerTransaction_" + Guid.NewGuid().ToString("N");
            if (Read(key, marker) is not null)
                throw new IOException("Die sichere Autostartänderung konnte nicht vorbereitet werden.");
            key.SetValue(marker, Array.Empty<byte>(), RegistryValueKind.Binary);
            cancellationToken.ThrowIfCancellationRequested();
            if (!change(key)) return false; // Closing the transaction rolls back any provisional changes.
            key.DeleteValue(marker, throwOnMissingValue: true);
            cancellationToken.ThrowIfCancellationRequested();
            if (!CommitTransaction(transaction))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Die Autostartänderung wurde wegen eines Konflikts nicht bestätigt.");
            return true;
        }
    }

    private sealed class TransactionHandle() : SafeHandleZeroOrMinusOneIsInvalid(ownsHandle: true)
    {
        protected override bool ReleaseHandle() => CloseHandle(handle);
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegQueryValueExW(SafeRegistryHandle key, string valueName, IntPtr reserved,
        out uint type, byte[]? data, ref uint size);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegEnumValueW(SafeRegistryHandle key, uint index, StringBuilder valueName,
        ref uint nameLength, IntPtr reserved, out uint type, IntPtr data, IntPtr size);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int RegOpenKeyTransactedW(SafeRegistryHandle key, string subkey, uint options,
        uint desiredAccess, out SafeRegistryHandle result, TransactionHandle transaction, IntPtr extendedParameter);

    [DllImport("ktmw32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern TransactionHandle CreateTransaction(IntPtr attributes, IntPtr unitOfWork,
        uint createOptions, uint isolationLevel, uint isolationFlags, uint timeout, string description);

    [DllImport("ktmw32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CommitTransaction(TransactionHandle transaction);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
