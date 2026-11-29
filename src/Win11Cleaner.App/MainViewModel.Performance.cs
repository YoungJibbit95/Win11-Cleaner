using System.Collections.ObjectModel;
using Win11Cleaner.Windows.Optimization;
using Win11Cleaner.Windows.Startup;

namespace Win11Cleaner.App;

public sealed class BackgroundCandidateViewModel(BackgroundCandidate candidate) : ObservableObject
{
    private bool _isSelected;
    public BackgroundCandidate Candidate { get; } = candidate;
    public int Pid => Candidate.Pid;
    public string Name => Candidate.Name;
    public bool IsEligible => Candidate.IsEligible;
    public string Reason => Candidate.Reason;
    public bool IsSelected
    {
        get => _isSelected;
        set => Set(ref _isSelected, IsEligible && value);
    }
}

public sealed record StartupViewModel(StartupEntry Entry)
{
    public string Name => Entry.Name;
    public string Source => Entry.Location;
    public string State => Entry.IsNotice ? "Information" : Entry.IsEnabled ? "Eingetragen" : "Entfernt";
    public string Reason => Entry.Explanation;
}

public sealed partial class MainViewModel
{
    private int _profileIndex;
    private bool _backgroundAvailable;
    private bool _recoveryChecked;
    private int _activeProfileCount;
    private bool _startupAvailable;
    private StartupViewModel? _selectedStartup;
    private string _profileStatus = "Noch kein Profil angewendet.";
    private string _profileResults = "";
    private string _startupStatus = "Einträge werden bei Bedarf gelesen.";
    private string _measurementSummary = "Noch kein Vorher-/Nachher-Vergleich";
    private string _measurementDetail = "Nach einer Profiländerung werden CPU-Messwerte verglichen. Ähnliche Arbeitslast ist Voraussetzung für einen sinnvollen Vergleich; FPS und Temperaturen werden daraus nicht abgeleitet.";

    public ObservableCollection<BackgroundCandidateViewModel> BackgroundCandidates { get; } = [];
    public ObservableCollection<StartupViewModel> StartupEntries { get; } = [];
    public int ProfileIndex
    {
        get => _profileIndex;
        set { if (Set(ref _profileIndex, Math.Clamp(value, 0, 1))) Changed(nameof(ProfileDetail)); }
    }
    public BackgroundProfile Profile => ProfileIndex == 1 ? BackgroundProfile.Gaming : BackgroundProfile.Desktop;
    public string ProfileDetail => ProfileIndex == 1
        ? "Gaming: Ausgewählte Hintergrundprogramme erhalten EcoQoS. Normale CPU-Priorität wird zusätzlich auf „Unter normal“ gesenkt. Downloads und Synchronisierung können langsamer werden."
        : "Desktop: Ausgewählte Hintergrundprogramme erhalten Windows-EcoQoS für energieeffizientere Ausführung. Ihre CPU-Priorität bleibt unverändert. Synchronisierung kann langsamer werden.";
    public string ProfileStatus { get => _profileStatus; set => Set(ref _profileStatus, value); }
    public string ProfileResults { get => _profileResults; set => Set(ref _profileResults, value); }
    public string StartupStatus { get => _startupStatus; set => Set(ref _startupStatus, value); }
    public string MeasurementSummary { get => _measurementSummary; set => Set(ref _measurementSummary, value); }
    public string MeasurementDetail { get => _measurementDetail; set => Set(ref _measurementDetail, value); }
    public bool CanRefreshBackground => !IsBusy && _backgroundAvailable && _recoveryChecked;
    public bool CanApplyProfile => CanRefreshBackground && _activeProfileCount == 0 && BackgroundCandidates.Any(row => row.IsSelected && row.IsEligible);
    public bool CanRestoreProfile => !IsBusy && _backgroundAvailable && _activeProfileCount > 0;
    public bool CanRefreshStartup => !IsBusy && _startupAvailable;
    public bool CanDisableStartup => CanRefreshStartup && SelectedStartup?.Entry.CanDisable == true;
    public bool CanRestoreStartup => CanRefreshStartup && SelectedStartup?.Entry.CanRestore == true;
    public string StartupCommand => SelectedStartup?.Entry.Command ?? "Wähle einen Eintrag, um seinen hinterlegten Startbefehl zu sehen.";
    public string RestoreStartupLabel => SelectedStartup?.Entry is { IsEnabled: true, BackupId: not null }
        ? "Sicherung abschließen" : "Autostart wiederherstellen";
    public StartupViewModel? SelectedStartup
    {
        get => _selectedStartup;
        set
        {
            if (!Set(ref _selectedStartup, value)) return;
            Changed(nameof(StartupCommand));
            Changed(nameof(RestoreStartupLabel));
            RefreshActionAvailability();
        }
    }

    public void ConfigurePerformance(bool backgroundAvailable, bool startupAvailable)
    {
        _backgroundAvailable = backgroundAvailable;
        _startupAvailable = startupAvailable;
        RefreshActionAvailability();
    }

    public void SetProfileState(int activeCount, bool recoveryChecked)
    {
        _activeProfileCount = activeCount;
        _recoveryChecked = recoveryChecked;
        RefreshActionAvailability();
    }

    public void ShowBackgroundCandidates(IReadOnlyList<BackgroundCandidate> candidates)
    {
        BackgroundCandidates.Clear();
        foreach (var candidate in candidates)
        {
            var row = new BackgroundCandidateViewModel(candidate);
            row.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(BackgroundCandidateViewModel.IsSelected)) Changed(nameof(CanApplyProfile));
            };
            BackgroundCandidates.Add(row);
        }
        if (_activeProfileCount == 0)
            ProfileStatus = candidates.Count == 0
                ? "Kein unterstütztes Hintergrundprogramm gefunden. Es wird nichts verändert."
                : $"{candidates.Count} unterstützte Prozesse gefunden. Wähle bewusst aus, welche im Hintergrund arbeiten sollen.";
        RefreshActionAvailability();
    }

    public void ShowStartup(IReadOnlyList<StartupEntry> entries)
    {
        var selectedId = SelectedStartup?.Entry.Id;
        StartupEntries.Clear();
        foreach (var entry in entries) StartupEntries.Add(new(entry));
        SelectedStartup = StartupEntries.FirstOrDefault(row => row.Entry.Id == selectedId) ?? StartupEntries.FirstOrDefault();
        StartupStatus = $"{entries.Count} Run-Einträge und Sicherungen · „Eingetragen“ beschreibt diese Autostartquelle. Weitere Quellen und Windows-Freigaben prüfst du in den Windows-Einstellungen.";
        RefreshActionAvailability();
    }

    private void RefreshActionAvailability()
    {
        foreach (var property in new[] { nameof(CanRefreshBackground), nameof(CanApplyProfile), nameof(CanRestoreProfile),
                     nameof(CanRefreshStartup), nameof(CanDisableStartup), nameof(CanRestoreStartup) }) Changed(property);
    }
}
