using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Win11Cleaner.Core.Cleanup;

namespace Win11Cleaner.Core.History;

/// <summary>
/// Local action journal. Persist a started entry successfully before making a system change.
/// Corrupt data is reported and preserved; it is never silently replaced with an empty history.
/// </summary>
public sealed class ActionHistoryStore
{
    public const int MaximumEntries = 200;
    public const int MaximumDetails = 100;
    public const int MaximumFileBytes = 1024 * 1024;
    private const string FileName = "history.json";
    private readonly string directory;
    private readonly SemaphoreSlim gate = new(1, 1);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public ActionHistoryStore(string trustedDirectory)
    {
        if (!PathSafety.TryNormalizeRoot(trustedDirectory, out directory, out var reason))
            throw new ArgumentException(reason, nameof(trustedDirectory));
    }

    public async Task<IReadOnlyList<HistoryEntry>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var lease = HistoryFileSystem.OpenDirectory(directory, create: false);
            if (!lease.Exists) return Array.Empty<HistoryEntry>();
            return await ReadAsync(lease, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    public async Task UpsertAsync(HistoryEntry entry, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        // Snapshot and validate caller-owned collections before any filesystem writes.
        var snapshot = SnapshotEntry(entry);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var lease = HistoryFileSystem.OpenDirectory(directory, create: true);
            var entries = (await ReadAsync(lease, cancellationToken).ConfigureAwait(false))
                .Where(existing => existing.Id != snapshot.Id)
                .OrderByDescending(existing => existing.StartedAt).ThenBy(existing => existing.Id)
                .Take(MaximumEntries - 1).Append(snapshot)
                .OrderByDescending(existing => existing.StartedAt).ThenBy(existing => existing.Id)
                .ToList();
            var bytes = Serialize(entries);
            // Keep the most recent entries within both the count and byte budgets.
            while (bytes.Length > MaximumFileBytes && entries.Count > 1)
            {
                // Successful Upsert must always mean the requested entry was persisted, even
                // when wall-clock time moved backwards or a much older action is completed.
                entries.RemoveAt(entries.FindLastIndex(existing => existing.Id != snapshot.Id));
                bytes = Serialize(entries);
            }
            if (bytes.Length > MaximumFileBytes)
                throw new InvalidDataException("Der Verlaufseintrag überschreitet das Speicherlimit.");
            cancellationToken.ThrowIfCancellationRequested();
            await HistoryFileSystem.WriteAtomicAsync(lease, FileName, bytes, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    /// <summary>Versioned JSON for an explicit user-initiated export.</summary>
    public static string ToJson(IReadOnlyList<HistoryEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var snapshot = SnapshotEntries(entries);
        var bytes = Serialize(snapshot);
        if (bytes.Length > MaximumFileBytes)
            throw new InvalidDataException("Der Export überschreitet das Speicherlimit.");
        return Encoding.UTF8.GetString(bytes);
    }

    private static async Task<IReadOnlyList<HistoryEntry>> ReadAsync(HistoryFileSystem.DirectoryLease lease, CancellationToken cancellationToken)
    {
        var bytes = await HistoryFileSystem.ReadBoundedAsync(
            lease, FileName, MaximumFileBytes, cancellationToken).ConfigureAwait(false);
        if (bytes is null) return Array.Empty<HistoryEntry>();
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var parsed = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            RejectDuplicateProperties(parsed.RootElement);
            var document = parsed.RootElement.Deserialize<HistoryDocument>(JsonOptions)
                ?? throw new InvalidDataException("Der Verlauf enthält kein gültiges Dokument.");
            if (document.SchemaVersion != 1)
                throw new InvalidDataException("Diese Version des Verlaufs wird nicht unterstützt.");
            return SnapshotEntries(document.Entries);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Der Verlauf ist beschädigt. Die vorhandene Datei bleibt unverändert.", exception);
        }
    }

    private static byte[] Serialize(IReadOnlyList<HistoryEntry> entries) =>
        JsonSerializer.SerializeToUtf8Bytes(new HistoryDocument(1, entries), JsonOptions);

    private static IReadOnlyList<HistoryEntry> SnapshotEntries(IReadOnlyList<HistoryEntry> entries)
    {
        if (entries is null || entries.Count > MaximumEntries)
            throw new InvalidDataException("Der Verlauf enthält zu viele oder ungültige Einträge.");
        var ids = new HashSet<Guid>();
        var result = new List<HistoryEntry>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry is null || !ids.Add(entry.Id) || result.Count >= MaximumEntries)
                throw new InvalidDataException("Der Verlauf enthält ungültige oder doppelte Einträge.");
            result.Add(SnapshotEntry(entry));
        }
        return result.AsReadOnly();
    }

    private static HistoryEntry SnapshotEntry(HistoryEntry entry)
    {
        if (entry.Id == Guid.Empty || entry.Bytes < 0 || entry.Changed < 0 || entry.Skipped < 0 || entry.Failed < 0)
            throw new InvalidDataException("Der Verlaufseintrag enthält ungültige Werte.");
        ValidateText(entry.Kind, 48, "Aktion");
        ValidateText(entry.Summary, 512, "Zusammenfassung");
        ValidateText(entry.Status, 48, "Status");
        if (entry.Details is null || entry.Details.Count > MaximumDetails)
            throw new InvalidDataException("Ein Verlaufseintrag darf höchstens 100 Details enthalten.");
        var details = new List<HistoryDetail>(entry.Details.Count);
        foreach (var detail in entry.Details)
        {
            if (detail is null || details.Count >= MaximumDetails || detail.Bytes < 0)
                throw new InvalidDataException("Ein Verlaufseintrag enthält ungültige Details.");
            ValidateText(detail.Name, 255, "Name");
            if (detail.Name.IndexOfAny(['/', '\\', ':']) >= 0)
                throw new InvalidDataException("Im Verlauf dürfen nur Anzeigenamen oder Dateinamen ohne Pfad stehen.");
            ValidateText(detail.Outcome, 48, "Ergebnis");
            ValidateText(detail.Message, 512, "Beschreibung", allowEmpty: true);
            details.Add(detail);
        }
        return entry with { Details = details.AsReadOnly() };
    }

    private static void ValidateText(string? value, int maxLength, string field, bool allowEmpty = false)
    {
        if (value is null || (!allowEmpty && string.IsNullOrWhiteSpace(value)) || value.Length > maxLength
            || value.Any(character => char.IsControl(character) && character is not ('\n' or '\r' or '\t')))
            throw new InvalidDataException($"Das Feld {field} im Verlauf ist ungültig oder zu lang.");
    }

    private static void RejectDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name))
                    throw new InvalidDataException("Der Verlauf enthält doppelte JSON-Felder.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) RejectDuplicateProperties(item);
        }
    }

    private sealed record HistoryDocument(int SchemaVersion, IReadOnlyList<HistoryEntry> Entries);
}
