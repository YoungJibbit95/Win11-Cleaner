using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Win11Cleaner.Core.Cleanup;
using Win11Cleaner.Core.History;
using Win11Cleaner.Windows;
using Win11Cleaner.Windows.Cleanup;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;
    private readonly NativeCleanupService _cleanup = new();
    private readonly ActionHistoryStore? _history;
    private readonly SystemMonitor _system = new();
    private readonly ProcessMonitor _processes = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _operation;
    private Task _samplingTask = Task.CompletedTask;
    private bool _resetSystem;
    private bool _resetProcesses;
    private readonly bool _smokeMode;
    private bool _loaded;
    private string _page = "overview";
    private bool _closeAfterOperation;

    public MainWindow(bool smokeMode = false)
    {
        _smokeMode = smokeMode;
        _model = new(_cleanup.Targets);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        try
        {
            if (!string.IsNullOrWhiteSpace(local)) _history = new(Path.Combine(local, "Win11Cleaner"));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        { _model.HistoryStatus = "Verlauf nicht verfügbar: " + error.Message; }
        InitializePerformance(local);
        InitializeComponent();
        DataContext = _model;
        // Reserve startup before the window can accept a destructive action.
        _model.IsBusy = true;
        _timer.Tick += async (_, _) => await RefreshMetricsAsync();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        _model.IsBusy = false;
        // This reserves the operation synchronously before its first await. Recovery
        // must not lose a race against an analysis started during initial telemetry.
        await RecoverBackgroundAsync();
        if (!_smokeMode) _timer.Start();
        await Task.WhenAll(RefreshMetricsAsync(), ReloadHistoryAsync());
        await LoadPerformancePageAsync();
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OverviewPage is null || StoragePage is null || ProcessesPage is null || AboutPage is null
            || HistoryPage is null || ProfilesPage is null || AutostartPage is null) return;
        var nextPage = (Navigation.SelectedItem as ListBoxItem)?.Tag?.ToString() ?? "overview";
        if (_page != nextPage && nextPage == "processes") _resetProcesses = true;
        _page = nextPage;
        OverviewPage.Visibility = _page == "overview" ? Visibility.Visible : Visibility.Collapsed;
        StoragePage.Visibility = _page == "storage" ? Visibility.Visible : Visibility.Collapsed;
        ProcessesPage.Visibility = _page == "processes" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = _page == "about" ? Visibility.Visible : Visibility.Collapsed;
        HistoryPage.Visibility = _page == "history" ? Visibility.Visible : Visibility.Collapsed;
        ProfilesPage.Visibility = _page == "profiles" ? Visibility.Visible : Visibility.Collapsed;
        AutostartPage.Visibility = _page == "startup" ? Visibility.Visible : Visibility.Collapsed;
        if (_loaded && !_smokeMode) { _ = RefreshMetricsAsync(); _ = LoadPerformancePageAsync(); }
    }

    internal Task RefreshMetricsAsync()
    {
        if (!_samplingTask.IsCompleted) return _samplingTask;
        if (_lifetime.IsCancellationRequested || (WindowState == WindowState.Minimized && _comparisonEpoch is null)) return Task.CompletedTask;
        _samplingTask = CaptureMetricsAsync();
        return _samplingTask;
    }

    private async Task CaptureMetricsAsync()
    {
        try
        {
            var includeProcesses = _page == "processes" && WindowState != WindowState.Minimized;
            var resetSystem = _resetSystem;
            var resetProcesses = _resetProcesses;
            _resetSystem = false; _resetProcesses = false;
            var snapshot = await Task.Run(() =>
            {
                if (resetSystem) _system.Reset();
                if (resetProcesses) _processes.Reset();
                return (_system.Capture(), includeProcesses ? _processes.Capture() : null);
            }, _lifetime.Token);
            if (_lifetime.IsCancellationRequested) return;
            _model.ShowSystem(snapshot.Item1);
            ObserveCpu(snapshot.Item1.MeasuredAt, snapshot.Item1.CpuObservation);
            if (snapshot.Item2 is not null && _page == "processes" && WindowState != WindowState.Minimized && !_resetProcesses)
            {
                _model.ShowProcesses(snapshot.Item2);
                _model.ProcessStatus = _processes.Error ?? $"{snapshot.Item2.Count} Prozesse · {_processes.SkippedProcesses} geschützt oder nicht verfügbar · gemessen {_processes.MeasuredAt?.LocalDateTime:HH:mm:ss}";
                if (_processes.Truncated) _model.ProcessStatus += " · Teilergebnis: Prozesslimit erreicht";
                _model.ProcessStatus += ". CPU-Werte beziehen sich auf die gesamte CPU; neue Prozesse benötigen zwei Messpunkte.";
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            _model.StatusText = "Messung nicht verfügbar: " + error.Message;
        }
    }

    private async void Analyze_Click(object sender, RoutedEventArgs e)
    {
        if (_model.IsBusy) return;
        Navigation.SelectedIndex = 1;
        _model.IsBusy = true;
        _model.BeginScan();
        _model.StatusText = "Speicher wird analysiert. Es werden keine Dateien verändert.";
        var operation = _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var progress = new Progress<ScanProgress>(state =>
        {
            if (_operation == operation) _model.ScanProgressText = $"{state.TargetName} · {DisplayFormat.Count(state.VisitedFiles)} geprüft · {DisplayFormat.Bytes(state.CandidateBytes)} gefunden";
        });
        try
        {
            var result = await _cleanup.AnalyzeAsync(progress, operation.Token);
            _model.ShowScan(result);
            _model.StatusText = result.Truncated ? "Analyse am Aufwandslimit beendet. Die Vorschau zeigt ein Teilergebnis." : "Analyse abgeschlossen. Keine Dateien wurden verändert.";
            if (result.Issues.Count > 0) _model.StatusText += $" {result.Issues.Count} Pfade konnten nicht vollständig geprüft werden.";
        }
        catch (OperationCanceledException)
        {
            _model.InvalidateScan("Analyse abgebrochen. Keine Dateien wurden verändert.");
            _model.StatusText = "Analyse abgebrochen. Keine Dateien wurden verändert.";
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        { _model.InvalidateScan("Analyse konnte nicht abgeschlossen werden."); _model.StatusText = "Analyse nicht möglich: " + error.Message; }
        finally
        {
            FinishOperation();
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => _operation?.Cancel();
    private async void RefreshProcesses_Click(object sender, RoutedEventArgs e) => await RefreshMetricsAsync();
    private void OpenStorageSettings_Click(object sender, RoutedEventArgs e) => OpenSystemPage("ms-settings:storagesense");
    private void OpenTaskManager_Click(object sender, RoutedEventArgs e) => OpenSystemPage(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "Taskmgr.exe"));

    private void OpenSystemPage(string target)
    {
        try { using var process = Process.Start(new ProcessStartInfo(target) { UseShellExecute = true }); }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException)
        { _model.StatusText = "Windows-Seite konnte nicht geöffnet werden: " + error.Message; }
    }

    private void Window_StateChanged(object sender, EventArgs e)
    {
        if (!_loaded) return;
        if (WindowState == WindowState.Minimized)
        {
            if (_comparisonEpoch is null) _timer.Stop();
        }
        else
        {
            if (_comparisonEpoch is null) _resetSystem = true;
            _resetProcesses = true;
            if (!_smokeMode) _timer.Start();
            _ = RefreshMetricsAsync();
        }
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_closingRestore) { e.Cancel = true; return; }
        if (_model.IsBusy)
        {
            e.Cancel = true;
            _closeAfterOperation = true;
            _operation?.Cancel();
            _model.StatusText = "Vorgang wird beendet und das Ergebnis gespeichert. Danach schließt das Fenster.";
            return;
        }
        if (!_closeApproved && !_smokeMode && _background?.HasActiveChanges == true)
        {
            e.Cancel = true;
            _closingRestore = true;
            _closeAfterOperation = false;
            var restored = await RestoreBeforeCloseAsync();
            _closingRestore = false;
            if (restored || MessageBox.Show(this,
                    "Ein Teil der Prozesseinstellungen konnte noch nicht zurückgenommen werden. Die Sicherung bleibt für den nächsten Start erhalten. Trotzdem schließen?\n\n" + _model.ProfileStatus,
                    "Wiederherstellung noch offen", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
            { _closeApproved = true; Close(); }
            return;
        }
        _timer.Stop();
        _profileTimer.Stop();
        _lifetime.Cancel();
        _operation?.Cancel();
    }

    private void FinishOperation()
    {
        _operation?.Dispose(); _operation = null;
        _model.IsBusy = false;
        _model.ScanProgressText = "";
        if (_closeAfterOperation) Dispatcher.BeginInvoke(Close);
    }

    internal void SelectPage(string tag)
    {
        foreach (ListBoxItem item in Navigation.Items)
            if (item.Tag?.ToString() == tag) Navigation.SelectedItem = item;
    }
}
