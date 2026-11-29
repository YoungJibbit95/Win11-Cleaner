using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Win11Cleaner.App;

internal static class SmokeTest
{
    internal static async Task RunAsync(string output)
    {
        Directory.CreateDirectory(output);
        using var bindingLog = new StringWriter();
        using var listener = new TextWriterTraceListener(bindingLog);
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
        try
        {
            var window = new MainWindow(smokeMode: true);
            Application.Current.MainWindow = window;
            window.Show();
            await window.RefreshMetricsAsync();
            await Task.Delay(500);
            foreach (var size in new[] { (1280d, 840d), (1000d, 700d) })
            {
                window.Width = size.Item1; window.Height = size.Item2;
                foreach (var page in new[] { "overview", "storage", "processes", "profiles", "startup", "history", "about" })
                {
                    window.SelectPage(page);
                    await window.RefreshMetricsAsync();
                    await window.LoadPerformancePageAsync();
                    await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                    var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(window);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(Path.Combine(output, $"{page}-{(int)size.Item1}.png"));
                    encoder.Save(file);
                }
            }
            var review = new CleanupReviewWindow(new CleanupReviewModel()) { Owner = window };
            review.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var confirm = (Button)review.FindName("ConfirmDeleteButton");
            var consent = (CheckBox)review.FindName("Acknowledgement");
            if (confirm.IsEnabled || consent.IsChecked == true) throw new InvalidOperationException("Deletion must require explicit acknowledgement.");
            consent.IsChecked = true;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (!confirm.IsEnabled) throw new InvalidOperationException("Confirmation is not connected to acknowledgement.");
            consent.IsChecked = false;
            review.UpdateLayout();
            var reviewBitmap = new RenderTargetBitmap((int)review.ActualWidth, (int)review.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            reviewBitmap.Render(review);
            var reviewEncoder = new PngBitmapEncoder();
            reviewEncoder.Frames.Add(BitmapFrame.Create(reviewBitmap));
            using (var file = File.Create(Path.Combine(output, "cleanup-review.png"))) reviewEncoder.Save(file);
            review.Close();
            var actionReview = new ActionReviewWindow(new("Profil prüfen", "UI-Test · keine Prozessänderung",
                "Diese Testvorschau verändert keine Einstellungen.",
                [new ActionReviewItem("Hintergrundprogramm", "Nur eine ausdrücklich gekennzeichnete UI-Testzeile.")], "Änderung bestätigen")) { Owner = window };
            actionReview.Show();
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            var actionConfirm = (Button)actionReview.FindName("ConfirmActionButton");
            var actionConsent = (CheckBox)actionReview.FindName("Acknowledgement");
            if (actionConfirm.IsEnabled || actionConsent.IsChecked == true) throw new InvalidOperationException("Profile and startup changes require explicit consent.");
            actionConsent.IsChecked = true;
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (!actionConfirm.IsEnabled) throw new InvalidOperationException("Profile confirmation is not connected to consent.");
            actionConsent.IsChecked = false;
            actionReview.UpdateLayout();
            var actionBitmap = new RenderTargetBitmap((int)actionReview.ActualWidth, (int)actionReview.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            actionBitmap.Render(actionReview);
            var actionEncoder = new PngBitmapEncoder();
            actionEncoder.Frames.Add(BitmapFrame.Create(actionBitmap));
            using (var file = File.Create(Path.Combine(output, "action-review.png"))) actionEncoder.Save(file);
            actionReview.Close();
            listener.Flush();
            var errors = bindingLog.ToString();
            if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException("WPF binding errors:\n" + errors);
            await File.WriteAllTextAsync(Path.Combine(output, "smoke-result.txt"), "PASS: all seven pages rendered at 1280x840 and 1000x700; no binding errors. Explicit cleanup and settings consent verified. Live read-only Windows counters used. No cleanup, profile recovery or system change performed.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(listener); }
    }
}
