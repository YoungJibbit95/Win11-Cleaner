namespace Win11Cleaner.Core.History;

/// <summary>Names are display labels or basenames, never full filesystem paths.</summary>
public sealed record HistoryDetail(string Name, string Outcome, string Message, long Bytes = 0);

public sealed record HistoryEntry(
    Guid Id,
    DateTimeOffset StartedAt,
    DateTimeOffset? CompletedAt,
    string Kind,
    string Summary,
    string Status,
    long Bytes,
    int Changed,
    int Skipped,
    int Failed,
    IReadOnlyList<HistoryDetail> Details);
