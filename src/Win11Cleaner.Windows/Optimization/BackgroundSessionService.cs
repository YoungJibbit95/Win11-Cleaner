using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Win11Cleaner.Windows.Optimization;

/// <summary>
/// Temporary, explicitly selected background hints. No process termination, memory
/// trimming, power-plan changes, elevation, fan control or automatic application to new PIDs.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class BackgroundSessionService
{
    private const int MaximumChanges = 32;
    private readonly IBackgroundStateStore _store;
    private readonly SupportedBackgroundApps _policy;
    private readonly TimeProvider _clock;
    private readonly Func<int> _foregroundPid;
    private readonly string _userSid;
    private readonly int _sessionId;
    private readonly object _owner = new();
    private IReadOnlyList<BackgroundChange> _changes = Array.Empty<BackgroundChange>();
    private BackgroundPlan? _latestPlan;
    private bool _loaded;
    private int _busy;
    private int _activeCount;

    public BackgroundSessionService(IBackgroundStateStore store)
        : this(store, new SupportedBackgroundApps(), TimeProvider.System, NativeProcessApi.ForegroundPid) { }

    internal BackgroundSessionService(IBackgroundStateStore store, SupportedBackgroundApps policy,
        TimeProvider clock, Func<int> foregroundPid)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store; _policy = policy; _clock = clock; _foregroundPid = foregroundPid;
        using var identity = WindowsIdentity.GetCurrent();
        _userSid = identity.User?.Value ?? throw new InvalidOperationException("Benutzerkonto nicht verfügbar.");
        using var current = Process.GetCurrentProcess();
        _sessionId = current.SessionId;
    }

    public int ActiveCount => Volatile.Read(ref _activeCount);
    public bool HasActiveChanges => ActiveCount > 0;

    /// <summary>Reusable validation for the fixed-file state store; never accepts arbitrary workloads.</summary>
    public static IReadOnlyList<BackgroundChange> ValidateChanges(IReadOnlyList<BackgroundChange> changes)
    {
        using var identity = WindowsIdentity.GetCurrent();
        using var current = Process.GetCurrentProcess();
        return Validate(changes, new SupportedBackgroundApps(), identity.User?.Value ?? string.Empty, current.SessionId);
    }

    public async Task<IReadOnlyList<BackgroundCandidate>> InspectAsync(CancellationToken cancellationToken = default)
    {
        Enter();
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            return await Task.Run(() => Inspect(cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally { Exit(); }
    }

    public async Task<BackgroundPlan> PrepareAsync(BackgroundProfile profile,
        IEnumerable<BackgroundCandidate> selectedCandidates, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedCandidates);
        if (!Enum.IsDefined(profile)) throw new ArgumentOutOfRangeException(nameof(profile));
        Enter();
        try
        {
            _latestPlan = null;
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            var selected = selectedCandidates.Take(MaximumChanges + 1).ToArray();
            if (selected.Length is 0 or > MaximumChanges || selected.Any(candidate => candidate is null) ||
                selected.Select(candidate => (candidate.Pid, candidate.StartTimeUtc)).Distinct().Count() != selected.Length)
                throw new InvalidOperationException("Bitte 1 bis 32 unterschiedliche unterstützte Prozesse auswählen.");
            var plan = await Task.Run(() => Prepare(profile, selected, cancellationToken), cancellationToken).ConfigureAwait(false);
            _latestPlan = plan;
            return plan;
        }
        finally { Exit(); }
    }

    public async Task<BackgroundOperationResult> ApplyAsync(BackgroundPlan plan, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        Enter();
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            if (!ReferenceEquals(plan.Owner, _owner) || !ReferenceEquals(plan, _latestPlan) || plan.IsConsumed ||
                plan.PreparedCount == 0 || plan.PreparedCount + _changes.Count > MaximumChanges || !Fresh(plan))
                throw new InvalidOperationException("Die Vorschau ist ungültig, abgelaufen oder bereits verwendet. Bitte erneut prüfen.");
            if (!plan.TryConsume()) throw new InvalidOperationException("Diese Vorschau wurde bereits verwendet.");
            return await Task.Run(() => ApplyAsyncCore(plan, cancellationToken)).ConfigureAwait(false);
        }
        finally { Exit(); }
    }

    public Task<BackgroundOperationResult> RestoreAllAsync(CancellationToken cancellationToken = default)
        => RestoreAsync(onlyForeground: false, cancellationToken);

    public Task<BackgroundOperationResult> RecoverAsync(CancellationToken cancellationToken = default)
        => RestoreAsync(onlyForeground: false, cancellationToken);

    /// <summary>Call every two seconds while changes are active, also when the main window is minimized.</summary>
    public Task<BackgroundOperationResult> RestoreForegroundAsync(CancellationToken cancellationToken = default)
        => RestoreAsync(onlyForeground: true, cancellationToken);

    private IReadOnlyList<BackgroundCandidate> Inspect(CancellationToken cancellationToken)
    {
        var candidates = new List<BackgroundCandidate>();
        var foreground = ReadForeground();
        var processes = Process.GetProcesses();
        foreach (var process in processes)
        {
            using (process)
            {
                // Dispose every entry even if cancellation arrives or the display cap is reached.
                if (cancellationToken.IsCancellationRequested || candidates.Count >= MaximumChanges) continue;
                try
                {
                    if (!_policy.MatchesProcessName(process.ProcessName)) continue;
                    using var controlled = ProcessControl.TryOpen(process.Id, false, out _);
                    if (controlled is null || _policy.NameFor(controlled.ExecutablePath) is not { } name) continue;
                    var eligible = Eligible(controlled, foreground, out var reason);
                    if (eligible && _changes.Any(change => change.Pid == controlled.Pid && change.StartTimeUtc == controlled.StartTimeUtc))
                    {
                        eligible = false; reason = "Bereits in einem aktiven Profil. Zuerst wiederherstellen.";
                    }
                    if (eligible)
                    {
                        try
                        {
                            var settings = controlled.ReadSettings();
                            eligible = IsOrdinaryPriority(settings.Priority);
                            reason = eligible ? "Unterstützte Hintergrundanwendung" : "Die vorhandene CPU-Priorität wird nicht verändert.";
                        }
                        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
                        { eligible = false; reason = "EcoQoS oder Prozesspriorität sind nicht verfügbar."; }
                    }
                    candidates.Add(new(controlled.Pid, controlled.StartTimeUtc, name, controlled.ExecutablePath, eligible, reason));
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return candidates.OrderBy(candidate => candidate.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(candidate => candidate.Pid).ToArray();
    }

    private BackgroundPlan Prepare(BackgroundProfile profile, IReadOnlyList<BackgroundCandidate> selected,
        CancellationToken cancellationToken)
    {
        var prepared = new List<BackgroundChange>();
        var skipped = new List<BackgroundProcessResult>();
        foreach (var candidate in selected)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var controlled = ProcessControl.TryOpen(candidate.Pid, true, out var reason);
            if (controlled is null || controlled.StartTimeUtc != candidate.StartTimeUtc ||
                !string.Equals(controlled.ExecutablePath, candidate.ExecutablePath, StringComparison.OrdinalIgnoreCase))
            {
                skipped.Add(Row(candidate.Pid, candidate.Name, BackgroundResultStatus.Skipped, "Prozess wurde beendet oder ersetzt."));
                continue;
            }
            if (!Eligible(controlled, ReadForeground(), out reason) ||
                _changes.Any(change => change.Pid == candidate.Pid && change.StartTimeUtc == candidate.StartTimeUtc))
            {
                skipped.Add(Row(candidate.Pid, candidate.Name, BackgroundResultStatus.Skipped,
                    string.IsNullOrEmpty(reason) ? "Prozess hat bereits ein aktives Profil." : reason));
                continue;
            }
            try
            {
                var original = controlled.ReadSettings();
                if (!IsOrdinaryPriority(original.Priority))
                {
                    skipped.Add(Row(candidate.Pid, candidate.Name, BackgroundResultStatus.Skipped, "Die vorhandene CPU-Priorität bleibt unverändert."));
                    continue;
                }
                var priority = profile == BackgroundProfile.Gaming && original.Priority == NativeProcessApi.NormalPriority
                    ? NativeProcessApi.BelowNormalPriority : original.Priority;
                var controlMask = original.ControlMask | NativeProcessApi.ExecutionSpeed;
                var stateMask = original.StateMask | NativeProcessApi.ExecutionSpeed;
                var change = new BackgroundChange(Guid.NewGuid(), controlled.Pid, controlled.StartTimeUtc,
                    _policy.NameFor(controlled.ExecutablePath)!, controlled.ExecutablePath, controlled.UserSid,
                    controlled.SessionId, profile, original.Priority, original.ControlMask, original.StateMask,
                    priority, controlMask, stateMask, priority != original.Priority,
                    controlMask != original.ControlMask || stateMask != original.StateMask, _clock.GetUtcNow());
                if (!change.ChangesEco && !change.ChangesPriority)
                    skipped.Add(Row(candidate.Pid, candidate.Name, BackgroundResultStatus.Skipped, "Die gewünschten Einstellungen sind bereits aktiv."));
                else prepared.Add(change);
            }
            catch (Exception error) when (error is Win32Exception or InvalidOperationException)
            { skipped.Add(Row(candidate.Pid, candidate.Name, BackgroundResultStatus.Skipped, "Die Einstellungen konnten nicht gelesen werden.")); }
        }
        Validate(prepared, _policy, _userSid, _sessionId);
        return new(_owner, profile, _clock.GetUtcNow(), _clock.GetTimestamp(), prepared, skipped);
    }

    private async Task<BackgroundOperationResult> ApplyAsyncCore(BackgroundPlan plan, CancellationToken cancellationToken)
    {
        var results = new List<BackgroundProcessResult>(plan.Skipped);
        foreach (var change in plan.Changes)
        {
            if (cancellationToken.IsCancellationRequested || !Fresh(plan))
            {
                results.Add(Row(change.Pid, change.Name, BackgroundResultStatus.Skipped,
                    "Anwendung abgebrochen oder Vorschau abgelaufen. Dieser Prozess wurde nicht verändert."));
                continue;
            }
            var nativeChanged = false;
            var intentSaved = false;
            try
            {
                Validate([change], _policy, _userSid, _sessionId);
                using var controlled = ProcessControl.TryOpen(change.Pid, true, out var reason);
                if (controlled is null || !SameProcess(controlled, change) || !Eligible(controlled, ReadForeground(), out reason))
                {
                    results.Add(Row(change.Pid, change.Name, BackgroundResultStatus.Skipped,
                        string.IsNullOrWhiteSpace(reason) ? "Prozess wurde beendet oder ersetzt." : reason));
                    continue;
                }
                if (controlled.ReadSettings() != Original(change))
                {
                    results.Add(Row(change.Pid, change.Name, BackgroundResultStatus.ExternalChange,
                        "Einstellungen wurden seit der Vorschau verändert und bleiben erhalten."));
                    continue;
                }
                // Complete this durable write before the first mutation. Once begun it
                // is intentionally not canceled halfway through the persistence boundary.
                await SaveAsync(_changes.Append(change).ToArray()).ConfigureAwait(false);
                intentSaved = true;
                if (cancellationToken.IsCancellationRequested || !Fresh(plan) ||
                    !Eligible(controlled, ReadForeground(), out reason) || controlled.ReadSettings() != Original(change))
                {
                    await RemoveAsync(change).ConfigureAwait(false);
                    results.Add(Row(change.Pid, change.Name, BackgroundResultStatus.Skipped,
                        "Abgebrochen, im Vordergrund oder inzwischen verändert. Keine Einstellung angewendet."));
                    continue;
                }
                if (change.ChangesEco)
                {
                    controlled.SetPower(change.AppliedControlMask, change.AppliedStateMask);
                    nativeChanged = true;
                }
                if (change.ChangesPriority)
                {
                    // Recheck the priority independently after EcoQoS. Never overwrite
                    // an unrelated priority change made while the intent was persisted.
                    if (controlled.ReadSettings().Priority != change.OriginalPriorityClass)
                        throw new InvalidOperationException("Die Priorität wurde zwischenzeitlich verändert.");
                    controlled.SetPriority(change.AppliedPriorityClass);
                    nativeChanged = true;
                }
                var applied = controlled.ReadSettings();
                if (applied.Priority != change.AppliedPriorityClass ||
                    (applied.ControlMask & 1) != (change.AppliedControlMask & 1) ||
                    (applied.StateMask & 1) != (change.AppliedStateMask & 1))
                    throw new InvalidOperationException("Die Änderung konnte nicht bestätigt werden.");
                results.Add(Row(change.Pid, change.Name, BackgroundResultStatus.Applied,
                    "Profil angewendet. Bei Vordergrundnutzung wird es automatisch zurückgenommen.", nativeChanged));
            }
            catch (Exception error)
            {
                if (intentSaved && nativeChanged)
                {
                    var rollback = await RestoreOneAsync(change).ConfigureAwait(false);
                    results.Add(Row(change.Pid, change.Name, BackgroundResultStatus.Failed,
                        $"Profil nur teilweise anwendbar ({error.GetType().Name}). {rollback.Message}",
                        nativeChanged, rollback.NativeRestored));
                }
                else
                {
                    if (intentSaved)
                    {
                        try { await RemoveAsync(change).ConfigureAwait(false); }
                        catch (Exception) { }
                    }
                    results.Add(Row(change.Pid, change.Name, BackgroundResultStatus.Failed,
                        $"Profil nicht angewendet ({error.GetType().Name}). Eine offene Sicherung wird bei der Wiederherstellung geprüft."));
                }
            }
        }
        return Result(results);
    }

    private async Task<BackgroundOperationResult> RestoreAsync(bool onlyForeground, CancellationToken cancellationToken)
    {
        Enter();
        try
        {
            await EnsureLoadedAsync(cancellationToken).ConfigureAwait(false);
            return await Task.Run(async () =>
            {
                var results = new List<BackgroundProcessResult>();
                var foreground = onlyForeground ? ReadForeground() : default;
                foreach (var change in _changes.ToArray())
                {
                    if (cancellationToken.IsCancellationRequested) break;
                    if (onlyForeground && !foreground.Unknown && foreground.Pid != change.Pid &&
                        !string.Equals(foreground.AppName, change.Name, StringComparison.Ordinal))
                    {
                        // Also release stale recovery entries after their exact process ends.
                        using var probe = ProcessControl.TryOpen(change.Pid, false, out _);
                        if (probe is not null && SameProcess(probe, change)) continue;
                    }
                    results.Add(await RestoreOneAsync(change).ConfigureAwait(false));
                }
                return Result(results);
            }).ConfigureAwait(false);
        }
        finally { Exit(); }
    }

    private async Task<BackgroundProcessResult> RestoreOneAsync(BackgroundChange change)
    {
        var restored = false;
        var external = false;
        var failure = false;
        try
        {
            Validate([change], _policy, _userSid, _sessionId);
            if (change.SessionId != _sessionId)
            {
                using var previousSession = ProcessControl.TryOpen(change.Pid, false, out _);
                if ((previousSession is not null && SameProcess(previousSession, change)) ||
                    (previousSession is null && ProcessMayStillExist(change.Pid)))
                    return Row(change.Pid, change.Name, BackgroundResultStatus.Failed,
                        "Der ursprüngliche Prozess läuft möglicherweise noch in einer anderen Anmeldesitzung. Die Wiederherstellung bleibt vorgemerkt.");
                await RemoveAsync(change).ConfigureAwait(false);
                return Row(change.Pid, change.Name, BackgroundResultStatus.Ended,
                    "Die ursprüngliche Prozessinstanz aus einer früheren Anmeldesitzung läuft nicht mehr. Kein Prozess wurde verändert.");
            }
            using var controlled = ProcessControl.TryOpen(change.Pid, true, out _);
            if (controlled is null)
            {
                using var query = ProcessControl.TryOpen(change.Pid, false, out _);
                if ((query is not null && SameProcess(query, change)) ||
                    (query is null && ProcessMayStillExist(change.Pid)))
                    return Row(change.Pid, change.Name, BackgroundResultStatus.Failed,
                        "Prozess läuft, aber Schreibzugriff fehlt. Die Wiederherstellung bleibt vorgemerkt.");
                // An unavailable PID is not permission to act on a later process reusing it.
                await RemoveAsync(change).ConfigureAwait(false);
                return Row(change.Pid, change.Name, BackgroundResultStatus.Ended, "Prozess beendet oder ersetzt. Kein anderer Prozess wurde verändert.");
            }
            if (!SameProcess(controlled, change))
            {
                await RemoveAsync(change).ConfigureAwait(false);
                return Row(change.Pid, change.Name, BackgroundResultStatus.Ended, "Die ursprüngliche Prozessinstanz läuft nicht mehr.");
            }
            if (!EligibleIdentity(controlled, out var reason))
                return Row(change.Pid, change.Name, BackgroundResultStatus.Failed,
                    "Wiederherstellung bleibt vorgemerkt: " + reason);

            if (change.ChangesEco)
            {
                try
                {
                    var current = controlled.ReadSettings();
                    var originalBits = (change.OriginalControlMask & 1, change.OriginalStateMask & 1);
                    var currentBits = (current.ControlMask & 1, current.StateMask & 1);
                    if (currentBits == (change.AppliedControlMask & 1, change.AppliedStateMask & 1))
                    {
                        // Preserve unrelated flags, including timer-resolution policy.
                        controlled.SetPower((current.ControlMask & ~1u) | originalBits.Item1,
                            (current.StateMask & ~1u) | originalBits.Item2);
                        var after = controlled.ReadSettings();
                        if ((after.ControlMask & 1, after.StateMask & 1) != originalBits) failure = true;
                        else restored = true;
                    }
                    else if (currentBits != originalBits) external = true;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { failure = true; }
            }
            if (change.ChangesPriority)
            {
                try
                {
                    // Win32 has no atomic CAS here: compare immediately before restoring.
                    var current = controlled.ReadSettings();
                    if (current.Priority == change.AppliedPriorityClass)
                    {
                        controlled.SetPriority(change.OriginalPriorityClass);
                        if (controlled.ReadSettings().Priority != change.OriginalPriorityClass) failure = true;
                        else restored = true;
                    }
                    else if (current.Priority != change.OriginalPriorityClass) external = true;
                }
                catch (Exception error) when (error is Win32Exception or InvalidOperationException) { failure = true; }
            }
            if (failure)
                return Row(change.Pid, change.Name, BackgroundResultStatus.Failed,
                    "Nicht alle eigenen Änderungen konnten zurückgenommen werden. Die Sicherung bleibt für einen erneuten Versuch erhalten.", nativeRestored: restored);
            await RemoveAsync(change).ConfigureAwait(false);
            return Row(change.Pid, change.Name, external ? BackgroundResultStatus.ExternalChange : BackgroundResultStatus.Restored,
                external ? "Eigene unveränderte Einstellungen zurückgenommen; zwischenzeitliche fremde Änderungen erhalten."
                    : "Ursprüngliche Einstellungen wiederhergestellt oder bereits unverändert vorhanden.", nativeRestored: restored);
        }
        catch (Exception error)
        {
            return Row(change.Pid, change.Name, BackgroundResultStatus.Failed,
                restored ? $"Einstellungen zurückgenommen; Sicherung konnte nicht abgeschlossen werden ({error.GetType().Name})."
                    : $"Wiederherstellung bleibt vorgemerkt ({error.GetType().Name}).", nativeRestored: restored);
        }
    }

    private bool Eligible(ProcessControl process, ForegroundState foreground, out string reason)
    {
        if (!EligibleIdentity(process, out reason)) return false;
        if (foreground.Unknown || foreground.Pid == process.Pid ||
            string.Equals(foreground.AppName, _policy.NameFor(process.ExecutablePath), StringComparison.Ordinal))
        {
            reason = "Diese Anwendung ist im Vordergrund oder der Vordergrund konnte nicht sicher geprüft werden.";
            return false;
        }
        return true;
    }

    private bool EligibleIdentity(ProcessControl process, out string reason)
    {
        reason = string.Empty;
        if (process.Pid <= 4 || process.Pid == Environment.ProcessId || !process.IsAlive ||
            process.UserSid != _userSid || process.SessionId != _sessionId || process.IsProtected ||
            (!_policy.IsControlledTestPolicy && (process.IsElevated || process.SessionId == 0)))
        {
            reason = "Nur ungeschützte Anwendungen des eigenen Benutzerkontos und der eigenen Sitzung werden unterstützt.";
            return false;
        }
        return _policy.IsSafeImage(process.ExecutablePath, out reason);
    }

    private ForegroundState ReadForeground()
    {
        var pid = _foregroundPid();
        if (pid == 0) return new(0, null, false);
        using var process = ProcessControl.TryOpen(pid, false, out _);
        return process is null ? new(pid, null, true) : new(pid, _policy.NameFor(process.ExecutablePath), false);
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_loaded) return;
        _changes = Validate(await _store.ReadAsync(cancellationToken).ConfigureAwait(false), _policy, _userSid, _sessionId);
        Volatile.Write(ref _activeCount, _changes.Count);
        _loaded = true;
    }

    private async Task SaveAsync(IReadOnlyList<BackgroundChange> next)
    {
        var snapshot = Validate(next, _policy, _userSid, _sessionId);
        await _store.WriteAsync(snapshot, CancellationToken.None).ConfigureAwait(false);
        _changes = snapshot;
        Volatile.Write(ref _activeCount, snapshot.Count);
    }

    private Task RemoveAsync(BackgroundChange change) => SaveAsync(_changes.Where(item => item.Id != change.Id).ToArray());

    private static IReadOnlyList<BackgroundChange> Validate(IReadOnlyList<BackgroundChange> changes,
        SupportedBackgroundApps policy, string sid, int session)
    {
        if (changes is null || changes.Count > MaximumChanges)
            throw new InvalidDataException("Zu viele oder fehlende Profil-Sicherungen.");
        var ids = new HashSet<Guid>();
        var processes = new HashSet<(int, DateTime)>();
        foreach (var change in changes)
        {
            if (change is null || change.Id == Guid.Empty || !ids.Add(change.Id) ||
                change.Pid <= 4 ||
                !processes.Add((change.Pid, change.StartTimeUtc)) || change.StartTimeUtc.Kind != DateTimeKind.Utc ||
                change.StartTimeUtc < DateTime.UnixEpoch || change.CreatedAt.UtcDateTime < change.StartTimeUtc ||
                change.UserSid != sid || change.SessionId < 0 || change.SessionId > 1_000_000 ||
                (!policy.IsControlledTestPolicy && change.SessionId == 0) ||
                string.IsNullOrWhiteSpace(change.ExecutablePath) || change.ExecutablePath.Length > 32767 ||
                policy.NameFor(change.ExecutablePath) is not { } name || change.Name != name ||
                !Enum.IsDefined(change.Profile) || !IsOrdinaryPriority(change.OriginalPriorityClass) ||
                (change.OriginalControlMask & ~NativeProcessApi.KnownPowerFlags) != 0 ||
                (change.OriginalStateMask & ~NativeProcessApi.KnownPowerFlags) != 0)
                throw new InvalidDataException("Ungültige oder nicht zum Benutzer passende Profil-Sicherung.");

            var expectedPriority = change.Profile == BackgroundProfile.Gaming && change.OriginalPriorityClass == NativeProcessApi.NormalPriority
                ? NativeProcessApi.BelowNormalPriority : change.OriginalPriorityClass;
            if (change.AppliedPriorityClass != expectedPriority ||
                change.AppliedControlMask != (change.OriginalControlMask | 1u) ||
                change.AppliedStateMask != (change.OriginalStateMask | 1u) ||
                change.ChangesPriority != (expectedPriority != change.OriginalPriorityClass) ||
                change.ChangesEco != (change.AppliedControlMask != change.OriginalControlMask || change.AppliedStateMask != change.OriginalStateMask) ||
                (!change.ChangesPriority && !change.ChangesEco))
                throw new InvalidDataException("Die Sicherung beschreibt keine erlaubte Profiländerung.");
        }
        return Array.AsReadOnly(changes.ToArray());
    }

    private bool Fresh(BackgroundPlan plan)
    {
        var now = _clock.GetUtcNow();
        var elapsed = _clock.GetElapsedTime(plan.Timestamp, _clock.GetTimestamp());
        return now >= plan.CreatedAt && now < plan.ExpiresAt && elapsed >= TimeSpan.Zero && elapsed < TimeSpan.FromMinutes(2);
    }

    private static bool SameProcess(ProcessControl process, BackgroundChange change)
        => process.Pid == change.Pid && process.StartTimeUtc == change.StartTimeUtc && process.UserSid == change.UserSid &&
           process.SessionId == change.SessionId && string.Equals(process.ExecutablePath, change.ExecutablePath, StringComparison.OrdinalIgnoreCase);
    private static bool ProcessMayStillExist(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return true; }
        catch (ArgumentException) { return false; }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException) { return true; }
    }
    private static bool IsOrdinaryPriority(uint value) => value is NativeProcessApi.NormalPriority or NativeProcessApi.BelowNormalPriority or NativeProcessApi.IdlePriority;
    private static ProcessSettings Original(BackgroundChange change) => new(change.OriginalPriorityClass, change.OriginalControlMask, change.OriginalStateMask);
    private BackgroundOperationResult Result(IEnumerable<BackgroundProcessResult> results) => new(Guid.NewGuid(), _clock.GetUtcNow(), Array.AsReadOnly(results.ToArray()), ActiveCount);
    private static BackgroundProcessResult Row(int pid, string name, BackgroundResultStatus status, string message,
        bool nativeChanged = false, bool nativeRestored = false) => new(pid, name, status, message, nativeChanged, nativeRestored);
    private void Enter()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("Ein Profilvorgang läuft bereits. Bitte kurz warten.");
    }
    private void Exit() => Volatile.Write(ref _busy, 0);
    private readonly record struct ForegroundState(int Pid, string? AppName, bool Unknown);
}
