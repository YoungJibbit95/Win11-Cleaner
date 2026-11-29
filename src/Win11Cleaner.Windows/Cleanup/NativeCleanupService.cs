using System.Diagnostics;
using System.Runtime.Versioning;
using Win11Cleaner.Core.Cleanup;

namespace Win11Cleaner.Windows.Cleanup;

/// <summary>
/// Trusted-target cleanup coordinator. The only public construction path uses the
/// application's fixed allowlist. Analysis and native preparation never delete files.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class NativeCleanupService
{
    private const int MaximumCandidates = 25_000;
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan WorkBudget = TimeSpan.FromMinutes(2);
    private readonly object _owner = new();
    private readonly TimeProvider _clock;
    private readonly IReadOnlyDictionary<string, CleanupTarget> _targetsById;
    private CleanupScan? _scan;
    private long _scanTimestamp;
    private PreparedCleanup? _latestPlan;
    private int _busy;

    public NativeCleanupService() : this(CleanupTargets.CreateDefault(), TimeProvider.System) { }

    internal NativeCleanupService(IEnumerable<CleanupTarget> targets, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(clock);
        var catalog = targets.ToArray();
        if (catalog.Length > 16 || catalog.Any(target => target is null ||
                string.IsNullOrWhiteSpace(target.Id) || target.MinimumAge < TimeSpan.FromDays(7)) ||
            catalog.Select(target => target.Id).Distinct(StringComparer.Ordinal).Count() != catalog.Length)
            throw new ArgumentException("Ungültiger Bereinigungskatalog.", nameof(targets));
        Targets = Array.AsReadOnly(catalog);
        _targetsById = catalog.ToDictionary(target => target.Id, StringComparer.Ordinal);
        _clock = clock;
    }

    public IReadOnlyList<CleanupTarget> Targets { get; }

    public async Task<CleanupScan> AnalyzeAsync(IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        EnterOperation();
        try
        {
            _scan = null;
            _latestPlan = null;
            _scanTimestamp = _clock.GetTimestamp();
            var result = await new CleanupScanner(new ScanOptions { MaxCandidates = MaximumCandidates }, _clock)
                .ScanAsync(Targets, progress, cancellationToken).ConfigureAwait(false);
            _scan = result;
            return result;
        }
        finally { ExitOperation(); }
    }

    public async Task<PreparedCleanup> PrepareAsync(Guid scanId, IEnumerable<string> selectedTargetIds,
        IProgress<CleanupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(selectedTargetIds);
        EnterOperation();
        try
        {
            _latestPlan = null;
            var scan = RequireCurrentScan(scanId);
            var selected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var id in selectedTargetIds)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (id is null || !_targetsById.ContainsKey(id) || !selected.Add(id) || selected.Count > Targets.Count)
                    throw new ArgumentException("Die Auswahl enthält einen unbekannten oder doppelten Bereich.", nameof(selectedTargetIds));
            }
            if (selected.Count == 0)
                throw new InvalidOperationException("Bitte zuerst mindestens einen Bereich auswählen.");
            var candidates = scan.Candidates.Where(file => selected.Contains(file.TargetId)).ToArray();
            if (candidates.Length > MaximumCandidates)
                throw new InvalidOperationException("Die Auswahl überschreitet das sichere Vorschaulimit.");
            var result = await Task.Run(() => Prepare(scan, candidates, progress, cancellationToken), cancellationToken)
                .ConfigureAwait(false);
            _latestPlan = result;
            return result;
        }
        finally { ExitOperation(); }
    }

    public async Task<CleanupResult> ExecuteAsync(PreparedCleanup plan,
        IProgress<CleanupProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        EnterOperation();
        try
        {
            if (!ReferenceEquals(plan.Owner, _owner) || !ReferenceEquals(_latestPlan, plan) || plan.IsConsumed)
                throw new InvalidOperationException("Diese Vorschau ist ungültig oder wurde bereits verwendet. Bitte neu analysieren.");
            RequireCurrentScan(plan.ScanId);
            if (plan.PreparedCount == 0 || plan.PreparedCount > MaximumCandidates)
                throw new InvalidOperationException("Die Vorschau enthält keine bereinigbaren Dateien.");
            if (!IsFresh(plan.CreatedAt, plan.Timestamp))
                throw new InvalidOperationException("Die Vorschau ist abgelaufen. Bitte neu analysieren.");
            if (!plan.TryConsume())
                throw new InvalidOperationException("Diese Vorschau wurde bereits verwendet.");

            // Do not pass the token to Task.Run: a pre-canceled, valid execution must
            // still return an accurate zero-change result and consume its capability.
            return await Task.Run(() => Execute(plan, progress, cancellationToken)).ConfigureAwait(false);
        }
        finally { ExitOperation(); }
    }

    private PreparedCleanup Prepare(CleanupScan scan, IReadOnlyList<CleanupCandidate> candidates,
        IProgress<CleanupProgress>? progress, CancellationToken cancellationToken)
    {
        var files = new List<PreparedNativeFile>();
        var skipped = new List<CleanupFileResult>();
        var processed = 0;
        var timer = Stopwatch.StartNew();
        var lastProgress = TimeSpan.Zero;
        foreach (var group in candidates.GroupBy(file => Path.GetDirectoryName(file.FullPath)!, StringComparer.OrdinalIgnoreCase))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!IsFresh(scan.CreatedAt, _scanTimestamp))
                throw new InvalidOperationException("Die Analyse ist abgelaufen. Bitte neu analysieren.");
            var chainReason = string.Empty;
            using var chain = timer.Elapsed < WorkBudget
                ? FrozenDirectoryChain.TryOpen(group.Key, null, out chainReason)
                : null;
            if (timer.Elapsed >= WorkBudget) chainReason = "Zeitlimit der Vorbereitung erreicht. Bitte die Analyse erneut ausführen.";
            var ancestors = chain?.Snapshots.ToArray();
            foreach (var candidate in group)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var target = _targetsById[candidate.TargetId];
                if (chain is null)
                {
                    skipped.Add(Skipped(candidate, chainReason));
                }
                else if (timer.Elapsed >= WorkBudget)
                {
                    skipped.Add(Skipped(candidate, "Zeitlimit der Vorbereitung erreicht. Diese Datei wurde nicht vorbereitet."));
                }
                else
                {
                    using var handle = ReviewedFile.TryOpen(target, candidate, null,
                        scan.CreatedAt.UtcDateTime - target.MinimumAge, out var snapshot, out var reason);
                    if (handle is null || snapshot is null)
                        skipped.Add(Skipped(candidate, reason));
                    else
                    {
                        var display = new PreparedCleanupCandidate(candidate.TargetId, candidate.FullPath,
                            snapshot.Length, snapshot.CreationTimeUtc, snapshot.LastWriteTimeUtc);
                        files.Add(new(display, snapshot, ancestors!));
                    }
                }
                processed++;
                if (processed == 1 || timer.Elapsed - lastProgress >= TimeSpan.FromMilliseconds(150))
                {
                    progress?.Report(new("Vorschau wird geprüft", processed, candidates.Count, 0));
                    lastProgress = timer.Elapsed;
                }
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        if (!IsFresh(scan.CreatedAt, _scanTimestamp))
            throw new InvalidOperationException("Die Analyse ist abgelaufen. Bitte neu analysieren.");
        var now = _clock.GetUtcNow();
        progress?.Report(new("Vorschau geprüft", processed, candidates.Count, 0));
        return new PreparedCleanup(_owner, scan.Id, now, scan.CreatedAt + Lifetime,
            _clock.GetTimestamp(), files, skipped);
    }

    private CleanupResult Execute(PreparedCleanup plan, IProgress<CleanupProgress>? progress,
        CancellationToken cancellationToken)
    {
        var started = _clock.GetUtcNow();
        var results = new List<CleanupFileResult>(plan.Skipped);
        var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var timer = Stopwatch.StartNew();
        var lastProgress = TimeSpan.Zero;
        var wasCancelled = false;
        var deletedBytes = 0L;
        string? stopReason = null;
        try
        {
            foreach (var group in plan.NativeFiles.GroupBy(file => Path.GetDirectoryName(file.Display.FullPath)!, StringComparer.OrdinalIgnoreCase))
            {
                if (ShouldStop(plan, cancellationToken, timer, out wasCancelled, out stopReason)) break;
                using var chain = FrozenDirectoryChain.TryOpen(group.Key, group.First().Ancestors, out var chainReason);
                foreach (var file in group)
                {
                    if (ShouldStop(plan, cancellationToken, timer, out wasCancelled, out stopReason)) break;
                    var display = file.Display;
                    CleanupFileResult result;
                    try
                    {
                        result = chain is null
                            ? new(display.TargetId, display.FullPath, display.Length, CleanupFileStatus.Skipped, chainReason)
                            : ReviewedFile.Delete(_targetsById[display.TargetId], file,
                                _scan!.CreatedAt.UtcDateTime - _targetsById[display.TargetId].MinimumAge, cancellationToken);
                    }
                    catch (Exception error)
                    {
                        // Preserve all earlier successful outcomes even when a later file fails.
                        result = new(display.TargetId, display.FullPath, display.Length, CleanupFileStatus.Failed,
                            $"Datei nicht bereinigt ({error.GetType().Name}).");
                    }
                    results.Add(result);
                    completed.Add(display.FullPath);
                    if (result.Status == CleanupFileStatus.Deleted) deletedBytes += result.Length;
                    if (completed.Count == 1 || timer.Elapsed - lastProgress >= TimeSpan.FromMilliseconds(150))
                    {
                        ReportExecutionProgress(progress, new("Bereinigung läuft", completed.Count, plan.PreparedCount, deletedBytes));
                        lastProgress = timer.Elapsed;
                    }
                }
                if (stopReason is not null) break;
            }
        }
        catch (Exception error)
        {
            // Once execution starts, return the journalable result rather than losing
            // already committed deletions in an exception from a later operation.
            stopReason = $"Bereinigung beendet ({error.GetType().Name}); weitere Dateien wurden nicht verändert.";
        }
        wasCancelled |= cancellationToken.IsCancellationRequested;
        foreach (var file in plan.Candidates)
            if (!completed.Contains(file.FullPath))
                results.Add(new(file.TargetId, file.FullPath, file.Length, CleanupFileStatus.NotAttempted,
                    stopReason ?? "Diese Datei wurde nicht verändert."));
        ReportExecutionProgress(progress, new("Bereinigung beendet", plan.PreparedCount, plan.PreparedCount, deletedBytes));
        return new(Guid.NewGuid(), plan.Id, started, _clock.GetUtcNow(), results.AsReadOnly(), wasCancelled);
    }

    private bool ShouldStop(PreparedCleanup plan, CancellationToken cancellationToken, Stopwatch timer,
        out bool wasCancelled, out string? reason)
    {
        wasCancelled = cancellationToken.IsCancellationRequested;
        reason = wasCancelled ? "Bereinigung abgebrochen. Diese Datei wurde nicht verändert."
            : !IsFresh(plan.CreatedAt, plan.Timestamp) || _scan is null || !IsFresh(_scan.CreatedAt, _scanTimestamp)
                ? "Vorschau abgelaufen. Diese Datei wurde nicht verändert."
                : timer.Elapsed >= WorkBudget ? "Zeitlimit erreicht. Diese Datei wurde nicht verändert." : null;
        return reason is not null;
    }

    private CleanupScan RequireCurrentScan(Guid id)
    {
        if (_scan is null || _scan.Id != id || !IsFresh(_scan.CreatedAt, _scanTimestamp))
            throw new InvalidOperationException("Die Analyse ist unbekannt oder älter als 15 Minuten. Bitte neu analysieren.");
        return _scan;
    }

    private bool IsFresh(DateTimeOffset createdAt, long timestamp)
    {
        var now = _clock.GetUtcNow();
        var elapsed = _clock.GetElapsedTime(timestamp, _clock.GetTimestamp());
        return now >= createdAt && now - createdAt < Lifetime && elapsed >= TimeSpan.Zero && elapsed < Lifetime;
    }

    private static CleanupFileResult Skipped(CleanupCandidate file, string reason)
        => new(file.TargetId, file.FullPath, file.Length, CleanupFileStatus.Skipped, reason);

    private static void ReportExecutionProgress(IProgress<CleanupProgress>? progress, CleanupProgress value)
    {
        // Presentation callbacks must never interrupt bookkeeping after a deletion.
        try { progress?.Report(value); }
        catch (Exception) { }
    }

    private void EnterOperation()
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0)
            throw new InvalidOperationException("Es läuft bereits ein Vorgang. Bitte warten oder abbrechen.");
    }

    private void ExitOperation() => Volatile.Write(ref _busy, 0);
}
