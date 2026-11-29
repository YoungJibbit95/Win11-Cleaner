using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Win11Cleaner.Core.History;
using Win11Cleaner.Core.Monitoring;
using Win11Cleaner.Windows.Optimization;
using Win11Cleaner.Windows.Startup;

namespace Win11Cleaner.App;

public partial class MainWindow
{
    private BackgroundSessionService? _background;
    private StartupService? _startup;
    private readonly DispatcherTimer _profileTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private Task _foregroundTask = Task.CompletedTask;
    private bool _profileOperation;
    private bool _backgroundReady;
    private bool _backgroundLoaded;
    private bool _startupLoaded;
    private bool _closingRestore;
    private bool _closeApproved;
    private readonly CpuObservationWindow _recentCpu = new();
    private readonly CpuObservationWindow _afterCpu = new();
    private CpuObservationSummary? _beforeCpu;
    private long? _comparisonEpoch;
    private DateTimeOffset _comparisonStartsAt;
    private HistoryEntry? _pendingPerformanceHistory;

    private void InitializePerformance(string local)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(local)) throw new IOException("Der lokale Benutzerordner ist nicht verfügbar.");
            var directory = Path.Combine(local, "Win11Cleaner");
            _background = new(new BackgroundStateStore(directory));
            _startup = new(directory);
        }
        catch (Exception error) when (IsExpectedPerformanceError(error))
        {
            _model.ProfileStatus = "Profile nicht verfügbar: " + error.Message;
            _model.StartupStatus = "Autostart nicht verfügbar: " + error.Message;
        }
        _model.ConfigurePerformance(_background is not null, _startup is not null);
        _profileTimer.Tick += async (_, _) =>
        {
            if (!_foregroundTask.IsCompleted || _profileOperation || _lifetime.IsCancellationRequested) return;
            _foregroundTask = RestoreForegroundAsync();
            await _foregroundTask;
        };
    }

    private async Task RecoverBackgroundAsync()
    {
        if (_background is null) return;
        if (_smokeMode)
        {
            // Rendering must never recover or alter a real user's running processes.
            _backgroundReady = true;
            _model.SetProfileState(0, true);
            return;
        }
        await RunPerformanceOperationAsync(async token =>
        {
            var result = await _background.RecoverAsync(token);
            _backgroundReady = true;
            if (result.Results.Count > 0)
            {
                ShowBackgroundResult(result, "Gesicherte Sitzung geprüft");
                await RecordBackgroundResultAsync(result, "Profilsicherung wiederherstellen");
            }
            else _model.ProfileStatus = "Keine offene Profilsicherung. Wähle ein Profil und passende Hintergrundprogramme.";
        });
    }

    internal async Task LoadPerformancePageAsync()
    {
        if (_model.IsBusy) return;
        if (_page == "profiles" && !_backgroundLoaded && _backgroundReady) await RefreshBackgroundAsync();
        if (_page == "startup" && !_startupLoaded && _startup is not null) await RefreshStartupAsync();
    }

    private async void RefreshBackground_Click(object sender, RoutedEventArgs e) => await RefreshBackgroundAsync();

    private async Task RefreshBackgroundAsync()
    {
        if (_background is null || !_model.CanRefreshBackground) return;
        await RunPerformanceOperationAsync(async token =>
        {
            _model.ShowBackgroundCandidates(await _background.InspectAsync(token));
            _backgroundLoaded = true;
        });
    }

    private async void ApplyProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_background is null || !_model.CanApplyProfile) return;
        var selected = _model.BackgroundCandidates.Where(row => row.IsSelected && row.IsEligible).Select(row => row.Candidate).ToArray();
        var profile = _model.Profile;
        await RunPerformanceOperationAsync(async token =>
        {
            var plan = await _background.PrepareAsync(profile, selected, token);
            if (plan.PreparedCount == 0)
            {
                _model.ProfileStatus = "Keine geeigneten Prozesse in dieser Auswahl. Bitte aktualisieren.";
                _model.ProfileResults = string.Join(Environment.NewLine, plan.Skipped.Select(row => $"{row.Name}: {row.Message}"));
                return;
            }
            var review = new ActionReviewWindow(new(
                $"{profile}-Profil prüfen",
                $"{plan.PreparedCount} Hintergrundprozesse ausgewählt. Die Änderungen gelten für diese laufenden Prozesse.",
                _model.ProfileDetail + " Die Ausgangswerte werden vorab gesichert. Beim Beenden und bei Vordergrundnutzung werden eigene Änderungen zurückgenommen. Nach einem unerwarteten Ende versucht die App dies beim nächsten Start. Lüfter und Energiepläne werden nicht verändert.",
                plan.Candidates.Select(row => new ActionReviewItem(row.Name, $"Prozess {row.Pid} · {row.Reason}")).ToArray(),
                "Profil anwenden")) { Owner = this };
            if (review.ShowDialog() != true) { _model.ProfileStatus = "Profil nicht bestätigt. Keine Änderungen ausgeführt."; return; }
            token.ThrowIfCancellationRequested();
            var started = await StartPerformanceHistoryAsync("profile", $"{profile}-Profil anwenden", token);
            _beforeCpu = _recentCpu.Summarize(DateTimeOffset.Now);
            var result = await _background.ApplyAsync(plan, token);
            ShowBackgroundResult(result, $"{profile}-Profil verarbeitet");
            foreach (var row in _model.BackgroundCandidates) row.IsSelected = false;
            if (result.ChangedCount > 0 && result.ActiveCount > 0) BeginComparison();
            await RecordBackgroundResultAsync(result, started.Summary, started);
        });
    }

    private async void RestoreProfile_Click(object sender, RoutedEventArgs e)
    {
        if (_background is null || !_model.CanRestoreProfile) return;
        await RunPerformanceOperationAsync(async token =>
        {
            // Restoration remains available even if the optional human-readable history is damaged.
            EndComparison("Vergleich beendet: Profil wird zurückgenommen.");
            var result = await _background.RestoreAllAsync(token);
            ShowBackgroundResult(result, "Wiederherstellung verarbeitet");
            await RecordBackgroundResultAsync(result, "Profil zurücknehmen");
        });
    }

    private async Task RestoreForegroundAsync()
    {
        if (_background is null || !_backgroundReady || !_background.HasActiveChanges || _smokeMode) return;
        try
        {
            var result = await _background.RestoreForegroundAsync(_lifetime.Token);
            _profileTimer.Interval = TimeSpan.FromSeconds(result.FailedCount > 0 ? 30 : 2);
            if (result.Results.Count > 0)
            {
                ShowBackgroundResult(result, "Vordergrundnutzung berücksichtigt");
                await RecordBackgroundResultAsync(result, "Profil bei Vordergrundnutzung zurücknehmen");
                EndComparison("Vergleich beendet: Ein behandeltes Programm wurde im Vordergrund genutzt.");
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (IsExpectedPerformanceError(error))
        {
            _profileTimer.Interval = TimeSpan.FromSeconds(30);
            EndComparison("Vergleich beendet: Die Wiederherstellung konnte nicht eindeutig abgeschlossen werden.");
            _model.ProfileStatus = "Automatische Wiederherstellung konnte nicht abgeschlossen werden: " + error.Message;
        }
        finally { UpdateProfileState(); }
    }

    private void ShowBackgroundResult(BackgroundOperationResult result, string title)
    {
        _model.ProfileStatus = $"{title} · {result.ChangedCount} geändert · {result.RestoredCount} zurückgenommen · {result.SkippedCount} ohne Eingriff · {result.FailedCount} Fehler · {result.ActiveCount} Sicherungen offen";
        _model.ProfileResults = string.Join(Environment.NewLine, result.Results.Select(row => $"{row.Name} (PID {row.Pid}): {row.Message}"));
        UpdateProfileState();
    }

    private void UpdateProfileState()
    {
        _model.SetProfileState(_background?.ActiveCount ?? 0, _backgroundReady);
        if (!_smokeMode && _backgroundReady && _background?.HasActiveChanges == true && !_lifetime.IsCancellationRequested) _profileTimer.Start();
        else _profileTimer.Stop();
    }

    private async void RefreshStartup_Click(object sender, RoutedEventArgs e) => await RefreshStartupAsync();

    private async Task RefreshStartupAsync()
    {
        if (_startup is null || !_model.CanRefreshStartup) return;
        await RunPerformanceOperationAsync(async token =>
        {
            _model.ShowStartup(await _startup.GetEntriesAsync(token));
            _startupLoaded = true;
        }, usesBackgroundService: false);
    }

    private async void DisableStartup_Click(object sender, RoutedEventArgs e) => await ChangeStartupAsync(restore: false);
    private async void RestoreStartup_Click(object sender, RoutedEventArgs e) => await ChangeStartupAsync(restore: true);

    private async Task ChangeStartupAsync(bool restore)
    {
        if (_startup is null || _model.SelectedStartup is not { } selected
            || (restore ? !_model.CanRestoreStartup : !_model.CanDisableStartup)) return;
        await RunPerformanceOperationAsync(async token =>
        {
            var completesBackup = restore && selected.Entry.IsEnabled;
            var verb = completesBackup ? "Sicherung abschließen" : restore ? "wiederherstellen" : "deaktivieren";
            var review = new ActionReviewWindow(new(
                completesBackup ? "Autostartsicherung abschließen" : $"Autostart {verb}", selected.Name,
                completesBackup
                    ? "Der ursprüngliche Eintrag ist bereits vorhanden. Wenn er weiterhin exakt der Sicherung entspricht, wird die offene Sicherung abgeschlossen. Andere Einträge werden nicht überschrieben."
                    : restore
                    ? "Der gesicherte Startbefehl wird für die nächste Anmeldung wieder eingetragen. Ein vorhandener Eintrag wird nicht überschrieben. Das Programm wird jetzt nicht gestartet."
                    : "Dieser unterstützte Startbefehl wird gesichert und aus dem Autostart deines Benutzerkontos entfernt. Die Änderung gilt für die nächste Anmeldung. Das laufende Programm bleibt geöffnet; andere Autostartquellen bleiben bestehen.",
                [new ActionReviewItem(selected.Source, selected.Entry.Command)],
                completesBackup ? "Sicherung abschließen" : restore ? "Autostart wiederherstellen" : "Autostart deaktivieren")) { Owner = this };
            if (review.ShowDialog() != true) { _model.StartupStatus = "Änderung nicht bestätigt."; return; }
            token.ThrowIfCancellationRequested();
            var started = await StartPerformanceHistoryAsync("startup", $"Autostart {verb}: {HistoryText(selected.Name, 200)}", token);
            var result = restore
                ? await _startup.RestoreAsync(selected.Entry, token)
                : await _startup.DisableAsync(selected.Entry, token);
            _model.StartupStatus = result.Message;
            await CompleteStartupHistoryAsync(started, selected.Name, result);
            _model.ShowStartup(await _startup.GetEntriesAsync());
            _model.StartupStatus = result.Message;
        }, usesBackgroundService: false);
    }

    private void OpenStartupSettings_Click(object sender, RoutedEventArgs e) => OpenSystemPage("ms-settings:startupapps");

    private async Task RunPerformanceOperationAsync(Func<CancellationToken, Task> action, bool usesBackgroundService = true)
    {
        if (_model.IsBusy) return;
        _model.IsBusy = true;
        if (usesBackgroundService) _profileOperation = true;
        var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        try
        {
            if (usesBackgroundService) await _foregroundTask;
            await action(operation.Token);
        }
        catch (OperationCanceledException)
        {
            _model.StatusText = "Vorgang abgebrochen. Bereits erfolgte Änderungen bleiben protokolliert beziehungsweise zur Wiederherstellung gesichert.";
            await RecordInterruptedPerformanceAsync("Abgebrochen", _model.StatusText);
        }
        catch (Exception error) when (IsExpectedPerformanceError(error))
        {
            _model.StatusText = "Vorgang konnte nicht vollständig abgeschlossen werden: " + error.Message;
            await RecordInterruptedPerformanceAsync("Nicht abgeschlossen", _model.StatusText);
            if (_page == "startup") _model.StartupStatus = _model.StatusText;
            else _model.ProfileStatus = _model.StatusText;
        }
        finally
        {
            if (usesBackgroundService) _profileOperation = false;
            _pendingPerformanceHistory = null;
            UpdateProfileState();
            FinishOperation();
        }
    }

    private async Task<HistoryEntry> StartPerformanceHistoryAsync(string kind, string summary, CancellationToken token)
    {
        if (_history is null) throw new IOException("Der Verlauf ist nicht verfügbar. Es werden keine neuen Änderungen vorgenommen.");
        var entry = new HistoryEntry(Guid.NewGuid(), DateTimeOffset.Now, null, kind, summary, "Gestartet · Ergebnis noch offen", 0, 0, 0, 0, []);
        await _history.UpsertAsync(entry, token);
        _pendingPerformanceHistory = entry;
        return entry;
    }

    private async Task RecordBackgroundResultAsync(BackgroundOperationResult result, string summary, HistoryEntry? started = null)
    {
        if (started is not null) _pendingPerformanceHistory = null;
        if (result.Results.Count == 0 || _history is null) return;
        var entry = started ?? new HistoryEntry(result.Id, result.At, null, "profile", summary, "Gestartet", 0, 0, 0, 0, []);
        try
        {
            await _history.UpsertAsync(entry with
            {
                CompletedAt = result.At, Status = result.FailedCount > 0 ? "Beendet · mit Fehlern" : "Abgeschlossen",
                Changed = result.ChangedCount + result.RestoredCount, Skipped = result.SkippedCount, Failed = result.FailedCount,
                Details = result.Results.Take(100).Select(row => new HistoryDetail(HistoryName(row.Name),
                    BackgroundOutcome(row.Status), HistoryText(row.Message, 512))).ToArray()
            });
            await ReloadHistoryAsync();
        }
        catch (Exception error) when (IsExpectedPerformanceError(error))
        { _model.HistoryStatus = "Die Prozessaktion wurde verarbeitet; ihr Verlauf konnte nicht gespeichert werden: " + error.Message; }
    }

    private async Task CompleteStartupHistoryAsync(HistoryEntry started, string name, StartupActionResult result)
    {
        _pendingPerformanceHistory = null;
        if (_history is null) return;
        try
        {
            await _history.UpsertAsync(started with
            {
                CompletedAt = DateTimeOffset.Now, Status = result.Succeeded ? "Abgeschlossen" : "Nicht abgeschlossen",
                Changed = result.Changed ? 1 : 0, Skipped = result.Succeeded && !result.Changed ? 1 : 0, Failed = result.Succeeded ? 0 : 1,
                Details = [new HistoryDetail(HistoryName(name), result.Changed ? "Geändert" : "Ohne Änderung", HistoryText(result.Message, 512))]
            });
            await ReloadHistoryAsync();
        }
        catch (Exception error) when (IsExpectedPerformanceError(error))
        { _model.HistoryStatus = "Autostartaktion verarbeitet; ihr Verlauf konnte nicht gespeichert werden: " + error.Message; }
    }

    private async Task RecordInterruptedPerformanceAsync(string status, string message)
    {
        var started = _pendingPerformanceHistory;
        _pendingPerformanceHistory = null;
        if (started is null || _history is null) return;
        try
        {
            await _history.UpsertAsync(started with
            {
                CompletedAt = DateTimeOffset.Now, Status = status, Failed = 1,
                Details = [new HistoryDetail("Vorgang", status, HistoryText(message, 512))]
            });
            await ReloadHistoryAsync();
        }
        catch (Exception error) when (IsExpectedPerformanceError(error))
        { _model.HistoryStatus = "Der offene Verlaufseintrag konnte nicht abgeschlossen werden: " + error.Message; }
    }

    private async Task<bool> RestoreBeforeCloseAsync()
    {
        if (_background is null || !_background.HasActiveChanges) return true;
        _model.IsBusy = true;
        _profileOperation = true;
        _profileTimer.Stop();
        EndComparison("Vergleich beendet: Profil wird vor dem Schließen zurückgenommen.");
        try
        {
            await _foregroundTask;
            var result = await _background.RestoreAllAsync();
            ShowBackgroundResult(result, "Profil vor dem Beenden zurücknehmen");
            await RecordBackgroundResultAsync(result, "Profil beim Beenden zurücknehmen");
            return !_background.HasActiveChanges;
        }
        catch (Exception error) when (IsExpectedPerformanceError(error))
        {
            _model.ProfileStatus = "Wiederherstellung vor dem Beenden fehlgeschlagen: " + error.Message;
            return false;
        }
        finally
        {
            _profileOperation = false;
            _model.IsBusy = false;
            UpdateProfileState();
        }
    }

    private void BeginComparison()
    {
        _afterCpu.Clear();
        _comparisonStartsAt = DateTimeOffset.Now;
        _comparisonEpoch = Stopwatch.GetTimestamp();
        _model.MeasurementSummary = "CPU-Beobachtung nach der Änderung · etwa 30 Sekunden";
        _model.MeasurementDetail = _beforeCpu is null
            ? "Vorher lagen noch nicht genug aktuelle Messpunkte vor. Der Nachher-Wert wird trotzdem erfasst; ein Vergleich ist dann nicht verfügbar."
            : $"Vorher: {ObservationText(_beforeCpu)}. Bitte dieselbe Arbeitslast beibehalten. Die Messung läuft kurzzeitig auch bei minimiertem Fenster weiter.";
        if (!_smokeMode) _timer.Start();
    }

    private void ObserveCpu(DateTimeOffset at, CpuObservation? observation)
    {
        _recentCpu.Add(observation);
        if (_comparisonEpoch is not { } epoch) return;
        // A delta crossing the actual profile boundary cannot be a complete after interval.
        if (observation is not null && observation.From < _comparisonStartsAt) return;
        _afterCpu.Add(observation);
        if (Stopwatch.GetElapsedTime(epoch) < TimeSpan.FromSeconds(30) || !_foregroundTask.IsCompleted) return;
        var after = _afterCpu.Summarize(at);
        _comparisonEpoch = null;
        if (after is null)
        {
            _model.MeasurementSummary = "CPU-Vergleich nicht verfügbar";
            _model.MeasurementDetail = "Das Nachher-Fenster enthält nicht genug lückenlose, gültige Messpunkte.";
        }
        else
        {
            _model.MeasurementSummary = _beforeCpu is null
                ? $"Nachher: {DisplayFormat.Percent(after.MeanPercent)} durchschnittliche CPU-Last"
                : $"CPU-Mittel: {DisplayFormat.Percent(_beforeCpu.MeanPercent)} vorher → {DisplayFormat.Percent(after.MeanPercent)} nachher";
            _model.MeasurementDetail = (_beforeCpu is null ? "Vorher: nicht verfügbar. " : $"Vorher: {ObservationText(_beforeCpu)}. ")
                + $"Nachher: {ObservationText(after)}. Beobachtete Gesamtlast; andere Programme und Arbeitslast können den Unterschied erklären. Keine FPS- oder Temperaturmessung.";
        }
        if (WindowState == WindowState.Minimized) _timer.Stop();
    }

    private void EndComparison(string reason)
    {
        if (_comparisonEpoch is null) return;
        _comparisonEpoch = null;
        _model.MeasurementSummary = reason;
        _model.MeasurementDetail = "Für diese Aktion wird kein vollständiger Vorher-/Nachher-Vergleich ausgewiesen.";
        if (WindowState == WindowState.Minimized) _timer.Stop();
    }

    private static string ObservationText(CpuObservationSummary value) =>
        $"{DisplayFormat.Percent(value.MeanPercent)} · {value.Samples} Messpunkte · {value.From.LocalDateTime:HH:mm:ss}–{value.To.LocalDateTime:HH:mm:ss}";
    private static string HistoryName(string value) => HistoryText(value.Replace('/', '_').Replace('\\', '_').Replace(':', '_'), 255);
    private static string HistoryText(string value, int limit)
    {
        var clean = string.Concat(value.Where(character => !char.IsControl(character)));
        return clean.Length > limit ? clean[..limit] : clean;
    }
    private static string BackgroundOutcome(BackgroundResultStatus status) => status switch
    {
        BackgroundResultStatus.Applied => "Angewendet", BackgroundResultStatus.Restored => "Zurückgenommen",
        BackgroundResultStatus.Failed => "Fehler", BackgroundResultStatus.Ended => "Bereits beendet",
        BackgroundResultStatus.ExternalChange => "Fremde Änderung erhalten", _ => "Übersprungen"
    };
    private static bool IsExpectedPerformanceError(Exception error) => error is IOException or InvalidDataException
        or UnauthorizedAccessException or ArgumentException or InvalidOperationException or Win32Exception or NotSupportedException
        or System.Security.SecurityException;
}
