using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using Win11Cleaner.Core.Cleanup;

namespace Win11Cleaner.Windows.Cleanup;

/// <summary>
/// Opens every ancestor from the drive root downwards. Directory-list access makes
/// sharing restrictions effective; attributes-only handles do not establish that lock.
/// Denying write/delete sharing prevents ordinary writes and renames while the leaf
/// is open. Attribute-only operations can bypass sharing, so reparse attributes and
/// canonical handle paths are checked separately (including the final leaf).
/// Access failures are safe skips, never elevation prompts.
/// </summary>
internal sealed class FrozenDirectoryChain : IDisposable
{
    private readonly List<SafeFileHandle> _handles = [];
    private readonly List<DirectorySnapshot> _snapshots = [];
    internal IReadOnlyList<DirectorySnapshot> Snapshots => _snapshots.AsReadOnly();

    internal static FrozenDirectoryChain? TryOpen(string directory,
        IReadOnlyList<DirectorySnapshot>? expected, out string reason)
    {
        reason = string.Empty;
        var result = new FrozenDirectoryChain();
        try
        {
            if (!PathSafety.TryNormalizeRoot(directory, out var normalized, out reason))
                return null;
            var driveRoot = Path.GetPathRoot(normalized);
            if (driveRoot is null || driveRoot.Length != 3 || driveRoot[1] != ':' ||
                NativeFileApi.GetDriveTypeW(driveRoot) != NativeFileApi.FixedDrive)
            {
                reason = "Bereinigung ist nur auf einem fest verbundenen lokalen NTFS-Laufwerk möglich.";
                return null;
            }

            var paths = new List<string> { driveRoot };
            var current = driveRoot;
            foreach (var component in normalized[driveRoot.Length..].Split(Path.DirectorySeparatorChar,
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, component);
                paths.Add(current);
            }
            if (expected is not null && expected.Count != paths.Count)
            {
                reason = "Der übergeordnete Pfad hat sich seit der Vorschau geändert.";
                return null;
            }

            uint? volumeSerial = null;
            for (var index = 0; index < paths.Count; index++)
            {
                var path = paths[index];
                var handle = NativeFileApi.CreateFileW(ToNativePath(path),
                    NativeFileApi.FileListDirectory | NativeFileApi.FileReadAttributes,
                    NativeFileApi.FileShareRead, 0, NativeFileApi.OpenExisting,
                    NativeFileApi.BackupSemantics | NativeFileApi.OpenReparsePoint, 0);
                if (handle.IsInvalid)
                {
                    reason = DescribeError(Marshal.GetLastWin32Error(), directory: true);
                    handle.Dispose();
                    return null;
                }
                result._handles.Add(handle);
                if (NativeFileApi.GetFileType(handle) != NativeFileApi.DiskFile ||
                    !NativeFileApi.GetFileInformationByHandle(handle, out var information))
                {
                    reason = "Ein übergeordneter Ordner konnte nicht sicher geprüft werden.";
                    return null;
                }
                if ((information.Attributes & FileAttributes.Directory) == 0 ||
                    (information.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    reason = "Verknüpfungen, Junctions und umgeleitete Ordner werden nicht bereinigt.";
                    return null;
                }
                if (!TryGetFinalPath(handle, out var finalPath) ||
                    !string.Equals(Path.TrimEndingDirectorySeparator(path),
                        Path.TrimEndingDirectorySeparator(finalPath), StringComparison.OrdinalIgnoreCase))
                {
                    reason = "Der tatsächliche Ordnerpfad stimmt nicht mit der Vorschau überein.";
                    return null;
                }
                if (index == 0)
                {
                    var fileSystem = new StringBuilder(32);
                    if (!NativeFileApi.GetVolumeInformationByHandleW(handle, null, 0, out var serial,
                            out _, out _, fileSystem, (uint)fileSystem.Capacity) ||
                        !string.Equals(fileSystem.ToString(), "NTFS", StringComparison.OrdinalIgnoreCase) ||
                        serial != information.VolumeSerialNumber)
                    {
                        reason = "Dieses Dateisystem unterstützt die sichere Bereinigung nicht. Unterstützt wird lokales NTFS.";
                        return null;
                    }
                    volumeSerial = serial;
                }
                if (volumeSerial != information.VolumeSerialNumber)
                {
                    reason = "Der Pfad überschreitet eine Laufwerksgrenze.";
                    return null;
                }

                var snapshot = new DirectorySnapshot(finalPath, information.Identity);
                if (expected is not null &&
                    (snapshot.Identity != expected[index].Identity ||
                     !string.Equals(snapshot.FullPath, expected[index].FullPath, StringComparison.OrdinalIgnoreCase)))
                {
                    reason = "Ein übergeordneter Ordner wurde seit der Vorschau ersetzt oder verschoben.";
                    return null;
                }
                result._snapshots.Add(snapshot);
            }

            var complete = result;
            result = null!;
            return complete;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            reason = "Der Ordnerpfad konnte nicht sicher geöffnet werden.";
            return null;
        }
        finally { result?.Dispose(); }
    }

    internal static string ToNativePath(string validatedDosPath) => @"\\?\" + validatedDosPath;

    internal static bool TryGetFinalPath(SafeFileHandle handle, out string path)
    {
        path = string.Empty;
        var buffer = new StringBuilder(512);
        var length = NativeFileApi.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        if (length >= buffer.Capacity && length < 32768)
        {
            buffer = new StringBuilder(checked((int)length + 1));
            length = NativeFileApi.GetFinalPathNameByHandleW(handle, buffer, (uint)buffer.Capacity, 0);
        }
        if (length == 0 || length >= buffer.Capacity) return false;
        var value = buffer.ToString();
        if (!value.StartsWith(@"\\?\", StringComparison.Ordinal) ||
            value.Length < 7 || value[5] != ':' || value[6] != '\\') return false;
        path = value[4..];
        return true;
    }

    internal static string DescribeError(int error, bool directory = false) => error switch
    {
        2 or 3 => directory ? "Ein übergeordneter Ordner ist nicht mehr vorhanden." : "Die Datei ist nicht mehr vorhanden.",
        5 => directory ? "Ein übergeordneter Ordner ist nicht zugänglich." : "Kein Zugriff auf diese Datei.",
        32 or 33 => directory ? "Ein übergeordneter Ordner wird verwendet und kann nicht sicher gesperrt werden."
            : "Die Datei wird verwendet und kann nicht exklusiv geöffnet werden.",
        _ => $"Windows konnte den Pfad nicht sicher öffnen (Fehler {error})."
    };

    public void Dispose()
    {
        for (var index = _handles.Count - 1; index >= 0; index--) _handles[index].Dispose();
        _handles.Clear();
    }
}
