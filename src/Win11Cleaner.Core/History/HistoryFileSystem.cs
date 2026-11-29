using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Win11Cleaner.Core.History;

/// <summary>Windows production storage uses held directory/file handles; portable checks support core tests.</summary>
internal static class HistoryFileSystem
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileListDirectory = 0x00000001;
    private const uint ShareRead = 1;
    private const uint CreateNew = 1;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint Overlapped = 0x40000000;
    private const uint WriteThrough = 0x80000000;
    private const uint SequentialScan = 0x08000000;

    internal static DirectoryLease OpenDirectory(string path, bool create)
    {
        var lease = new DirectoryLease();
        try
        {
            var volume = Path.GetPathRoot(path) ?? throw new IOException("Der Speicherort ist ungültig.");
            var current = volume;
            if (!lease.OpenSegment(current, create: false)) return lease;
            foreach (var segment in Path.GetRelativePath(volume, path).Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, segment);
                if (!lease.OpenSegment(current, create)) return lease;
            }
            lease.Exists = true;
            return lease;
        }
        catch { lease.Dispose(); throw; }
    }

    internal static async Task<byte[]?> ReadBoundedAsync(string path, int maximumBytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = OpenRead(path);
        if (stream is null) return null;
        if (stream.Length > maximumBytes)
            throw new InvalidDataException("Die Verlaufsdatei überschreitet das Speicherlimit und bleibt unverändert.");
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            // The limit applies to the opened stream, even if its size changes after opening.
            var bytesRead = await stream.ReadAsync(buffer.AsMemory(0,
                Math.Min(buffer.Length, maximumBytes + 1 - (int)output.Length)), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0) break;
            output.Write(buffer, 0, bytesRead);
            if (output.Length > maximumBytes)
                throw new InvalidDataException("Die Verlaufsdatei überschreitet das Speicherlimit und bleibt unverändert.");
        }
        return output.ToArray();
    }

    internal static async Task WriteAtomicAsync(string directory, string name, byte[] bytes, CancellationToken cancellationToken)
    {
        var destination = Path.Combine(directory, name);
        var temporary = Path.Combine(directory, $".history-{Guid.NewGuid():N}.tmp");
        var committed = false;
        var created = false;
        try
        {
            using var stream = OpenNew(temporary);
            created = true;
            try
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
                cancellationToken.ThrowIfCancellationRequested();
                // Revalidate the destination immediately before replacement. Native rename replaces
                // the directory entry itself; it never follows a destination link.
                using (OpenRead(destination)) { }
                if (OperatingSystem.IsWindows())
                {
                    RenameByHandle(stream.SafeFileHandle, destination);
                }
                else
                {
                    stream.Dispose();
                    File.Move(temporary, destination, overwrite: true);
                }
                committed = true;
            }
            finally
            {
                if (!committed && OperatingSystem.IsWindows() && !stream.SafeFileHandle.IsClosed)
                    MarkDeleteOnClose(stream.SafeFileHandle);
            }
        }
        finally
        {
            if (created && !committed && !OperatingSystem.IsWindows())
                File.Delete(temporary);
        }
    }

    private static FileStream? OpenRead(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var handle = CreateFileW(NativePath(path), GenericRead, ShareRead, IntPtr.Zero,
                OpenExisting, OpenReparsePoint | Overlapped | SequentialScan, IntPtr.Zero);
            if (handle.IsInvalid)
            {
                var error = Marshal.GetLastWin32Error();
                handle.Dispose();
                if (error is 2 or 3) return null;
                throw StorageError("Die Verlaufsdatei konnte nicht sicher geöffnet werden.", error);
            }
            try
            {
                var information = GetInformation(handle);
                if ((information.FileAttributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0
                    || information.NumberOfLinks != 1)
                    throw new IOException("Verknüpfte oder mehrdeutige Verlaufsdateien werden nicht geöffnet.");
                return new FileStream(handle, FileAccess.Read, 8192, isAsync: true);
            }
            catch { handle.Dispose(); throw; }
        }

        try
        {
            RejectLinkOrDirectory(File.GetAttributes(path));
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.Asynchronous);
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static FileStream OpenNew(string path)
    {
        if (!OperatingSystem.IsWindows())
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192,
                FileOptions.Asynchronous | FileOptions.WriteThrough);
        var handle = CreateFileW(NativePath(path), GenericWrite | DeleteAccess | FileReadAttributes,
            0, IntPtr.Zero, CreateNew, OpenReparsePoint | Overlapped | WriteThrough, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            throw StorageError("Eine temporäre Verlaufsdatei konnte nicht angelegt werden.", error);
        }
        try { return new FileStream(handle, FileAccess.Write, 8192, isAsync: true); }
        catch { handle.Dispose(); throw; }
    }

    private static void RenameByHandle(SafeFileHandle handle, string destination)
    {
        // FILE_RENAME_INFO uses a platform-aligned HANDLE followed by the UTF-16 byte count.
        var encoded = Encoding.Unicode.GetBytes(NativePath(destination));
        var rootOffset = IntPtr.Size == 8 ? 8 : 4;
        var lengthOffset = rootOffset + IntPtr.Size;
        var nameOffset = lengthOffset + sizeof(uint);
        var buffer = new byte[nameOffset + encoded.Length];
        buffer[0] = 1; // ReplaceIfExists.
        BitConverter.GetBytes(encoded.Length).CopyTo(buffer, lengthOffset);
        encoded.CopyTo(buffer, nameOffset);
        var memory = Marshal.AllocHGlobal(buffer.Length);
        try
        {
            Marshal.Copy(buffer, 0, memory, buffer.Length);
            if (!SetFileInformationByHandle(handle, 3, memory, (uint)buffer.Length))
                throw StorageError("Der Verlauf konnte nicht atomar gespeichert werden.", Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private static void MarkDeleteOnClose(SafeFileHandle handle)
    {
        var memory = Marshal.AllocHGlobal(1);
        try
        {
            Marshal.WriteByte(memory, 1);
            if (!SetFileInformationByHandle(handle, 4, memory, 1))
                throw StorageError("Die temporäre Verlaufsdatei konnte nicht entfernt werden.", Marshal.GetLastWin32Error());
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    private static string NativePath(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path : @"\\?\" + path;

    private static IOException StorageError(string message, int error) => new(message, new Win32Exception(error));

    private static ByHandleFileInformation GetInformation(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var information))
            throw StorageError("Die Verlaufsdatei konnte nicht sicher geprüft werden.", Marshal.GetLastWin32Error());
        return information;
    }

    private static void RejectLinkOrDirectory(FileAttributes attributes)
    {
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Verknüpfte oder ungültige Verlaufsdateien werden nicht geöffnet.");
    }

    internal sealed class DirectoryLease : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        public bool Exists { get; internal set; }

        internal bool OpenSegment(string path, bool create)
        {
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
            {
                if (!create) return false;
                Directory.CreateDirectory(path);
                attributes = File.GetAttributes(path);
            }
            if ((attributes & FileAttributes.ReparsePoint) != 0 || (attributes & FileAttributes.Directory) == 0)
                throw new IOException("Der Speicherort des Verlaufs enthält eine Verknüpfung oder einen ungültigen Ordner.");
            if (OperatingSystem.IsWindows())
            {
                // Request read access as well as metadata, and deny shared write/delete access.
                // Attribute-only handles do not establish the same namespace protection.
                var handle = CreateFileW(NativePath(path), FileListDirectory | FileReadAttributes, ShareRead, IntPtr.Zero,
                    OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
                if (handle.IsInvalid)
                {
                    var error = Marshal.GetLastWin32Error();
                    handle.Dispose();
                    throw StorageError("Der Speicherort des Verlaufs konnte nicht gesichert werden.", error);
                }
                try
                {
                    var information = GetInformation(handle);
                    if ((information.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0
                        || (information.FileAttributes & (uint)FileAttributes.Directory) == 0)
                        throw new IOException("Der Speicherort des Verlaufs enthält eine Verknüpfung.");
                    handles.Add(handle);
                }
                catch { handle.Dispose(); throw; }
            }
            return true;
        }

        public void Dispose()
        {
            for (var index = handles.Count - 1; index >= 0; index--) handles[index].Dispose();
            handles.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr information, uint size);
}
