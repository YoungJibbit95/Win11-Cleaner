using System.Windows;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.App;

public partial class MainWindow
{
    private async void ReadGpuTemperatures_Click(object sender, RoutedEventArgs e) => await ReadGpuTemperaturesAsync();

    // Separate from the normal metrics timer: no query at startup, page switch,
    // or minimize. A slow driver never blocks the dispatcher or starts a second query.
    internal async Task ReadGpuTemperaturesAsync(Func<GpuTemperatureSnapshot>? reader = null, TimeSpan? timeout = null)
    {
        if (!_model.CanReadGpuTemperature || _lifetime.IsCancellationRequested) return;
        _model.GpuReading = true;
        _model.ClearGpuReadings("Grafiktreiber wird einmalig abgefragt …");
        Func<GpuTemperatureSnapshot> capture = reader ?? GpuTemperatureMonitor.Capture;
        var task = Task.Run(capture);
        // Observe an eventual driver exception even if the window closes first.
        _ = task.ContinueWith(failed => { _ = failed.Exception; },
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
        try
        {
            var result = await task.WaitAsync(timeout ?? TimeSpan.FromSeconds(8), _lifetime.Token);
            if (!_lifetime.IsCancellationRequested) _model.ShowGpuReadings(result);
        }
        catch (TimeoutException)
        {
            if (_lifetime.IsCancellationRequested) return;
            _model.ClearGpuReadings("Zeitlimit erreicht. Der Treiberaufruf läuft noch; keine zweite Abfrage möglich.");
            try { await task.WaitAsync(_lifetime.Token); }
            catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return; }
            catch (Exception) { /* The late result is intentionally discarded. */ }
            if (!_lifetime.IsCancellationRequested)
                _model.ClearGpuReadings("Zeitlimit erreicht. Die alte Abfrage ist beendet; du kannst erneut abfragen.");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!_lifetime.IsCancellationRequested)
                _model.ClearGpuReadings("Grafiktreiber konnte nicht abgefragt werden. Keine Temperaturwerte verfügbar.");
        }
        finally
        {
            if (!_lifetime.IsCancellationRequested) _model.GpuReading = false;
        }
    }
}
