namespace Win11Cleaner.Core.Cleanup;

/// <summary>A trusted application-defined cleanup location. Never construct from free-form UI input.</summary>
public sealed record CleanupTarget(
    string Id,
    string Name,
    string Description,
    string RootPath,
    TimeSpan MinimumAge);

/// <summary>Metadata observed during analysis, not permission to delete the current path.</summary>
public sealed record CleanupCandidate(
    string TargetId,
    string FullPath,
    long Length,
    DateTime LastWriteTimeUtc,
    DateTime CreationTimeUtc);

public enum ScanIssueKind
{
    InvalidTarget,
    Missing,
    AccessDenied,
    LinkSkipped,
    Protected,
    LimitReached,
    Error
}

public sealed record ScanIssue(
    string TargetId,
    string Path,
    string Message,
    ScanIssueKind Kind = ScanIssueKind.Error);

public sealed record CleanupScan(
    Guid Id,
    DateTimeOffset CreatedAt,
    IReadOnlyList<CleanupCandidate> Candidates,
    IReadOnlyList<ScanIssue> Issues,
    bool Truncated,
    TimeSpan Elapsed)
{
    public long TotalBytes => Candidates.Sum(candidate => candidate.Length);
}

public sealed record ScanProgress(string TargetName, int VisitedFiles, int CandidateFiles, long CandidateBytes);

/// <summary>Explicit resource limits keep scans predictable even on unusual directory trees.</summary>
public sealed record ScanOptions
{
    public int MaxFiles { get; init; } = 100_000;
    public int MaxCandidates { get; init; } = 25_000;
    public int MaxDirectories { get; init; } = 25_000;
    public int MaxDepth { get; init; } = 64;
    public int MaxIssues { get; init; } = 100;
    public TimeSpan MaxDuration { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(150);

    internal void Validate()
    {
        if (MaxFiles <= 0 || MaxCandidates <= 0 || MaxDirectories <= 0 || MaxDepth <= 0 || MaxIssues <= 0)
            throw new ArgumentOutOfRangeException(nameof(ScanOptions), "Scan limits must be positive.");
        if (MaxDuration <= TimeSpan.Zero || ProgressInterval < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(ScanOptions), "Scan duration must be positive and progress interval nonnegative.");
    }
}
