using System.Runtime.Versioning;
using Win11Cleaner.Core.Cleanup;

namespace Win11Cleaner.Windows;

/// <summary>
/// The application's complete cleanup allowlist. No environment-variable TEMP,
/// arbitrary folder picker, Windows-wide cache, user document or game cache is accepted.
/// </summary>
[SupportedOSPlatform("windows")]
public static class CleanupTargets
{
    public static IReadOnlyList<CleanupTarget> CreateDefault()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);

        // Known folders can be unavailable/redirected. Fail closed, without falling back
        // to the working directory or a guessed user profile.
        if (string.IsNullOrWhiteSpace(localAppData) || !Path.IsPathFullyQualified(localAppData) ||
            localAppData.StartsWith(@"\\", StringComparison.Ordinal))
            return Array.Empty<CleanupTarget>();

        var root = Path.GetPathRoot(localAppData);
        if (root is null || root.Length != 3 || root[1] != ':' || root[2] != Path.DirectorySeparatorChar)
            return Array.Empty<CleanupTarget>();

        try
        {
            if (new DriveInfo(root).DriveType != DriveType.Fixed)
                return Array.Empty<CleanupTarget>();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return Array.Empty<CleanupTarget>();
        }

        return new[]
        {
            new CleanupTarget("user-temp", "Temporäre Dateien",
                "Temporäre Dateien deines Benutzerkontos, seit mindestens 7 Tagen unverändert.",
                Path.Combine(localAppData, "Temp"), TimeSpan.FromDays(7)),
            new CleanupTarget("error-reports", "Alte Fehlerberichte",
                "Archivierte Fehlerberichte deines Benutzerkontos, mindestens 30 Tage alt.",
                Path.Combine(localAppData, "Microsoft", "Windows", "WER", "ReportArchive"), TimeSpan.FromDays(30)),
            new CleanupTarget("crash-dumps", "Alte Absturzabbilder",
                "Absturzabbilder deines Benutzerkontos, mindestens 30 Tage alt. Können zur Fehleranalyse dienen.",
                Path.Combine(localAppData, "CrashDumps"), TimeSpan.FromDays(30))
        };
    }
}
