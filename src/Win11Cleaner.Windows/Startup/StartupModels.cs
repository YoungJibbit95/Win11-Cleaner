using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32;

namespace Win11Cleaner.Windows.Startup;

/// <summary>IsEnabled means a Run registration exists, not that Windows permits every startup mechanism.</summary>
public sealed record StartupEntry(string Id, string Name, string Command, string Location,
    bool IsEnabled, bool CanDisable, bool CanRestore, string Explanation, Guid? BackupId)
{
    public bool IsNotice { get; init; }
}

public sealed record StartupActionResult(bool Changed, bool Succeeded, string Message);

internal sealed record StartupBackup(Guid Id, string ValueName, string Command,
    RegistryValueKind Kind, string OwnerSid, DateTimeOffset SavedAt, string Fingerprint)
{
    internal static string Hash(string valueName, RegistryValueKind kind, string command) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{valueName.ToUpperInvariant()}\0{(int)kind}\0{command}")));
}

internal sealed record StartupBackupState(IReadOnlyList<StartupBackup> Backups);

internal sealed record RegistryStartupValue(string Name, RegistryValueKind Kind, string? Command, string? Problem, bool IsNotice = false)
{
    internal string Fingerprint => StartupBackup.Hash(Name, Kind, Command ?? string.Empty);
}
