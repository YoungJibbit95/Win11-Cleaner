using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Win11Cleaner.Core.Cleanup;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.App;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Changed(name);
        return true;
    }
}

public static class DisplayFormat
{
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    public static string Bytes(double value)
    {
        string[] units = ["B", "KiB", "MiB", "GiB", "TiB"];
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
        return value.ToString(unit == 0 ? "N0" : "N1", German) + " " + units[unit];
    }
    public static string Percent(double? value) => value.HasValue ? value.Value.ToString("N1", German) + " %" : "—";
    public static string Count(int value) => value.ToString("N0", German);
}

public sealed class CategoryViewModel(CleanupTarget target) : ObservableObject
{
    private bool _isSelected;
    public CleanupTarget Target { get; } = target;
    public string Id => Target.Id;
    public string Name => Target.Name;
    public string Description => Target.Description;
    public string SizeText { get; private set; } = "—";
    public string CountText { get; private set; } = "Noch nicht analysiert";
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public void Update(IEnumerable<CleanupCandidate> candidates)
    {
        var files = candidates.ToList();
        SizeText = DisplayFormat.Bytes(files.Sum(file => file.Length));
        CountText = $"{DisplayFormat.Count(files.Count)} Dateien";
        Changed(nameof(SizeText)); Changed(nameof(CountText));
    }
}

public sealed record CandidateViewModel(CleanupCandidate Candidate)
{
    public string Name => System.IO.Path.GetFileName(Candidate.FullPath);
    public string Path => Candidate.FullPath;
    public string SizeText => DisplayFormat.Bytes(Candidate.Length);
    public string ModifiedText => Candidate.LastWriteTimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
}

public sealed record ProcessViewModel(ProcessSnapshot Snapshot)
{
    public int Pid => Snapshot.Pid;
    public string Name => Snapshot.Name;
    public string CpuText => DisplayFormat.Percent(Snapshot.CpuPercent);
    public string MemoryText => DisplayFormat.Bytes(Snapshot.WorkingSetBytes);
}

public sealed class MainViewModel : ObservableObject
{
    private bool _isBusy;
    private string _statusText = "Bereit. Die Analyse verändert keine Dateien.";
    private string _scanProgressText = "";
    private string _processStatus = "Noch keine Prozessmessung. CPU-Werte benötigen zwei Messpunkte.";
    private CategoryViewModel? _selectedCategory;
    private readonly Queue<double> _cpuHistory = new();
    public CleanupScan? Scan { get; private set; }
    public string CpuText { get; private set; } = "—";
    public string CpuCaption { get; private set; } = "Erste Messung wird vorbereitet";
    public string MemoryText { get; private set; } = "—";
    public string MemoryCaption { get; private set; } = "Arbeitsspeicher";
    public string DiskText { get; private set; } = "—";
    public string DiskCaption { get; private set; } = "Systemlaufwerk";
    public string LastSampleText { get; private set; } = "Noch keine Messung";
    public string ScanSummary { get; private set; } = "Noch nicht analysiert";
    public string ScanDetail { get; private set; } = "Eine Analyse zeigt alte temporäre Dateien und Fehlerberichte. Du behältst die Kontrolle.";
    public PointCollection CpuHistory { get; private set; } = [];
    public bool IsBusy { get => _isBusy; set { if (Set(ref _isBusy, value)) { Changed(nameof(CanScan)); Changed(nameof(CanCancel)); } } }
    public bool CanScan => !IsBusy;
    public bool CanCancel => IsBusy;
    public string StatusText { get => _statusText; set => Set(ref _statusText, value); }
    public string ScanProgressText { get => _scanProgressText; set => Set(ref _scanProgressText, value); }
    public string ProcessStatus { get => _processStatus; set => Set(ref _processStatus, value); }
    public ObservableCollection<CategoryViewModel> Categories { get; } = [];
    public ObservableCollection<CandidateViewModel> Files { get; } = [];
    public ObservableCollection<ProcessViewModel> Processes { get; } = [];
    public CategoryViewModel? SelectedCategory
    {
        get => _selectedCategory;
        set { if (Set(ref _selectedCategory, value)) RefreshFiles(); }
    }

    public MainViewModel(IEnumerable<CleanupTarget> targets)
    {
        foreach (var target in targets) Categories.Add(new(target));
        SelectedCategory = Categories.FirstOrDefault();
    }

    public void ShowSystem(SystemSnapshot snapshot)
    {
        CpuText = DisplayFormat.Percent(snapshot.CpuPercent);
        CpuCaption = snapshot.CpuPercent.HasValue ? "Gesamte CPU · letzte Messungen" : "Zweite Messung wird abgewartet";
        var used = snapshot.TotalMemoryBytes - Math.Min(snapshot.AvailableMemoryBytes, snapshot.TotalMemoryBytes);
        MemoryText = snapshot.TotalMemoryBytes == 0 ? "—" : DisplayFormat.Percent(100d * used / snapshot.TotalMemoryBytes);
        MemoryCaption = snapshot.TotalMemoryBytes == 0 ? "Nicht verfügbar" : $"{DisplayFormat.Bytes(used)} von {DisplayFormat.Bytes(snapshot.TotalMemoryBytes)}";
        DiskText = snapshot.DiskFreeBytes.HasValue ? DisplayFormat.Bytes(snapshot.DiskFreeBytes.Value) : "—";
        DiskCaption = snapshot.DiskTotalBytes.HasValue ? $"frei auf {snapshot.DiskName} · {DisplayFormat.Bytes(snapshot.DiskTotalBytes.Value)} gesamt" : "Laufwerk nicht verfügbar";
        LastSampleText = $"Gemessen um {snapshot.MeasuredAt.LocalDateTime:HH:mm:ss}";
        if (snapshot.CpuPercent is { } cpu)
        {
            _cpuHistory.Enqueue(cpu);
            while (_cpuHistory.Count > 60) _cpuHistory.Dequeue();
            CpuHistory = new(_cpuHistory.Select((value, index) => new Point(index * 600d / 59, 180 - value * 1.8)));
        }
        foreach (var property in new[] { nameof(CpuText), nameof(CpuCaption), nameof(MemoryText), nameof(MemoryCaption), nameof(DiskText), nameof(DiskCaption), nameof(LastSampleText), nameof(CpuHistory) }) Changed(property);
        if (snapshot.Error is not null) StatusText = snapshot.Error;
    }

    public void ShowScan(CleanupScan scan)
    {
        Scan = scan;
        foreach (var category in Categories) category.Update(scan.Candidates.Where(file => file.TargetId == category.Id));
        ScanSummary = DisplayFormat.Bytes(scan.Candidates.Sum(file => file.Length));
        ScanDetail = $"{DisplayFormat.Count(scan.Candidates.Count)} Dateien · Analyse {scan.CreatedAt.LocalDateTime:HH:mm} · {scan.Elapsed.TotalSeconds:N1} s";
        if (scan.Truncated) ScanDetail += " · begrenztes Teilergebnis";
        if (scan.Issues.Count > 0) ScanDetail += $" · {scan.Issues.Count} Hinweise";
        Changed(nameof(ScanSummary)); Changed(nameof(ScanDetail));
        RefreshFiles();
    }

    public void ShowProcesses(IReadOnlyList<ProcessSnapshot> snapshots)
    {
        Processes.Clear();
        foreach (var process in snapshots.OrderByDescending(item => item.CpuPercent ?? -1).ThenByDescending(item => item.WorkingSetBytes)) Processes.Add(new(process));
    }

    private void RefreshFiles()
    {
        Files.Clear();
        if (Scan is null || SelectedCategory is null) return;
        foreach (var file in Scan.Candidates.Where(file => file.TargetId == SelectedCategory.Id).OrderByDescending(file => file.Length)) Files.Add(new(file));
    }
}
