using Win11Cleaner.Core.Cleanup;

namespace Win11Cleaner.Windows.Optimization;

/// <summary>
/// Deliberately narrow workload catalog. No browsers, games, audio/call apps,
/// arbitrary user paths, updater executables, services or security applications.
/// </summary>
internal sealed class SupportedBackgroundApps
{
    private readonly Dictionary<string, string> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _processNames = new(StringComparer.OrdinalIgnoreCase);
    internal bool IsControlledTestPolicy { get; }

    internal SupportedBackgroundApps()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(local, @"Microsoft\OneDrive\OneDrive.exe", "OneDrive");
        Add(local, @"Dropbox\Client\Dropbox.exe", "Dropbox");
        foreach (var folder in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
        {
            var root = Environment.GetFolderPath(folder);
            Add(root, @"Microsoft OneDrive\OneDrive.exe", "OneDrive");
            Add(root, @"Dropbox\Client\Dropbox.exe", "Dropbox");
            Add(root, @"Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", "Epic Games Launcher");
            Add(root, @"Epic Games\Launcher\Portal\Binaries\Win32\EpicGamesLauncher.exe", "Epic Games Launcher");
        }
    }

    // Only the friend test assembly can supply its own controlled helper executable.
    internal SupportedBackgroundApps(string helperPath, string name)
    {
        IsControlledTestPolicy = true;
        _paths.Add(Path.GetFullPath(helperPath), name);
        _processNames.Add(Path.GetFileNameWithoutExtension(helperPath));
    }

    private void Add(string root, string relative, string name)
    {
        if (string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) || root.StartsWith(@"\\", StringComparison.Ordinal)) return;
        var path = Path.GetFullPath(Path.Combine(root, relative));
        _paths[path] = name;
        _processNames.Add(Path.GetFileNameWithoutExtension(path));
    }

    internal bool MatchesProcessName(string name) => _processNames.Contains(name);
    internal string? NameFor(string path) => _paths.GetValueOrDefault(path);

    internal bool IsSafeImage(string path, out string reason)
    {
        reason = string.Empty;
        if (!_paths.ContainsKey(path))
        {
            reason = "Diese Anwendung oder ihr Installationspfad wird nicht unterstützt.";
            return false;
        }
        var directory = Path.GetDirectoryName(path);
        if (directory is null || !PathSafety.HasSafeDirectoryChain(directory, out reason)) return false;
        try
        {
            if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Offline)) != 0)
            {
                reason = "Umgeleitete oder nicht lokal verfügbare Programme werden nicht verändert.";
                return false;
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            reason = "Der Programmpfad konnte nicht verlässlich geprüft werden.";
            return false;
        }
    }
}
