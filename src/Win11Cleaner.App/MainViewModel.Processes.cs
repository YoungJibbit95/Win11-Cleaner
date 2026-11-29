using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Data;
using Win11Cleaner.Windows.Monitoring;

namespace Win11Cleaner.App;

/// <summary>One UI row per observed process identity. Counter updates never replace a surviving row.</summary>
public sealed class ProcessViewModel(ProcessSnapshot snapshot) : ObservableObject
{
    public ProcessSnapshot Snapshot { get; private set; } = snapshot;
    public int Pid => Snapshot.Pid;
    public DateTime StartTimeUtc => Snapshot.StartTimeUtc;
    public string Name => Snapshot.Name;
    public double CpuSortValue => Snapshot.CpuPercent ?? -1;
    public long WorkingSetBytes => Snapshot.WorkingSetBytes;
    public string CpuText => DisplayFormat.Percent(Snapshot.CpuPercent);
    public string MemoryText => DisplayFormat.Bytes(WorkingSetBytes);

    internal void Update(ProcessSnapshot next)
    {
        if (next.Pid != Pid || next.StartTimeUtc != StartTimeUtc)
            throw new ArgumentException("Die Prozessidentität darf sich nicht ändern.", nameof(next));
        var old = Snapshot;
        Snapshot = next;
        if (!string.Equals(old.Name, next.Name, StringComparison.Ordinal))
            Changed(nameof(Name));
        if (old.CpuPercent != next.CpuPercent)
        {
            Changed(nameof(CpuSortValue));
            Changed(nameof(CpuText));
        }
        if (old.WorkingSetBytes != next.WorkingSetBytes)
        {
            Changed(nameof(WorkingSetBytes));
            Changed(nameof(MemoryText));
        }
    }
}

public sealed partial class MainViewModel
{
    private string _processSearch = string.Empty;
    private string _processVisibleText = "Noch keine Prozesse erfasst";
    private string _processSelfText = "Win11 Cleaner selbst: noch keine Messung";
    private readonly ObservableCollection<ProcessViewModel> _processRows = [];
    public ICollectionView ProcessView { get; }
    public string ProcessSearch
    {
        get => _processSearch;
        set
        {
            if (!Set(ref _processSearch, value ?? string.Empty)) return;
            ProcessView.Refresh();
            RefreshProcessCount();
        }
    }
    public string ProcessVisibleText { get => _processVisibleText; private set => Set(ref _processVisibleText, value); }
    public string ProcessSelfText { get => _processSelfText; private set => Set(ref _processSelfText, value); }

    private ICollectionView CreateProcessView()
    {
        var view = new ListCollectionView(_processRows);
        view.Filter = item => item is ProcessViewModel row && MatchesProcess(row);
        view.SortDescriptions.Add(new(nameof(ProcessViewModel.CpuSortValue), ListSortDirection.Descending));
        view.SortDescriptions.Add(new(nameof(ProcessViewModel.WorkingSetBytes), ListSortDirection.Descending));
        view.SortDescriptions.Add(new(nameof(ProcessViewModel.Pid), ListSortDirection.Ascending));
        // WPF moves existing items when their numeric sort keys change instead of
        // dropping and recreating every row. The default live sort properties track
        // the currently selected SortDescriptions, including user header sorting.
        view.IsLiveSorting = true;
        view.LiveFilteringProperties.Add(nameof(ProcessViewModel.Name));
        view.IsLiveFiltering = true;
        return view;
    }

    private bool MatchesProcess(ProcessViewModel row)
    {
        var query = _processSearch.Trim();
        return query.Length == 0 || row.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
            || string.Equals(row.Pid.ToString(CultureInfo.InvariantCulture), query, StringComparison.Ordinal);
    }

    private void RefreshProcessCount()
    {
        var count = _processRows.Count(row => MatchesProcess(row));
        ProcessVisibleText = $"{DisplayFormat.Count(count)} von {DisplayFormat.Count(_processRows.Count)} erfassten Prozessen";
    }

    public void ShowProcesses(IReadOnlyList<ProcessSnapshot> snapshots)
    {
        var existing = _processRows.ToDictionary(row => (row.Pid, row.StartTimeUtc));
        var observed = new HashSet<(int, DateTime)>();
        ProcessSnapshot? self = null;
        foreach (var snapshot in snapshots)
        {
            var key = (snapshot.Pid, snapshot.StartTimeUtc);
            if (!observed.Add(key)) continue;
            if (snapshot.Pid == Environment.ProcessId) self = snapshot;
            if (existing.TryGetValue(key, out var row))
                row.Update(snapshot);
            else
                _processRows.Add(new(snapshot));
        }
        // A reused PID must never inherit the old selected row or its counters.
        for (var index = _processRows.Count - 1; index >= 0; index--)
        {
            var row = _processRows[index];
            if (!observed.Contains((row.Pid, row.StartTimeUtc)))
                _processRows.RemoveAt(index);
        }
        RefreshProcessCount();
        ProcessSelfText = self is null
            ? "Win11 Cleaner selbst: Messung nicht verfügbar"
            : $"Win11 Cleaner selbst: CPU {DisplayFormat.Percent(self.CpuPercent)} · RAM {DisplayFormat.Bytes(self.WorkingSetBytes)} (Working Set)";
    }
}
