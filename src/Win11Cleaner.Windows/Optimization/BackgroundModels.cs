namespace Win11Cleaner.Windows.Optimization;

public enum BackgroundProfile { Desktop, Gaming }
public enum BackgroundResultStatus { Applied, Restored, Skipped, Failed, Ended, ExternalChange }

public sealed record BackgroundCandidate(int Pid, DateTime StartTimeUtc, string Name,
    string ExecutablePath, bool IsEligible, string Reason);

public sealed record BackgroundProcessResult(int Pid, string Name, BackgroundResultStatus Status,
    string Message, bool NativeChanged = false, bool NativeRestored = false);

public sealed record BackgroundOperationResult(Guid Id, DateTimeOffset At,
    IReadOnlyList<BackgroundProcessResult> Results, int ActiveCount)
{
    public int ChangedCount => Results.Count(result => result.NativeChanged);
    public int RestoredCount => Results.Count(result => result.NativeRestored);
    public int SkippedCount => Results.Count(result => result.Status is BackgroundResultStatus.Skipped
        or BackgroundResultStatus.Ended or BackgroundResultStatus.ExternalChange);
    public int FailedCount => Results.Count(result => result.Status == BackgroundResultStatus.Failed);
}

/// <summary>Write-ahead recovery intent, persisted before any process setting is changed.</summary>
public sealed record BackgroundChange(Guid Id, int Pid, DateTime StartTimeUtc, string Name,
    string ExecutablePath, string UserSid, int SessionId, BackgroundProfile Profile,
    uint OriginalPriorityClass, uint OriginalControlMask, uint OriginalStateMask,
    uint AppliedPriorityClass, uint AppliedControlMask, uint AppliedStateMask,
    bool ChangesPriority, bool ChangesEco, DateTimeOffset CreatedAt);

public interface IBackgroundStateStore
{
    Task<IReadOnlyList<BackgroundChange>> ReadAsync(CancellationToken cancellationToken = default);
    Task WriteAsync(IReadOnlyList<BackgroundChange> pending, CancellationToken cancellationToken = default);
}

/// <summary>An expiring, single-use preview. Only its originating service can apply it.</summary>
public sealed class BackgroundPlan
{
    private int _consumed;
    internal BackgroundPlan(object owner, BackgroundProfile profile, DateTimeOffset createdAt,
        long timestamp, IEnumerable<BackgroundChange> changes, IEnumerable<BackgroundProcessResult> skipped)
    {
        Owner = owner;
        Id = Guid.NewGuid();
        Profile = profile;
        CreatedAt = createdAt;
        ExpiresAt = createdAt.AddMinutes(2);
        Timestamp = timestamp;
        Changes = changes.ToArray();
        Candidates = Array.AsReadOnly(Changes.Select(change => new BackgroundCandidate(change.Pid,
            change.StartTimeUtc, change.Name, change.ExecutablePath, true,
            change.ChangesPriority ? "EcoQoS und CPU-Priorität unter Normal" : "EcoQoS für Hintergrundarbeit")).ToArray());
        Skipped = Array.AsReadOnly(skipped.ToArray());
    }

    public Guid Id { get; }
    public BackgroundProfile Profile { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public IReadOnlyList<BackgroundCandidate> Candidates { get; }
    public IReadOnlyList<BackgroundProcessResult> Skipped { get; }
    public int PreparedCount => Candidates.Count;
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;
    internal object Owner { get; }
    internal long Timestamp { get; }
    internal BackgroundChange[] Changes { get; }
    internal bool TryConsume() => Interlocked.CompareExchange(ref _consumed, 1, 0) == 0;
}
