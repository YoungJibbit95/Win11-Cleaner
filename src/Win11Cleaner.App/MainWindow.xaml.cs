using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Win11Cleaner.Core.Cleanup;
using Win11Cleaner.Windows;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _model;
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

    public MainWindow(bool smokeMode = false)
    {
        _smokeMode = smokeMode;
        _model = new(CleanupTargets.CreateDefault());
        InitializeComponent();
        DataContext = _model;
        _timer.Tick += async (_, _) => await RefreshMetricsAsync();
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        if (!_smokeMode) _timer.Start();
        await RefreshMetricsAsync();
    }

    private void Navigation_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (OverviewPage is null || StoragePage is null || ProcessesPage is null || AboutPage is null) return;
        var nextPage = (Navigation.SelectedItem as ListBoxItem)?.Tag?.ToString() ?? "overview";
        if (_page != nextPage && nextPage == "processes") _resetProcesses = true;
        _page = nextPage;
        OverviewPage.Visibility = _page == "overview" ? Visibility.Visible : Visibility.Collapsed;
        StoragePage.Visibility = _page == "storage" ? Visibility.Visible : Visibility.Collapsed;
        ProcessesPage.Visibility = _page == "processes" ? Visibility.Visible : Visibility.Collapsed;
        AboutPage.Visibility = _page == "about" ? Visibility.Visible : Visibility.Collapsed;
        if (_loaded && !_smokeMode) _ = RefreshMetricsAsync();
    }

    internal Task RefreshMetricsAsync()
    {
        if (!_samplingTask.IsCompleted) return _samplingTask;
        if (_lifetime.IsCancellationRequested || WindowState == WindowState.Minimized) return Task.CompletedTask;
        _samplingTask = CaptureMetricsAsync();
        return _samplingTask;
    }

    private async Task CaptureMetricsAsync()
    {
        try
        {
            var includeProcesses = _page == "processes";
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
            if (snapshot.Item2 is not null)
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
        _model.StatusText = "Speicher wird analysiert. Es werden keine Dateien verändert.";
        _operation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var progress = new Progress<ScanProgress>(state => _model.ScanProgressText = $"{state.TargetName} · {DisplayFormat.Count(state.VisitedFiles)} geprüft · {DisplayFormat.Bytes(state.CandidateBytes)} gefunden");
        try
        {
            var result = await new CleanupScanner().ScanAsync(_model.Categories.Select(category => category.Target), progress, _operation.Token);
            _model.ShowScan(result);
            _model.StatusText = result.Truncated ? "Analyse am Aufwandslimit beendet. Die Vorschau zeigt ein Teilergebnis." : "Analyse abgeschlossen. Keine Dateien wurden verändert.";
            if (result.Issues.Count > 0) _model.StatusText += $" {result.Issues.Count} Pfade konnten nicht vollständig geprüft werden.";
        }
        catch (OperationCanceledException) { _model.StatusText = "Analyse abgebrochen. Keine Dateien wurden verändert."; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        { _model.StatusText = "Analyse nicht möglich: " + error.Message; }
        finally
        {
            _operation.Dispose(); _operation = null;
            _model.IsBusy = false;
            _model.ScanProgressText = "";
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
        if (WindowState == WindowState.Minimized) _timer.Stop();
        else { _resetSystem = true; _resetProcesses = true; if (!_smokeMode) _timer.Start(); _ = RefreshMetricsAsync(); }
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _timer.Stop();
        _lifetime.Cancel();
        _operation?.Cancel();
    }

    internal void SelectPage(string tag)
    {
        foreach (ListBoxItem item in Navigation.Items)
            if (item.Tag?.ToString() == tag) Navigation.SelectedItem = item;
    }
}
