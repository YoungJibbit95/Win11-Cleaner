using System.Globalization;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.App;

public sealed record GpuTemperatureRow(GpuTemperatureReading Reading)
{
    public string Label => Reading.Label;
    public string Status => Reading.Status;
    public string Temperature => Reading.Celsius is { } value
        ? value.ToString("N1", CultureInfo.GetCultureInfo("de-DE")) + " °C" : "—";
}

public sealed partial class MainViewModel
{
    private bool _gpuReading;
    private string _gpuStatus = "Noch nicht abgefragt. Keine automatische Sensorabfrage.";
    private IReadOnlyList<GpuTemperatureRow> _gpuRows = [];
    public bool GpuReading
    {
        get => _gpuReading;
        set { if (Set(ref _gpuReading, value)) Changed(nameof(CanReadGpuTemperature)); }
    }
    public bool CanReadGpuTemperature => !GpuReading;
    public string GpuStatus { get => _gpuStatus; set => Set(ref _gpuStatus, value); }
    public IReadOnlyList<GpuTemperatureRow> GpuRows { get => _gpuRows; private set => Set(ref _gpuRows, value); }

    public void ClearGpuReadings(string message)
    {
        GpuRows = [];
        GpuStatus = message;
    }

    public void ShowGpuReadings(GpuTemperatureSnapshot snapshot)
    {
        GpuRows = snapshot.Readings.Select(reading => new GpuTemperatureRow(reading)).ToArray();
        GpuStatus = $"Letzte Abfrage: {snapshot.QueriedAt.LocalDateTime:dd.MM.yyyy HH:mm:ss} · {snapshot.Notice}";
    }
}
