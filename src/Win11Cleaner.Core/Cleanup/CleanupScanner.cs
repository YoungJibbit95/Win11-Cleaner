using System.Diagnostics;

namespace Win11Cleaner.Core.Cleanup;

/// <summary>Metadata-only analysis. This class never changes files, services or settings.</summary>
public sealed class CleanupScanner
{
    private readonly ScanOptions options;
    private readonly TimeProvider clock;

    public CleanupScanner(ScanOptions? options = null, TimeProvider? clock = null)
    {
        this.options = options ?? new ScanOptions();
        this.options.Validate();
        this.clock = clock ?? TimeProvider.System;
    }

    public Task<CleanupScan> ScanAsync(IEnumerable<CleanupTarget> targets,
        IProgress<ScanProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(targets);
        var snapshot = targets.ToArray();
        return Task.Run(() => Scan(snapshot, progress, cancellationToken), cancellationToken);
    }

    private CleanupScan Scan(IReadOnlyList<CleanupTarget> targets,
        IProgress<ScanProgress>? progress, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var started = clock.GetUtcNow();
        var timer = Stopwatch.StartNew();
        var candidates = new List<CleanupCandidate>();
        var issues = new List<ScanIssue>();
        var roots = new List<CleanupTarget>();
        var visitedPaths = new HashSet<string>(PathSafety.Comparer);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var visitedFiles = 0;
        var visitedEntries = 0L;
        var visitedDirectories = 0;
        var totalBytes = 0L;
        var truncated = false;
        var lastProgress = TimeSpan.Zero;
        var currentName = string.Empty;

        void Issue(CleanupTarget target, string path, string message, ScanIssueKind kind)
        {
            if (issues.Count < options.MaxIssues)
                issues.Add(new ScanIssue(target.Id, path, message, kind));
        }

        void Report(bool force = false)
        {
            if (force || timer.Elapsed - lastProgress >= options.ProgressInterval)
            {
                progress?.Report(new ScanProgress(currentName, visitedFiles, candidates.Count, totalBytes));
                lastProgress = timer.Elapsed;
            }
        }

        bool BudgetExhausted(CleanupTarget target)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (timer.Elapsed < options.MaxDuration)
                return false;
            truncated = true;
            Issue(target, target.RootPath, "Zeitlimit erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
            return true;
        }

        foreach (var target in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (target is null)
                throw new ArgumentException("Cleanup targets cannot contain null.", nameof(targets));
            if (string.IsNullOrWhiteSpace(target.Id) || !ids.Add(target.Id)
                || target.MinimumAge < TimeSpan.Zero || target.MinimumAge > TimeSpan.FromDays(36500))
            {
                Issue(target, target.RootPath, "Ungültige oder doppelte Kategorie.", ScanIssueKind.InvalidTarget);
                continue;
            }
            if (!PathSafety.TryNormalizeRoot(target.RootPath, out var root, out var reason))
            {
                Issue(target, target.RootPath, reason, ScanIssueKind.InvalidTarget);
                continue;
            }
            roots.Add(target with { RootPath = root });
        }

        // Broad roots first: an overlapping child is covered once and belongs to that category.
        roots.Sort((left, right) => left.RootPath.Length.CompareTo(right.RootPath.Length));
        var acceptedRoots = new List<string>();
        foreach (var target in roots)
        {
            currentName = target.Name;
            if (BudgetExhausted(target))
                break;
            if (acceptedRoots.Any(root => string.Equals(root, target.RootPath, PathSafety.Comparison)
                || PathSafety.IsWithinRoot(root, target.RootPath)))
            {
                Issue(target, target.RootPath, "Dieser Ordner wird bereits in einer anderen Kategorie erfasst.", ScanIssueKind.InvalidTarget);
                continue;
            }
            acceptedRoots.Add(target.RootPath);
            if (!Directory.Exists(target.RootPath))
            {
                Issue(target, target.RootPath, "Der Ordner ist nicht vorhanden oder nicht zugänglich.", ScanIssueKind.Missing);
                continue;
            }
            if (!PathSafety.HasSafeDirectoryChain(target.RootPath, out var rootReason))
            {
                Issue(target, target.RootPath, rootReason, ScanIssueKind.LinkSkipped);
                continue;
            }

            var cutoff = started.UtcDateTime - target.MinimumAge;
            var pending = new Stack<(string Path, int Depth)>();
            pending.Push((target.RootPath, 0));
            while (pending.Count > 0 && !truncated)
            {
                if (BudgetExhausted(target))
                    break;
                var directory = pending.Pop();
                if (++visitedDirectories > options.MaxDirectories)
                {
                    truncated = true;
                    Issue(target, directory.Path, "Ordnerlimit erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
                    break;
                }
                if (!PathSafety.HasSafeDirectoryChain(directory.Path, out var directoryReason))
                {
                    Issue(target, directory.Path, directoryReason, ScanIssueKind.LinkSkipped);
                    continue;
                }

                try
                {
                    // Enumerate once; never recursively calculate sizes before or after this pass.
                    foreach (var entry in new DirectoryInfo(directory.Path).EnumerateFileSystemInfos())
                    {
                        if (BudgetExhausted(target))
                            break;
                        if (++visitedEntries > (long)options.MaxFiles + options.MaxDirectories)
                        {
                            truncated = true;
                            Issue(target, directory.Path, "Eintragslimit erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
                            break;
                        }
                        Report();
                        try
                        {
                            if (!PathSafety.IsWithinRoot(target.RootPath, entry.FullName) || !visitedPaths.Add(entry.FullName))
                                continue;
                            var attributes = entry.Attributes;
                            if ((attributes & FileAttributes.ReparsePoint) != 0)
                            {
                                Issue(target, entry.FullName, "Verknüpfung oder Junction übersprungen.", ScanIssueKind.LinkSkipped);
                                continue;
                            }
                            if ((attributes & FileAttributes.Directory) != 0)
                            {
                                if (directory.Depth + 1 >= options.MaxDepth)
                                {
                                    truncated = true;
                                    Issue(target, entry.FullName, "Maximale Ordnertiefe erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
                                    break;
                                }
                                if (pending.Count + visitedDirectories >= options.MaxDirectories)
                                {
                                    truncated = true;
                                    Issue(target, entry.FullName, "Ordnerlimit erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
                                    break;
                                }
                                pending.Push((entry.FullName, directory.Depth + 1));
                                continue;
                            }
                            if (visitedFiles >= options.MaxFiles)
                            {
                                truncated = true;
                                Issue(target, entry.FullName, "Dateilimit erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
                                break;
                            }
                            visitedFiles++;
                            const FileAttributes excluded = FileAttributes.ReadOnly | FileAttributes.System
                                | FileAttributes.Offline | FileAttributes.Encrypted | FileAttributes.Device;
                            if ((attributes & excluded) != 0)
                            {
                                Issue(target, entry.FullName, "Geschützte oder nicht lokal verfügbare Datei übersprungen.", ScanIssueKind.Protected);
                                continue;
                            }
                            if (entry is not FileInfo file || file.LastWriteTimeUtc > cutoff || file.Length < 0)
                                continue;
                            if (candidates.Count >= options.MaxCandidates)
                            {
                                truncated = true;
                                Issue(target, entry.FullName, "Vorschaulimit erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
                                break;
                            }
                            if (file.Length > long.MaxValue - totalBytes)
                            {
                                truncated = true;
                                Issue(target, entry.FullName, "Das Gesamtgrößenlimit ist erreicht. Das Ergebnis ist unvollständig.", ScanIssueKind.LimitReached);
                                break;
                            }
                            candidates.Add(new CleanupCandidate(target.Id, file.FullName, file.Length,
                                file.LastWriteTimeUtc, file.CreationTimeUtc));
                            totalBytes += file.Length;
                            Report();
                        }
                        catch (UnauthorizedAccessException)
                        {
                            Issue(target, entry.FullName, "Kein Zugriff auf diese Datei.", ScanIssueKind.AccessDenied);
                        }
                        catch (IOException)
                        {
                            Issue(target, entry.FullName, "Datei nicht verfügbar oder während der Analyse geändert.", ScanIssueKind.Error);
                        }
                    }
                }
                catch (UnauthorizedAccessException)
                {
                    Issue(target, directory.Path, "Kein Zugriff auf diesen Ordner.", ScanIssueKind.AccessDenied);
                }
                catch (IOException)
                {
                    Issue(target, directory.Path, "Ordner nicht verfügbar oder während der Analyse geändert.", ScanIssueKind.Error);
                }
                Report();
            }
            if (truncated)
                break;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Report(force: true);
        return new CleanupScan(Guid.NewGuid(), started, candidates.AsReadOnly(), issues.AsReadOnly(), truncated, timer.Elapsed);
    }
}
