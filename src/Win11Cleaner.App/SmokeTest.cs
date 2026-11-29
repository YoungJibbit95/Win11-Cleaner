using System.Diagnostics;
using System.IO;
using System.Windows;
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
                foreach (var page in new[] { "overview", "storage", "processes", "about" })
                {
                    window.SelectPage(page);
                    await window.RefreshMetricsAsync();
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
            listener.Flush();
            var errors = bindingLog.ToString();
            if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException("WPF binding errors:\n" + errors);
            await File.WriteAllTextAsync(Path.Combine(output, "smoke-result.txt"), "PASS: all pages rendered at 1280x840 and 1000x700; no binding errors. Live read-only Windows counters used. No cleanup performed.");
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(listener); }
    }
}
