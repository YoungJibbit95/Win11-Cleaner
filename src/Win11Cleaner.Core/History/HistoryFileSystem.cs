using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Win11Cleaner.Core.History;

/// <summary>Windows history operations resolve basenames relative to validated, held directory handles.</summary>
internal static class HistoryFileSystem
{
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private const uint DeleteAccess = 0x00010000;
    private const uint Synchronize = 0x00100000;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileListDirectory = 0x00000001;
    private const uint FileTraverse = 0x00000020;
    private const uint ShareRead = 1;
    private const uint ShareWrite = 2;
    private const uint OpenExisting = 3;
    private const uint BackupSemantics = 0x02000000;
    private const uint OpenReparsePoint = 0x00200000;
    private const uint ObjectCaseInsensitive = 0x40;
    private const uint ObjectDontReparse = 0x1000;
    private const uint NtFileOpen = 1;
    private const uint NtFileCreate = 2;
    private const uint NtFileOpenIf = 3;
    private const uint NtDirectoryFile = 1;
    private const uint NtWriteThrough = 2;
    private const uint NtSequentialOnly = 4;
    private const uint NtSynchronousIoNonAlert = 0x20;
    private const uint NtNonDirectoryFile = 0x40;

    internal static DirectoryLease OpenDirectory(string path, bool create)
    {
        var lease = new DirectoryLease(path);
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

    internal static async Task<byte[]?> ReadBoundedAsync(DirectoryLease lease, string name,
        int maximumBytes, CancellationToken cancellationToken)
    {
        ValidateBasename(name);
        cancellationToken.ThrowIfCancellationRequested();
        using var stream = OpenRead(lease, name);
        if (stream is null) return null;
        if (stream.Length > maximumBytes)
            throw new InvalidDataException("Die Verlaufsdatei überschreitet das Speicherlimit und bleibt unverändert.");
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            // Enforce the bound on the opened stream, including any growth after opening.
            var bytesRead = await stream.ReadAsync(buffer.AsMemory(0,
                Math.Min(buffer.Length, maximumBytes + 1 - (int)output.Length)), cancellationToken).ConfigureAwait(false);
            if (bytesRead == 0) break;
            output.Write(buffer, 0, bytesRead);
            if (output.Length > maximumBytes)
                throw new InvalidDataException("Die Verlaufsdatei überschreitet das Speicherlimit und bleibt unverändert.");
        }
        return output.ToArray();
    }

    internal static async Task WriteAtomicAsync(DirectoryLease lease, string name,
        byte[] bytes, CancellationToken cancellationToken)
    {
        ValidateBasename(name);
        cancellationToken.ThrowIfCancellationRequested();
        var temporaryName = $".history-{Guid.NewGuid():N}.tmp";
        var committed = false;
        var created = false;
        try
        {
            using var stream = OpenNew(lease, temporaryName);
            created = true;
            try
            {
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
                cancellationToken.ThrowIfCancellationRequested();
                using (OpenRead(lease, name)) { }
                if (OperatingSystem.IsWindows())
                {
                    RenameByHandle(stream.SafeFileHandle, lease, name);
                }
                else
                {
                    stream.Dispose();
                    File.Move(Path.Combine(lease.DirectoryPath, temporaryName),
                        Path.Combine(lease.DirectoryPath, name), overwrite: true);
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
                File.Delete(Path.Combine(lease.DirectoryPath, temporaryName));
        }
    }

    private static FileStream? OpenRead(DirectoryLease lease, string name)
    {
        var path = Path.Combine(lease.DirectoryPath, name);
        if (OperatingSystem.IsWindows())
        {
            lease.Validate();
            var handle = OpenRelative(lease.FinalHandle, name, GenericRead | Synchronize,
                ShareRead, NtFileOpen, NtNonDirectoryFile | NtSequentialOnly, allowMissing: true);
            if (handle is null) return null;
            try
            {
                ValidateFile(handle, path);
                lease.Validate();
                return new FileStream(handle, FileAccess.Read, 8192, isAsync: false);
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

    private static FileStream OpenNew(DirectoryLease lease, string name)
    {
        var path = Path.Combine(lease.DirectoryPath, name);
        if (!OperatingSystem.IsWindows())
            return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 8192,
                FileOptions.Asynchronous | FileOptions.WriteThrough);
        lease.Validate();
        var handle = OpenRelative(lease.FinalHandle, name,
            GenericWrite | DeleteAccess | FileReadAttributes | Synchronize, 0, NtFileCreate,
            NtNonDirectoryFile | NtWriteThrough, allowMissing: false)!;
        try
        {
            // No content is written until the actual created object and all held ancestors pass.
            ValidateFile(handle, path);
            lease.Validate();
            return new FileStream(handle, FileAccess.Write, 8192, isAsync: false);
        }
        catch
        {
            try { MarkDeleteOnClose(handle); }
            finally { handle.Dispose(); }
            throw;
        }
    }

    private static SafeFileHandle? OpenRelative(SafeFileHandle directory, string name,
        uint access, uint share, uint disposition, uint options, bool allowMissing)
    {
        ValidateBasename(name);
        var text = Marshal.StringToHGlobalUni(name);
        var namePointer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        var referenceAdded = false;
        try
        {
            var unicode = new UnicodeString
            {
                Length = checked((ushort)(name.Length * sizeof(char))),
                MaximumLength = checked((ushort)((name.Length + 1) * sizeof(char))),
                Buffer = text
            };
            Marshal.StructureToPtr(unicode, namePointer, false);
            directory.DangerousAddRef(ref referenceAdded);
            var attributes = new ObjectAttributes
            {
                Length = (uint)Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = directory.DangerousGetHandle(),
                ObjectName = namePointer,
                Attributes = ObjectCaseInsensitive | ObjectDontReparse
            };
            // Synchronous handles simplify completion of NtCreateFile itself; FileStream async
            // methods dispatch the bounded reads/writes without blocking the UI thread.
            var status = NtCreateFile(out var handle, access, ref attributes, out _, IntPtr.Zero,
                (uint)FileAttributes.Normal, share, disposition,
                options | OpenReparsePoint | NtSynchronousIoNonAlert, IntPtr.Zero, 0);
            if (status < 0 || handle.IsInvalid)
            {
                handle.Dispose();
                var error = unchecked((int)RtlNtStatusToDosError(status));
                if (allowMissing && error is 2 or 3) return null;
                throw StorageError("Der Verlaufspfad konnte nicht ohne Umleitung geöffnet werden.", error);
            }
            return handle;
        }
        finally
        {
            if (referenceAdded) directory.DangerousRelease();
            Marshal.FreeHGlobal(namePointer);
            Marshal.FreeHGlobal(text);
        }
    }

    private static void RenameByHandle(SafeFileHandle handle, DirectoryLease lease, string name)
    {
        lease.Validate();
        var encoded = Encoding.Unicode.GetBytes(name);
        var rootOffset = Marshal.OffsetOf<NativeRenameInformation>(nameof(NativeRenameInformation.RootDirectory)).ToInt32();
        var lengthOffset = Marshal.OffsetOf<NativeRenameInformation>(nameof(NativeRenameInformation.FileNameLength)).ToInt32();
        var nameOffset = Marshal.OffsetOf<NativeRenameInformation>(nameof(NativeRenameInformation.FirstCharacter)).ToInt32();
        // Include the complete aligned native structure plus the string. Its trailing
        // WCHAR/padding leaves room for a terminator beyond the length-delimited name.
        var buffer = new byte[Marshal.SizeOf<NativeRenameInformation>() + encoded.Length];
        buffer[0] = 1; // ReplaceIfExists; the destination is always the fixed basename.
        BitConverter.GetBytes(encoded.Length).CopyTo(buffer, lengthOffset);
        encoded.CopyTo(buffer, nameOffset);
        var memory = Marshal.AllocHGlobal(buffer.Length);
        var referenceAdded = false;
        try
        {
            lease.FinalHandle.DangerousAddRef(ref referenceAdded);
            Marshal.Copy(buffer, 0, memory, buffer.Length);
            Marshal.WriteIntPtr(memory, rootOffset, lease.FinalHandle.DangerousGetHandle());
            // Native FileRenameInformation is class 10. Unlike Win32's class-3 wrapper,
            // this interface accepts the held filesystem RootDirectory handle directly.
            var status = NtSetInformationFile(handle, out _, memory, (uint)buffer.Length, 10);
            if (status < 0)
                throw StorageError("Der Verlauf konnte nicht atomar gespeichert werden.",
                    unchecked((int)RtlNtStatusToDosError(status)));
        }
        finally
        {
            if (referenceAdded) lease.FinalHandle.DangerousRelease();
            Marshal.FreeHGlobal(memory);
        }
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

    private static void ValidateBasename(string name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 255 || name is "." or ".."
            || name.IndexOfAny(['/', '\\', ':', '\0']) >= 0 || name.EndsWith(' ') || name.EndsWith('.'))
            throw new ArgumentException("Es ist nur ein eindeutiger Dateiname ohne Pfad erlaubt.", nameof(name));
    }

    private static string NativePath(string path) => @"\\?\" + path;

    private static IOException StorageError(string message, int error) => new(message, new Win32Exception(error));

    private static ByHandleFileInformation GetInformation(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandle(handle, out var information))
            throw StorageError("Die Verlaufsdatei konnte nicht sicher geprüft werden.", Marshal.GetLastWin32Error());
        return information;
    }

    private static void ValidateFile(SafeFileHandle handle, string expectedPath)
    {
        var information = GetInformation(handle);
        if ((information.FileAttributes & (uint)(FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0
            || information.NumberOfLinks != 1)
            throw new IOException("Verknüpfte oder mehrdeutige Verlaufsdateien werden nicht geöffnet.");
        ValidateCanonicalPath(handle, expectedPath);
    }

    private static void ValidateCanonicalPath(SafeFileHandle handle, string expectedPath)
    {
        var buffer = new StringBuilder(512);
        var length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity && length < 32768)
        {
            buffer = new StringBuilder(checked((int)length + 1));
            length = GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (length == 0 || length >= buffer.Capacity)
            throw new IOException("Der tatsächliche Verlaufspfad konnte nicht geprüft werden.");
        var actual = buffer.ToString();
        if (!actual.StartsWith(@"\\?\", StringComparison.Ordinal) || actual.Length < 7
            || actual[5] != ':' || actual[6] != '\\'
            || !string.Equals(Path.TrimEndingDirectorySeparator(actual[4..]),
                Path.TrimEndingDirectorySeparator(expectedPath), StringComparison.OrdinalIgnoreCase))
            throw new IOException("Der tatsächliche Verlaufspfad stimmt nicht mit dem vorgesehenen Speicherort überein.");
    }

    private static void RejectLinkOrDirectory(FileAttributes attributes)
    {
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
            throw new IOException("Verknüpfte oder ungültige Verlaufsdateien werden nicht geöffnet.");
    }

    internal sealed class DirectoryLease(string directoryPath) : IDisposable
    {
        private readonly List<(SafeFileHandle Handle, string Path)> handles = [];
        internal string DirectoryPath { get; } = directoryPath;
        internal SafeFileHandle FinalHandle => handles[^1].Handle;
        public bool Exists { get; internal set; }

        internal bool OpenSegment(string path, bool create)
        {
            if (OperatingSystem.IsWindows())
            {
                SafeFileHandle? handle;
                const uint access = FileListDirectory | FileReadAttributes | FileTraverse | Synchronize;
                // Deny delete sharing to hold the directory object in place. Write sharing is
                // needed by the rename operation; metadata mutation is handled by no-follow
                // relative opens and repeated handle checks, not by a sharing assumption.
                if (handles.Count == 0)
                {
                    handle = CreateFileW(NativePath(path), access, ShareRead | ShareWrite, IntPtr.Zero,
                        OpenExisting, OpenReparsePoint | BackupSemantics, IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        var error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        throw StorageError("Das Verlaufslaufwerk konnte nicht geöffnet werden.", error);
                    }
                }
                else
                {
                    Validate();
                    handle = OpenRelative(FinalHandle, Path.GetFileName(path), access, ShareRead | ShareWrite,
                        create ? NtFileOpenIf : NtFileOpen, NtDirectoryFile, allowMissing: !create);
                    if (handle is null) return false;
                }
                try
                {
                    ValidateDirectory(handle, path);
                    handles.Add((handle, path));
                }
                catch { handle.Dispose(); throw; }
                return true;
            }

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
            return true;
        }

        internal void Validate()
        {
            foreach (var (handle, path) in handles) ValidateDirectory(handle, path);
        }

        private static void ValidateDirectory(SafeFileHandle handle, string path)
        {
            var information = GetInformation(handle);
            if ((information.FileAttributes & (uint)FileAttributes.ReparsePoint) != 0
                || (information.FileAttributes & (uint)FileAttributes.Directory) == 0)
                throw new IOException("Der Speicherort des Verlaufs enthält eine Verknüpfung oder wurde geändert.");
            ValidateCanonicalPath(handle, path);
        }

        public void Dispose()
        {
            for (var index = handles.Count - 1; index >= 0; index--) handles[index].Handle.Dispose();
            handles.Clear();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRenameInformation
    {
        public byte ReplaceIfExists;
        public IntPtr RootDirectory;
        public uint FileNameLength;
        public ushort FirstCharacter;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public UIntPtr Information;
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

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtCreateFile(out SafeFileHandle file, uint desiredAccess,
        ref ObjectAttributes objectAttributes, out IoStatusBlock ioStatusBlock, IntPtr allocationSize,
        uint fileAttributes, uint shareAccess, uint createDisposition, uint createOptions, IntPtr eaBuffer, uint eaLength);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtSetInformationFile(SafeFileHandle file, out IoStatusBlock ioStatusBlock,
        IntPtr information, uint length, int informationClass);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string name, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint length, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out ByHandleFileInformation information);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int informationClass, IntPtr information, uint size);
}
