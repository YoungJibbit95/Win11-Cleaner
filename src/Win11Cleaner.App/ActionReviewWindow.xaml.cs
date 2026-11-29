using System.Windows;

namespace Win11Cleaner.App;

public sealed record ActionReviewItem(string Name, string Details);

public sealed record ActionReviewModel(
    string Title,
    string Summary,
    string Notes,
    IReadOnlyList<ActionReviewItem> Items,
    string ConfirmLabel,
    string AcknowledgementText = "Ich habe die Änderungen geprüft und möchte sie anwenden.");

/// <summary>
/// Shows an immutable display snapshot and collects explicit consent. This window
/// never changes a process, registry value or file; the caller revalidates its own
/// prepared operation after ShowDialog returns true.
/// </summary>
public partial class ActionReviewWindow : Window
{
    public ActionReviewWindow(ActionReviewModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(model.Items);
        var items = Array.AsReadOnly(model.Items.ToArray());
        if (items.Any(item => item is null))
            throw new ArgumentException("Die Änderungsvorschau enthält einen ungültigen Eintrag.", nameof(model));
        InitializeComponent();
        DataContext = model with { Items = items };
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        if (Acknowledgement.IsChecked == true)
            DialogResult = true;
    }
}
