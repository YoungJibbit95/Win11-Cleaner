namespace Win11Cleaner.Core.Cleanup;

/// <summary>Conservative lexical and filesystem checks shared by analysis and cleanup.</summary>
public static class PathSafety
{
    public static StringComparison Comparison => OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static StringComparer Comparer => OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool TryNormalizeRoot(string? path, out string normalized, out string reason)
    {
        normalized = string.Empty;
        reason = string.Empty;
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
        {
            reason = "Der Pfad ist leer oder nicht vollständig angegeben.";
            return false;
        }

        // Device paths, UNC paths and alternate streams are never cleanup targets.
        if (path.StartsWith("\\\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)
            || path.IndexOf('\0') >= 0 || path.Split('/', '\\').Any(segment => segment is "." or "..")
            || path.IndexOf(':', OperatingSystem.IsWindows() ? 2 : 0) >= 0)
        {
            reason = "Netzwerk-, Geräte- und relative Pfade sind nicht erlaubt.";
            return false;
        }

        if (OperatingSystem.IsWindows() && path.Split('/', '\\').Any(segment => segment.EndsWith(' ') || segment.EndsWith('.')))
        {
            reason = "Mehrdeutige Windows-Pfade sind nicht erlaubt.";
            return false;
        }

        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var volumeRoot = Path.TrimEndingDirectorySeparator(Path.GetPathRoot(normalized) ?? string.Empty);
            if (string.Equals(normalized, volumeRoot, Comparison))
            {
                reason = "Ein ganzes Laufwerk darf nicht bereinigt werden.";
                return false;
            }

            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(profile) && string.Equals(normalized, Path.TrimEndingDirectorySeparator(Path.GetFullPath(profile)), Comparison))
            {
                reason = "Das Benutzerprofil darf nicht als Bereinigungsziel verwendet werden.";
                return false;
            }

            foreach (var folder in ProtectedFolders())
            {
                if (string.Equals(normalized, folder, Comparison) || IsWithinRoot(folder, normalized))
                {
                    reason = "Dieser System- oder persönliche Ordner ist geschützt.";
                    return false;
                }
            }

            if (OperatingSystem.IsWindows())
            {
                var drive = new DriveInfo(Path.GetPathRoot(normalized)!);
                if (drive.DriveType is not (DriveType.Fixed or DriveType.Ram))
                {
                    reason = "Es werden nur lokale, fest verbundene Laufwerke analysiert.";
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            reason = "Der Pfad konnte nicht sicher geprüft werden.";
            normalized = string.Empty;
            return false;
        }
    }

    /// <summary>Checks a real path-segment boundary; root equality does not count as a child.</summary>
    public static bool IsWithinRoot(string root, string candidate)
    {
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(candidate))
            return false;
        try
        {
            var canonicalRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            var canonicalCandidate = Path.GetFullPath(candidate);
            return canonicalCandidate.StartsWith(canonicalRoot + Path.DirectorySeparatorChar, Comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return false;
        }
    }

    /// <summary>Rejects existing links/junctions in every ancestor, including ancestors above the target.</summary>
    public static bool HasSafeDirectoryChain(string directory, out string reason)
    {
        reason = string.Empty;
        try
        {
            var current = new DirectoryInfo(directory);
            while (current is not null)
            {
                var attributes = File.GetAttributes(current.FullName);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    reason = "Verknüpfungen und Junctions werden übersprungen.";
                    return false;
                }
                if ((attributes & FileAttributes.Directory) == 0)
                {
                    reason = "Ein übergeordneter Pfad ist kein Ordner.";
                    return false;
                }
                current = current.Parent;
            }
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            reason = "Kein Zugriff auf diesen Ordner.";
            return false;
        }
        catch (IOException)
        {
            reason = "Der Ordner ist nicht vorhanden oder hat sich geändert.";
            return false;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            reason = "Der Ordnerpfad ist ungültig.";
            return false;
        }
    }

    private static IEnumerable<string> ProtectedFolders()
    {
        Environment.SpecialFolder[] protectedFolders =
        [
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.MyDocuments,
            Environment.SpecialFolder.MyPictures,
            Environment.SpecialFolder.MyMusic,
            Environment.SpecialFolder.MyVideos,
            Environment.SpecialFolder.DesktopDirectory
        ];
        foreach (var folder in protectedFolders)
        {
            var value = Environment.GetFolderPath(folder);
            if (!string.IsNullOrWhiteSpace(value))
                yield return Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        }
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrEmpty(profile))
        {
            yield return Path.Combine(profile, "Downloads");
            yield return Path.Combine(profile, "Saved Games");
        }
    }
}
