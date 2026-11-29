using System.IO;
using System.Windows;
using Microsoft.Win32;
using Win11Cleaner.Core.History;
using Win11Cleaner.Windows.Cleanup;

namespace Win11Cleaner.App;

public partial class MainWindow
{
    private async void ReviewCleanup_Click(object sender, RoutedEventArgs e)
    {
        if (!_model.CanReviewCleanup || _model.Scan is null) return;
        _model.IsBusy = true;
        var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        HistoryEntry? started = null;
        CleanupResult? completed = null;
        var progress = new Progress<CleanupProgress>(state =>
        {
            if (_operation == operation) _model.ScanProgressText = $"{state.Phase} · {state.ProcessedFiles} von {state.TotalFiles} Dateien · {DisplayFormat.Bytes(state.DeletedBytes)} gelöscht";
        });
        try
        {
            if (_history is null) throw new IOException("Der lokale Verlauf ist nicht verfügbar. Es werden keine Dateien gelöscht.");
            await _history.LoadAsync(operation.Token);
            _model.StatusText = "Auswahl wird erneut auf Alter, Pfade und Dateisperren geprüft.";
            var selected = _model.Categories.Where(category => category.IsSelected).Select(category => category.Id).ToArray();
            var plan = await _cleanup.PrepareAsync(_model.Scan.Id, selected, progress, operation.Token);
            _model.ScanNotes = string.Join(Environment.NewLine, plan.Skipped.Take(100).Select(file => $"{file.Message} {file.FullPath}"));
            if (plan.Skipped.Count > 100) _model.ScanNotes += $"\nWeitere {plan.Skipped.Count - 100} Dateien wurden übersprungen; die Anzeige ist auf 100 Hinweise begrenzt.";
            if (plan.PreparedCount == 0)
            {
                _model.StatusText = "Keine Dateien zur Löschung freigegeben. Die Hinweise erklären übersprungene Dateien.";
                return;
            }
            operation.Token.ThrowIfCancellationRequested();
            var review = new CleanupReviewWindow(new CleanupReviewModel(plan)) { Owner = this };
            if (review.ShowDialog() != true)
            {
                _model.StatusText = "Bereinigung nicht bestätigt. Keine Dateien wurden verändert.";
                return;
            }
            operation.Token.ThrowIfCancellationRequested();
            started = new(Guid.NewGuid(), DateTimeOffset.Now, null, "cleanup", "Ausgewählte Dateien bereinigen",
                "Gestartet · Ergebnis noch offen", 0, 0, 0, 0, []);
            // A durable start record is required before the first file can be deleted.
            await _history.UpsertAsync(started, operation.Token);
            _model.StatusText = "Bestätigte Dateien werden geprüft und einzeln gelöscht.";
            completed = await _cleanup.ExecuteAsync(plan, progress, operation.Token);
            var status = completed.WasCancelled ? "Abgebrochen · Teilergebnis" : completed.FailedCount > 0 ? "Beendet · mit Fehlern"
                : completed.NotAttemptedCount > 0 ? "Beendet · Teilergebnis" : "Abgeschlossen";
            var details = completed.Files.OrderBy(file => file.Status switch
                { CleanupFileStatus.Failed => 0, CleanupFileStatus.NotAttempted => 1, CleanupFileStatus.Deleted => 2, _ => 3 })
                .Take(completed.Files.Count > 100 ? 99 : 100)
                .Select(file => new HistoryDetail(Path.GetFileName(file.FullPath), Outcome(file.Status), file.Message,
                    file.Status == CleanupFileStatus.Deleted ? file.Length : 0)).ToList();
            if (completed.Files.Count > 100) details.Add(new("Weitere Dateien", "Zusammenfassung",
                $"{completed.Files.Count - 99} weitere Einzelergebnisse. Gesamt: {completed.DeletedCount} gelöscht, {completed.SkippedCount} übersprungen, {completed.NotAttemptedCount} nicht bearbeitet, {completed.FailedCount} Fehler."));
            var entry = started with
            {
                CompletedAt = completed.CompletedAt, Status = status, Bytes = completed.DeletedBytes,
                Changed = completed.DeletedCount, Skipped = completed.SkippedCount + completed.NotAttemptedCount,
                Failed = completed.FailedCount, Details = details
            };
            // Do not cancel the final journal write after destructive work already happened.
            await _history.UpsertAsync(entry);
            _model.InvalidateScan("Nach einer Bereinigung ist eine neue Analyse erforderlich. Ergebnisse stehen im Verlauf.");
            _model.StatusText = $"{DisplayFormat.Bytes(completed.DeletedBytes)} Dateidaten gelöscht · {completed.DeletedCount} Dateien · {completed.SkippedCount + completed.NotAttemptedCount} übersprungen · {completed.FailedCount} Fehler";
            if (completed.WasCancelled) _model.StatusText = "Abgebrochen. " + _model.StatusText;
            await ReloadHistoryAsync();
            await RefreshMetricsAsync();
        }
        catch (OperationCanceledException)
        {
            _model.StatusText = "Vorbereitung abgebrochen. Keine weiteren Dateien werden gelöscht.";
            if (started is not null && completed is null) await RecordFailedCleanupAsync(started, "Vor Ausführung abgebrochen");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            if (completed is not null)
            {
                _model.InvalidateScan("Bereinigung erfolgt; der Verlauf konnte nicht vollständig gespeichert werden.");
                _model.StatusText = $"{completed.DeletedCount} Dateien / {DisplayFormat.Bytes(completed.DeletedBytes)} gelöscht. Speichern des Ergebnisses fehlgeschlagen: {error.Message}";
                MessageBox.Show(this, _model.StatusText, "Ergebnis bitte beachten", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                _model.StatusText = "Bereinigung nicht ausgeführt: " + error.Message;
                if (started is not null) await RecordFailedCleanupAsync(started, error.Message);
            }
        }
        finally { FinishOperation(); }
    }

    private async Task RecordFailedCleanupAsync(HistoryEntry started, string message)
    {
        if (_history is null) return;
        try
        {
            await _history.UpsertAsync(started with { CompletedAt = DateTimeOffset.Now, Status = "Nicht ausgeführt", Failed = 1,
                Details = [new HistoryDetail("Bereinigung", "Nicht ausgeführt", message)] });
            await ReloadHistoryAsync();
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { _model.HistoryStatus = "Verlauf konnte nicht gespeichert werden: " + error.Message; }
    }

    private static string Outcome(CleanupFileStatus status) => status switch
    {
        CleanupFileStatus.Deleted => "Gelöscht",
        CleanupFileStatus.Skipped => "Übersprungen",
        CleanupFileStatus.NotAttempted => "Nicht bearbeitet",
        _ => "Fehler"
    };

    private async Task ReloadHistoryAsync()
    {
        if (_history is null) { _model.HistoryStatus = "Lokaler Verlauf ist nicht verfügbar. Änderungen sind gesperrt."; return; }
        try { _model.ShowHistory(await _history.LoadAsync(_lifetime.Token)); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { _model.HistoryStatus = "Verlauf kann nicht gelesen werden: " + error.Message; }
    }

    private async void RefreshHistory_Click(object sender, RoutedEventArgs e) => await ReloadHistoryAsync();

    private async void ExportHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_model.IsBusy || _history is null) return;
        var dialog = new SaveFileDialog { Title = "Verlauf exportieren", Filter = "JSON-Datei (*.json)|*.json", DefaultExt = ".json", AddExtension = true,
            FileName = $"Win11Cleaner-Verlauf-{DateTime.Now:yyyy-MM-dd}.json" };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            var entries = await _history.LoadAsync(_lifetime.Token);
            await File.WriteAllTextAsync(dialog.FileName, ActionHistoryStore.ToJson(entries), _lifetime.Token);
            _model.HistoryStatus = "Verlauf in die ausgewählte JSON-Datei exportiert.";
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { _model.HistoryStatus = "Export fehlgeschlagen: " + error.Message; }
    }
}
