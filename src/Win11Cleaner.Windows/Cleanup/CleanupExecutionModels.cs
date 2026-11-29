using System.Text.Json;
using System.Text.Json.Serialization;

namespace Win11Cleaner.Windows.Cleanup;

public enum CleanupFileStatus { Deleted, Skipped, Failed, NotAttempted }

public sealed record CleanupFileResult(
    string TargetId, string FullPath, long Length, CleanupFileStatus Status, string Message);

public sealed record PreparedCleanupCandidate(
    string TargetId, string FullPath, long Length, DateTime CreationTimeUtc, DateTime LastWriteTimeUtc);

public sealed record CleanupProgress(string Phase, int ProcessedFiles, int TotalFiles, long DeletedBytes);

public sealed record CleanupResult(
    Guid Id, Guid PlanId, DateTimeOffset StartedAt, DateTimeOffset CompletedAt,
    IReadOnlyList<CleanupFileResult> Files, bool WasCancelled)
{
    public int DeletedCount => Files.Count(file => file.Status == CleanupFileStatus.Deleted);
    /// <summary>Logical lengths of successfully deleted files; not a physical free-space measurement.</summary>
    public long DeletedBytes => Files.Where(file => file.Status == CleanupFileStatus.Deleted).Sum(file => file.Length);
    public int SkippedCount => Files.Count(file => file.Status == CleanupFileStatus.Skipped);
    public int FailedCount => Files.Count(file => file.Status == CleanupFileStatus.Failed);
    public int NotAttemptedCount => Files.Count(file => file.Status == CleanupFileStatus.NotAttempted);
}

/// <summary>
/// In-memory, service-owned permission to attempt exactly the reviewed file snapshots.
/// Native handles are never retained while the user reviews this plan.
/// </summary>
[JsonConverter(typeof(PreparedCleanupJsonConverter))]
public sealed class PreparedCleanup
{
    private int _consumed;

    internal PreparedCleanup(object owner, Guid scanId, DateTimeOffset createdAt, DateTimeOffset expiresAt,
        long timestamp, IEnumerable<PreparedNativeFile> files, IEnumerable<CleanupFileResult> skipped)
    {
        Owner = owner;
        Id = Guid.NewGuid();
        ScanId = scanId;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
        Timestamp = timestamp;
        NativeFiles = files.ToArray();
        Candidates = Array.AsReadOnly(NativeFiles.Select(file => file.Display).ToArray());
        Skipped = Array.AsReadOnly(skipped.ToArray());
    }

    public Guid Id { get; }
    public Guid ScanId { get; }
    public DateTimeOffset CreatedAt { get; }
    public DateTimeOffset ExpiresAt { get; }
    public IReadOnlyList<PreparedCleanupCandidate> Candidates { get; }
    public IReadOnlyList<CleanupFileResult> Skipped { get; }
    public int PreparedCount => Candidates.Count;
    public long TotalBytes => Candidates.Sum(file => file.Length);
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    internal object Owner { get; }
    internal long Timestamp { get; }
    internal PreparedNativeFile[] NativeFiles { get; }
    internal bool TryConsume() => Interlocked.CompareExchange(ref _consumed, 1, 0) == 0;
}

/// <summary>A stored/imported document must never become an executable cleanup plan.</summary>
public sealed class PreparedCleanupJsonConverter : JsonConverter<PreparedCleanup>
{
    public override PreparedCleanup Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => throw new NotSupportedException("Bereinigungspläne können nicht geladen werden. Bitte neu analysieren.");

    public override void Write(Utf8JsonWriter writer, PreparedCleanup value, JsonSerializerOptions options)
        => throw new NotSupportedException("Bereinigungspläne dürfen nicht gespeichert werden. Nur Ergebnisse können exportiert werden.");
}

internal readonly record struct FileIdentity(uint VolumeSerialNumber, ulong FileIndex);
internal sealed record DirectorySnapshot(string FullPath, FileIdentity Identity);
internal sealed record NativeFileSnapshot(FileIdentity Identity, long Length, DateTime CreationTimeUtc, DateTime LastWriteTimeUtc);
internal sealed record PreparedNativeFile(PreparedCleanupCandidate Display, NativeFileSnapshot Snapshot,
    IReadOnlyList<DirectorySnapshot> Ancestors);
