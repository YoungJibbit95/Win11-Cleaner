using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Win11Cleaner.Core.Cleanup;

namespace Win11Cleaner.Windows.Cleanup;

internal static class ReviewedFile
{
    private const FileAttributes ExcludedAttributes = FileAttributes.Directory | FileAttributes.ReparsePoint |
        FileAttributes.ReadOnly | FileAttributes.System | FileAttributes.Offline | FileAttributes.Encrypted |
        FileAttributes.Device;

    internal static SafeFileHandle? TryOpen(CleanupTarget target, CleanupCandidate candidate,
        NativeFileSnapshot? expected, DateTime cutoffUtc, out NativeFileSnapshot? snapshot, out string reason)
    {
        snapshot = null;
        reason = string.Empty;
        SafeFileHandle? handle = null;
        try
        {
            if (!PathSafety.TryNormalizeRoot(candidate.FullPath, out var path, out reason) ||
                !PathSafety.IsWithinRoot(target.RootPath, path) ||
                !string.Equals(candidate.TargetId, target.Id, StringComparison.Ordinal))
            {
                reason = "Die Datei gehört nicht zum freigegebenen Bereinigungsbereich.";
                return null;
            }

            handle = NativeFileApi.CreateFileW(FrozenDirectoryChain.ToNativePath(path),
                NativeFileApi.FileReadAttributes | NativeFileApi.DeleteAccess,
                0, 0, NativeFileApi.OpenExisting, NativeFileApi.OpenReparsePoint, 0);
            if (handle.IsInvalid)
            {
                reason = FrozenDirectoryChain.DescribeError(Marshal.GetLastWin32Error());
                return null;
            }
            if (NativeFileApi.GetFileType(handle) != NativeFileApi.DiskFile ||
                !NativeFileApi.GetFileInformationByHandle(handle, out var information))
            {
                reason = "Die Datei konnte nicht sicher identifiziert werden.";
                return null;
            }
            if ((information.Attributes & ExcludedAttributes) != 0 || information.NumberOfLinks != 1)
            {
                reason = information.NumberOfLinks != 1
                    ? "Dateien mit mehreren Hardlinks werden nicht bereinigt."
                    : "Geschützte Dateien, Verknüpfungen und nicht lokale Dateien werden übersprungen.";
                return null;
            }
            if (!FrozenDirectoryChain.TryGetFinalPath(handle, out var finalPath) ||
                !string.Equals(finalPath, path, StringComparison.OrdinalIgnoreCase) ||
                !PathSafety.IsWithinRoot(target.RootPath, finalPath))
            {
                reason = "Der tatsächliche Dateipfad liegt nicht im bestätigten Bereich.";
                return null;
            }
            if (information.CreationTime.Value <= 0 || information.LastWriteTime.Value <= 0)
            {
                reason = "Das Dateialter konnte nicht verlässlich bestimmt werden.";
                return null;
            }
            var creation = DateTime.FromFileTimeUtc(information.CreationTime.Value);
            var written = DateTime.FromFileTimeUtc(information.LastWriteTime.Value);
            var length = information.Length;
            if (creation > cutoffUtc || written > cutoffUtc)
            {
                reason = "Die Datei wurde zu kürzlich erstellt oder verändert und bleibt erhalten.";
                return null;
            }
            if (length != candidate.Length || creation != candidate.CreationTimeUtc ||
                written != candidate.LastWriteTimeUtc)
            {
                reason = "Die Datei hat sich seit der Analyse verändert und bleibt erhalten.";
                return null;
            }
            snapshot = new NativeFileSnapshot(information.Identity, length, creation, written);
            if (expected is not null && snapshot != expected)
            {
                snapshot = null;
                reason = "Die Datei wurde seit der Vorschau ersetzt oder verändert und bleibt erhalten.";
                return null;
            }

            var validated = handle;
            handle = null;
            return validated;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            reason = "Die Datei konnte nicht sicher geprüft werden.";
            return null;
        }
        finally { handle?.Dispose(); }
    }

    internal static CleanupFileResult Delete(CleanupTarget target, PreparedNativeFile prepared,
        DateTime cutoffUtc, CancellationToken cancellationToken)
    {
        var display = prepared.Display;
        var source = new CleanupCandidate(display.TargetId, display.FullPath, display.Length,
            display.LastWriteTimeUtc, display.CreationTimeUtc);
        CleanupFileStatus status;
        string message;
        // Leaf closes before this method returns; caller retains all ancestor locks until then.
        using (var handle = TryOpen(target, source, prepared.Snapshot, cutoffUtc, out _, out var reason))
        {
            if (handle is null)
                return new(display.TargetId, display.FullPath, display.Length, CleanupFileStatus.Skipped, reason);
            if (cancellationToken.IsCancellationRequested)
                return new(display.TargetId, display.FullPath, display.Length, CleanupFileStatus.NotAttempted,
                    "Bereinigung abgebrochen. Diese Datei wurde nicht verändert.");

            var disposition = new NativeFileApi.FileDisposition { DeleteFile = 1 };
            if (NativeFileApi.SetFileInformationByHandle(handle, 4, ref disposition, 1))
            {
                status = CleanupFileStatus.Deleted;
                message = "Datei gelöscht. Angegeben ist ihre logische Dateigröße.";
            }
            else
            {
                var error = Marshal.GetLastWin32Error();
                status = error is 5 or 32 or 33 or 145 or 1224 ? CleanupFileStatus.Skipped : CleanupFileStatus.Failed;
                message = $"Datei nicht gelöscht (Windows-Fehler {error}).";
            }
        }
        return new(display.TargetId, display.FullPath, display.Length, status, message);
    }
}
