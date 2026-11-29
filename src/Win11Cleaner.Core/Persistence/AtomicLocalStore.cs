using System.Text.Json;
using System.Text.Json.Serialization;
using Win11Cleaner.Core.Cleanup;
using Win11Cleaner.Core.History;

namespace Win11Cleaner.Core.Persistence;

/// <summary>
/// Bounded, versioned recovery state. Callers supply a fixed filename and a validator
/// that returns an independent snapshot; this store never trusts deserialized state.
/// </summary>
public sealed class AtomicLocalStore<T> where T : class
{
    public const int MaximumFileBytes = 128 * 1024;
    private readonly string directory;
    private readonly string fileName;
    private readonly Func<T> createEmpty;
    private readonly Func<T, T> validateAndSnapshot;
    private readonly SemaphoreSlim gate = new(1, 1);

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        MaxDepth = 16,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    public AtomicLocalStore(string trustedDirectory, string fileName,
        Func<T> createEmpty, Func<T, T> validateAndSnapshot)
    {
        ArgumentNullException.ThrowIfNull(createEmpty);
        ArgumentNullException.ThrowIfNull(validateAndSnapshot);
        if (!PathSafety.TryNormalizeRoot(trustedDirectory, out directory, out var reason))
            throw new ArgumentException(reason, nameof(trustedDirectory));
        if (string.IsNullOrEmpty(fileName) || fileName.Length > 80 || fileName.StartsWith('.')
            || !fileName.EndsWith(".json", StringComparison.Ordinal)
            || fileName.Any(character => !char.IsAsciiLetterOrDigit(character) && character is not ('-' or '_' or '.'))
            || fileName.Equals("history.json", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Ein fester JSON-Dateiname ohne Pfad ist erforderlich.", nameof(fileName));
        this.fileName = fileName;
        this.createEmpty = createEmpty;
        this.validateAndSnapshot = validateAndSnapshot;
    }

    public async Task<T> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var lease = HistoryFileSystem.OpenDirectory(directory, create: false);
            return lease.Exists ? await ReadAsync(lease, cancellationToken).ConfigureAwait(false) : Snapshot(createEmpty());
        }
        finally { gate.Release(); }
    }

    public async Task SaveAsync(T value, CancellationToken cancellationToken = default)
    {
        var snapshot = Snapshot(value);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new Document(1, snapshot), Options);
        if (bytes.Length > MaximumFileBytes)
            throw new InvalidDataException("Die Wiederherstellungsdaten überschreiten das Speicherlimit.");
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            using var lease = HistoryFileSystem.OpenDirectory(directory, create: true);
            // Never turn a malformed or newer recovery journal into a fresh empty one.
            await ReadAsync(lease, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            await HistoryFileSystem.WriteAtomicAsync(lease, fileName, bytes, cancellationToken).ConfigureAwait(false);
        }
        finally { gate.Release(); }
    }

    private async Task<T> ReadAsync(HistoryFileSystem.DirectoryLease lease, CancellationToken cancellationToken)
    {
        var bytes = await HistoryFileSystem.ReadBoundedAsync(lease, fileName, MaximumFileBytes, cancellationToken).ConfigureAwait(false);
        if (bytes is null) return Snapshot(createEmpty());
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            using var json = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
            RejectDuplicateFields(json.RootElement);
            var document = json.RootElement.Deserialize<Document>(Options)
                ?? throw new InvalidDataException("Die Wiederherstellungsdaten enthalten kein gültiges Dokument.");
            if (document.SchemaVersion != 1)
                throw new InvalidDataException("Diese Version der Wiederherstellungsdaten wird nicht unterstützt.");
            return Snapshot(document.Data);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Die Wiederherstellungsdaten sind beschädigt und bleiben unverändert.", exception);
        }
    }

    private T Snapshot(T value)
    {
        if (value is null) throw new InvalidDataException("Die Wiederherstellungsdaten fehlen.");
        return validateAndSnapshot(value) ?? throw new InvalidDataException("Die Wiederherstellungsdaten sind ungültig.");
    }

    private static void RejectDuplicateFields(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Die Wiederherstellungsdaten enthalten doppelte JSON-Felder.");
                RejectDuplicateFields(property.Value);
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray()) RejectDuplicateFields(item);
        }
    }

    private sealed record Document(int SchemaVersion, T Data);
}
