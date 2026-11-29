using System.IO;
using Win11Cleaner.Core.Persistence;
using Win11Cleaner.Windows.Optimization;

namespace Win11Cleaner.App;

internal sealed record BackgroundStateDocument(IReadOnlyList<BackgroundChange> Changes);

/// <summary>Fixed local recovery file; never imports or executes an exported document.</summary>
internal sealed class BackgroundStateStore(string directory) : IBackgroundStateStore
{
    private readonly AtomicLocalStore<BackgroundStateDocument> store = new(directory, "background-session.json",
        () => new(Array.Empty<BackgroundChange>()), Validate);

    public async Task<IReadOnlyList<BackgroundChange>> ReadAsync(CancellationToken cancellationToken = default) =>
        (await store.LoadAsync(cancellationToken).ConfigureAwait(false)).Changes;

    public Task WriteAsync(IReadOnlyList<BackgroundChange> pending, CancellationToken cancellationToken = default) =>
        store.SaveAsync(new(pending), cancellationToken);

    private static BackgroundStateDocument Validate(BackgroundStateDocument value)
    {
        if (value.Changes is null || value.Changes.Count > 32 || value.Changes.Any(change => change is null))
            throw new InvalidDataException("Die Profilsicherung enthält ungültige oder zu viele Prozesse.");
        var snapshot = value.Changes.ToArray();
        if (snapshot.Select(change => change.Id).Distinct().Count() != snapshot.Length)
            throw new InvalidDataException("Die Profilsicherung enthält doppelte Einträge.");
        // Validate the exact supported workloads and allowed original/applied state both
        // when loading the file and before replacing it. The service rechecks live identity.
        return new(BackgroundSessionService.ValidateChanges(Array.AsReadOnly(snapshot)));
    }
}
