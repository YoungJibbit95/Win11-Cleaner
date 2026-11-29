using System.Runtime.InteropServices;
using Win11Cleaner.Core.Cleanup;

namespace Win11Cleaner.Windows.Startup;

internal sealed record SupportedStartupApp(string DisplayName, IReadOnlyList<string> ValueNames,
    IReadOnlyList<string> ExecutablePaths, IReadOnlyList<string[]> Arguments);

/// <summary>A small explicit catalog; unknown paths, flags, wrappers and security products are read-only.</summary>
internal sealed class StartupPolicy(IReadOnlyList<SupportedStartupApp> applications)
{
    internal static StartupPolicy CreateDefault()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        return new StartupPolicy([
            new("Steam", ["Steam"],
                [Path.Combine(programFilesX86, "Steam", "steam.exe"), Path.Combine(programFiles, "Steam", "steam.exe")],
                [[], ["-silent"]]),
            new("Spotify", ["Spotify"],
                [Path.Combine(roaming, "Spotify", "Spotify.exe"), Path.Combine(local, "Spotify", "Spotify.exe")],
                [[], ["--autostart"], ["--autostart", "--minimized"]]),
            new("Discord", ["Discord", "com.squirrel.Discord.Discord"],
                [Path.Combine(local, "Discord", "Update.exe")],
                [["--processStart", "Discord.exe"], ["--processStart", "Discord.exe", "--process-start-args", "--start-minimized"]])
        ]);
    }

    internal bool TryMatch(string valueName, string? command, bool validateFile,
        out string displayName, out string explanation)
    {
        displayName = valueName;
        explanation = "Dieser Eintrag wird nur angezeigt. Änderungen sind über die Windows-Einstellungen möglich.";
        var app = applications.FirstOrDefault(candidate => candidate.ValueNames.Contains(valueName, StringComparer.OrdinalIgnoreCase));
        if (app is null) return false;
        displayName = app.DisplayName;
        if (string.IsNullOrWhiteSpace(command) || command.Length > 2048 || command.Any(char.IsControl) || command.Contains('%'))
        {
            explanation = "Unbekannte oder dynamische Startanweisung; bitte die Windows-Einstellungen verwenden.";
            return false;
        }
        var arguments = SplitCommand(command);
        if (arguments is null || arguments.Length == 0 || arguments.Length > 8)
            return false;
        var path = arguments[0];
        if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\", StringComparison.Ordinal)
            || path.Split('/', '\\').Any(part => part is "." or ".." || part.EndsWith('.') || part.EndsWith(' '))
            || path.IndexOf(':', 2) >= 0)
            return false;
        string canonical;
        try { canonical = Path.GetFullPath(path); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { return false; }
        if (!app.ExecutablePaths.Any(expected => string.Equals(canonical, expected, StringComparison.OrdinalIgnoreCase))
            || !app.Arguments.Any(allowed => allowed.SequenceEqual(arguments.Skip(1), StringComparer.Ordinal)))
        {
            explanation = "Installationspfad oder Startargumente sind nicht im geprüften Katalog. Nur Anzeige.";
            return false;
        }
        if (validateFile)
        {
            try
            {
                if (!PathSafety.HasSafeDirectoryChain(Path.GetDirectoryName(canonical)!, out _)
                    || !File.Exists(canonical)
                    || (File.GetAttributes(canonical) & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                {
                    explanation = "Programm fehlt oder der Installationspfad ist umgeleitet. Nur Anzeige.";
                    return false;
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                explanation = "Der Installationspfad ist nicht sicher prüfbar. Nur Anzeige.";
                return false;
            }
        }
        explanation = "Dieser bekannte Benutzereintrag lässt sich mit Sicherung entfernen und wiederherstellen.";
        return true;
    }

    private static string[]? SplitCommand(string command)
    {
        var pointer = CommandLineToArgvW(command, out var count);
        if (pointer == IntPtr.Zero) return null;
        try
        {
            if (count < 1 || count > 8) return null;
            var result = new string[count];
            for (var index = 0; index < count; index++)
                result[index] = Marshal.PtrToStringUni(Marshal.ReadIntPtr(pointer, index * IntPtr.Size)) ?? string.Empty;
            return result;
        }
        finally { LocalFree(pointer); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern IntPtr CommandLineToArgvW(string command, out int count);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern IntPtr LocalFree(IntPtr memory);
}
