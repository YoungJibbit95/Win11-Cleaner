using System.ComponentModel;
using System.Security.Principal;
using Microsoft.Win32;
using Win11Cleaner.Core.Persistence;

namespace Win11Cleaner.Windows.Startup;

/// <summary>
/// Reads Run registrations and reversibly removes a small catalog of user-owned entries.
/// Every mutation uses a native registry transaction and a previously durable original.
/// Commands are never executed. Machine, unknown, security and packaged entries remain read-only.
/// </summary>
public sealed class StartupService
{
    private readonly string runPath;
    private readonly bool includeMachineEntries;
    private readonly StartupPolicy policy;
    private readonly string ownerSid;
    private readonly AtomicLocalStore<StartupBackupState> store;
    private readonly SemaphoreSlim gate = new(1, 1);

    public StartupService(string trustedStateDirectory)
        : this(trustedStateDirectory, StartupRegistry.RunPath, StartupPolicy.CreateDefault(), true) { }

    internal StartupService(string trustedStateDirectory, string registrySubkey, StartupPolicy policy,
        bool includeMachineEntries = false)
    {
        if (registrySubkey != StartupRegistry.RunPath
            && !registrySubkey.StartsWith(@"Software\Win11Cleaner.Tests\", StringComparison.Ordinal))
            throw new ArgumentException("Der Registrierungspfad gehört nicht zum festen Autostartbereich.", nameof(registrySubkey));
        runPath = registrySubkey;
        this.policy = policy;
        this.includeMachineEntries = includeMachineEntries;
        using var identity = WindowsIdentity.GetCurrent();
        ownerSid = identity.User?.Value ?? throw new InvalidOperationException("Das aktuelle Benutzerkonto konnte nicht geprüft werden.");
        store = new AtomicLocalStore<StartupBackupState>(trustedStateDirectory, "startup-backups.json",
            () => new StartupBackupState([]), ValidateState);
    }

    public async Task<IReadOnlyList<StartupEntry>> GetEntriesAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var state = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            return await Task.Run(() => BuildEntries(state, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task<StartupActionResult> DisableAsync(StartupEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.Id.StartsWith("user:", StringComparison.Ordinal) || !entry.CanDisable || !entry.IsEnabled)
            return new(false, false, "Dieser Eintrag kann hier nicht geändert werden.");
        var name = entry.Id[5..];
        if (!policy.TryMatch(name, entry.Command, validateFile: true, out var displayName, out var explanation))
            return new(false, false, explanation);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var changed = false;
        var backupPersisted = false;
        try
        {
            var state = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var fingerprint = StartupBackup.Hash(name, RegistryValueKind.String, entry.Command);
            var prior = state.Backups.SingleOrDefault(backup => backup.ValueName.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (prior is not null && prior.Fingerprint != fingerprint)
                return new(false, false, "Eine ältere Sicherung widerspricht dem aktuellen Eintrag. Bitte die Windows-Einstellungen verwenden.");
            var backup = prior ?? new StartupBackup(Guid.NewGuid(), name, entry.Command, RegistryValueKind.String,
                ownerSid, DateTimeOffset.UtcNow, fingerprint);
            var pending = new StartupBackupState(state.Backups.Where(item => item.Id != backup.Id).Append(backup).ToArray());
            await store.SaveAsync(pending, cancellationToken).ConfigureAwait(false);
            backupPersisted = true;
            cancellationToken.ThrowIfCancellationRequested();
            changed = await Task.Run(() => StartupRegistry.Transact(runPath, key =>
            {
                var current = StartupRegistry.Read(key, name);
                if (current is null || current.Kind != RegistryValueKind.String || current.Fingerprint != fingerprint)
                    return false;
                if (!policy.TryMatch(name, current.Command, validateFile: true, out _, out _)) return false;
                key.DeleteValue(name, throwOnMissingValue: true);
                return true;
            }, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (!changed)
                return new(false, false, "Der Eintrag hat sich seit der Anzeige geändert. Es wurde nichts entfernt; bitte neu laden.");
            if (ReadCurrent(name) is not null)
                return new(true, false, "Ein anderes Programm hat den Eintrag wieder gesetzt. Die Sicherung bleibt erhalten; bitte neu laden.");
            return new(true, true, $"Autostarteintrag für {displayName} entfernt. Die Sicherung steht zur Wiederherstellung bereit.");
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException)
        {
            if (!backupPersisted)
                return new(false, false, "Die Sicherung konnte nicht gespeichert werden. Der Autostarteintrag wurde nicht geändert.");
            return new(changed, false, changed
                ? "Windows hat die Änderung ausgeführt, der aktuelle Zustand konnte aber nicht bestätigt werden. Die Sicherung bleibt erhalten."
                : "Windows konnte die atomare Autostartänderung nicht durchführen. Es gibt keinen unsicheren Ersatzversuch; die Sicherung bleibt erhalten.");
        }
        finally { gate.Release(); }
    }

    public async Task<StartupActionResult> RestoreAsync(StartupEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (entry.BackupId is not Guid id || entry.IsNotice)
            return new(false, false, "Für diesen Eintrag ist keine Sicherung vorhanden.");
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var changed = false;
        try
        {
            var state = await store.LoadAsync(cancellationToken).ConfigureAwait(false);
            var backup = state.Backups.SingleOrDefault(candidate => candidate.Id == id);
            if (backup is null) return new(false, false, "Die Sicherung ist nicht mehr vorhanden. Bitte neu laden.");
            if (entry.Id != $"backup:{id:D}" && entry.Id != $"user:{backup.ValueName}")
                return new(false, false, "Die Auswahl passt nicht zur Sicherung.");
            if (!policy.TryMatch(backup.ValueName, backup.Command, validateFile: true, out var displayName, out var explanation))
                return new(false, false, explanation);

            var alreadyPresent = false;
            changed = await Task.Run(() => StartupRegistry.Transact(runPath, key =>
            {
                var current = StartupRegistry.Read(key, backup.ValueName);
                if (current is not null)
                {
                    alreadyPresent = current.Kind == backup.Kind && current.Fingerprint == backup.Fingerprint;
                    return false;
                }
                if (!policy.TryMatch(backup.ValueName, backup.Command, validateFile: true, out _, out _)) return false;
                key.SetValue(backup.ValueName, backup.Command, backup.Kind);
                return true;
            }, cancellationToken), cancellationToken).ConfigureAwait(false);
            if (!changed && !alreadyPresent)
                return new(false, false, "Ein anderer Eintrag ist vorhanden oder die Anwendung hat sich geändert. Es wurde nichts überschrieben.");
            var restored = ReadCurrent(backup.ValueName);
            if (restored is null || restored.Kind != backup.Kind || restored.Fingerprint != backup.Fingerprint)
                return new(changed, false, "Der Eintrag wurde erneut verändert. Die Sicherung bleibt erhalten; bitte neu laden.");

            // After commit, finish recovery bookkeeping even if the original UI request was cancelled.
            await store.SaveAsync(new StartupBackupState(state.Backups.Where(item => item.Id != id).ToArray()),
                CancellationToken.None).ConfigureAwait(false);
            return new(changed, true, changed ? $"Autostarteintrag für {displayName} wiederhergestellt."
                : "Der ursprüngliche Eintrag ist bereits vorhanden. Die Sicherung ist abgeschlossen.");
        }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return new(changed, false, changed
                ? "Der Autostarteintrag wurde wiederhergestellt. Die Sicherung konnte noch nicht abgeschlossen werden; bitte neu laden."
                : "Die Wiederherstellung wurde nicht bestätigt. Bestehende Einträge werden nicht überschrieben; die Sicherung bleibt erhalten.");
        }
        finally { gate.Release(); }
    }

    private IReadOnlyList<StartupEntry> BuildEntries(StartupBackupState state, CancellationToken cancellationToken)
    {
        var result = new List<StartupEntry>();
        var currentValues = StartupRegistry.Enumerate(RegistryHive.CurrentUser, RegistryView.Registry64, runPath);
        foreach (var value in currentValues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (value.IsNotice) { result.Add(Notice("user", value.Problem!)); continue; }
            var matchesPolicy = policy.TryMatch(value.Name, value.Command, validateFile: true, out var displayName, out var explanation);
            var allowed = value.Kind == RegistryValueKind.String && matchesPolicy;
            var backup = state.Backups.SingleOrDefault(item => item.ValueName.Equals(value.Name, StringComparison.OrdinalIgnoreCase));
            if (backup is not null && backup.Fingerprint != value.Fingerprint)
            {
                allowed = false;
                explanation = "Seit der Sicherung geändert. Der vorhandene Eintrag bleibt erhalten; bitte die Windows-Einstellungen verwenden.";
            }
            else if (backup is not null)
                explanation = "Der ursprüngliche Eintrag ist vorhanden. Die passende Sicherung kann ohne Änderung des Autostarts abgeschlossen werden.";
            var canFinishBackup = backup is not null && backup.Fingerprint == value.Fingerprint && allowed;
            result.Add(new StartupEntry($"user:{value.Name}", displayName, value.Command ?? "Nicht unterstützter Werttyp",
                "Dein Benutzerkonto", true, allowed, canFinishBackup, value.Problem ?? explanation, backup?.Id));
        }
        foreach (var backup in state.Backups)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (currentValues.Any(value => value.Name.Equals(backup.ValueName, StringComparison.OrdinalIgnoreCase))) continue;
            var current = ReadCurrent(backup.ValueName);
            if (current is not null)
            {
                result.Add(new StartupEntry($"user:{current.Name}", backup.ValueName, current.Command ?? "Nicht unterstützter Werttyp",
                    "Dein Benutzerkonto", true, false, false,
                    "Dieser gesicherte Eintrag wurde außerhalb der begrenzten Liste gezielt geprüft und ist vorhanden. Bitte neu laden oder Windows verwenden.", backup.Id));
                continue;
            }
            var allowed = policy.TryMatch(backup.ValueName, backup.Command, validateFile: true, out var displayName, out var explanation);
            result.Add(new StartupEntry($"backup:{backup.Id:D}", displayName, backup.Command,
                "Dein Benutzerkonto · Sicherung", false, false, allowed,
                allowed ? "Der Run-Eintrag ist nicht vorhanden. Sein gesicherter Originalwert kann wiederhergestellt werden." : explanation, backup.Id));
        }
        if (includeMachineEntries)
        {
            AppendMachineEntries(result, RegistryView.Registry64, "64 Bit", cancellationToken);
            if (Environment.Is64BitOperatingSystem) AppendMachineEntries(result, RegistryView.Registry32, "32 Bit", cancellationToken);
        }
        return result.OrderBy(entry => entry.IsNotice).ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    private static StartupEntry Notice(string scope, string message, string title = "Anzeige begrenzt") =>
        new($"notice:{scope}", title, string.Empty, "Information", false, false, false, message, null) { IsNotice = true };

    private static void AppendMachineEntries(List<StartupEntry> result, RegistryView view, string label, CancellationToken token)
    {
        IReadOnlyList<RegistryStartupValue> values;
        try { values = StartupRegistry.Enumerate(RegistryHive.LocalMachine, view, StartupRegistry.RunPath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            result.Add(Notice($"machine{label}", $"Die systemweiten Einträge ({label}) sind nicht zugänglich. Benutzereinträge bleiben verfügbar.", "Nicht zugänglich"));
            return;
        }
        foreach (var value in values)
        {
            token.ThrowIfCancellationRequested();
            if (value.IsNotice) { result.Add(Notice($"machine{label}", value.Problem!)); continue; }
            result.Add(new StartupEntry($"machine{label}:{value.Name}", value.Name, value.Command ?? "Nicht unterstützter Werttyp",
                $"Alle Benutzer · {label}", true, false, false,
                "Dieser systemweite Eintrag wird nur angezeigt. Änderungen sind über die Windows-Einstellungen möglich.", null));
        }
    }

    private RegistryStartupValue? ReadCurrent(string name)
    {
        using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
        using var key = root.OpenSubKey(runPath, writable: false);
        return key is null ? null : StartupRegistry.Read(key, name);
    }

    private StartupBackupState ValidateState(StartupBackupState state)
    {
        if (state.Backups is null || state.Backups.Count > 32)
            throw new InvalidDataException("Die Autostartsicherung ist ungültig oder zu groß.");
        var ids = new HashSet<Guid>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var snapshots = new List<StartupBackup>();
        foreach (var backup in state.Backups)
        {
            if (backup is null || backup.Id == Guid.Empty || !ids.Add(backup.Id)
                || string.IsNullOrEmpty(backup.ValueName) || !names.Add(backup.ValueName)
                || backup.Kind != RegistryValueKind.String || backup.OwnerSid != ownerSid
                || backup.SavedAt == default || backup.SavedAt.Offset != TimeSpan.Zero
                || !policy.TryMatch(backup.ValueName, backup.Command, validateFile: false, out _, out _)
                || backup.Fingerprint != StartupBackup.Hash(backup.ValueName, backup.Kind, backup.Command))
                throw new InvalidDataException("Die Autostartsicherung passt nicht zum Benutzerkonto oder zum geprüften Anwendungskatalog.");
            snapshots.Add(backup);
        }
        return new StartupBackupState(snapshots.AsReadOnly());
    }
}
