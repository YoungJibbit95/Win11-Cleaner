using System.Windows;
using Win11Cleaner.Core.Cleanup;
using Win11Cleaner.Windows.Cleanup;

namespace Win11Cleaner.App;

public sealed class CleanupReviewModel
{
    public string ReviewTitle { get; init; } = "Bereinigung prüfen";
    public string ReviewSummary { get; init; }
    public string ReviewNotes { get; init; } = "Die bestätigten Dateien werden endgültig gelöscht und nicht in den Papierkorb verschoben. Diese Aktion kann nicht rückgängig gemacht werden. Benutzte oder inzwischen veränderte Dateien werden übersprungen. Die Größe beschreibt logische Dateidaten; der tatsächliche freie Speicherplatz kann abweichen.";
    public string ExpiresText { get; init; }
    public IReadOnlyList<CandidateViewModel> Files { get; init; }

    public CleanupReviewModel(PreparedCleanup plan)
    {
        ReviewSummary = $"{DisplayFormat.Count(plan.PreparedCount)} Dateien · {DisplayFormat.Bytes(plan.TotalBytes)} · {plan.Skipped.Count} bei der Sicherheitsprüfung übersprungen";
        ExpiresText = $"Diese Vorschau gilt bis {plan.ExpiresAt.LocalDateTime:HH:mm:ss}. Jede Datei wird beim Löschen erneut geprüft.";
        Files = plan.Candidates.Select(file => new CandidateViewModel(new CleanupCandidate(file.TargetId, file.FullPath, file.Length,
            file.LastWriteTimeUtc, file.CreationTimeUtc))).ToArray();
    }

    internal CleanupReviewModel()
    {
        ReviewSummary = "UI-Test · keine echte Bereinigung";
        ExpiresText = "Testvorschau – alle Aktionen bleiben deaktiviert.";
        Files = [];
    }
}

public partial class CleanupReviewWindow : Window
{
    public CleanupReviewWindow(CleanupReviewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }
    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (Acknowledgement.IsChecked == true) DialogResult = true;
    }
}
