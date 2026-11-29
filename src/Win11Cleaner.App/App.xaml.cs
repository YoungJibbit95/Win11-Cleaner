using System.Globalization;
using System.IO;
using System.Security.Principal;
using System.Windows;

namespace Win11Cleaner.App;

public partial class App : Application
{
    private Mutex? _instance;
    private bool _ownsInstance;
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
        var smoke = e.Args.Length == 2 && e.Args[0] == "--smoke-test";
        if (!smoke)
        {
            using var identity = WindowsIdentity.GetCurrent();
            _instance = new Mutex(true, @"Local\Win11Cleaner-" + identity.User?.Value, out _ownsInstance);
            if (!_ownsInstance)
            {
                MessageBox.Show("Win11 Cleaner ist bereits geöffnet.", "Win11 Cleaner", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown(); return;
            }
        }
        ApplyContrast();
        if (smoke)
        {
            try { await SmokeTest.RunAsync(Path.GetFullPath(e.Args[1])); Shutdown(0); }
            catch (Exception error)
            {
                Directory.CreateDirectory(e.Args[1]);
                await File.WriteAllTextAsync(Path.Combine(e.Args[1], "smoke-failure.txt"), error.ToString());
                Shutdown(1);
            }
        }
        else
        {
            MainWindow = new MainWindow();
            MainWindow.Show();
        }
    }

    private void ApplyContrast()
    {
        if (!SystemParameters.HighContrast) return;
        foreach (var key in new[] { "WindowBrush", "SidebarBrush", "SurfaceBrush", "RaisedBrush" }) Resources[key] = SystemColors.WindowBrush;
        foreach (var key in new[] { "TextBrush", "SecondaryTextBrush", "MutedTextBrush" }) Resources[key] = SystemColors.WindowTextBrush;
        Resources["SelectionBrush"] = SystemColors.HighlightBrush;
        Resources["BorderBrush"] = SystemColors.WindowTextBrush;
        Resources["AccentBrush"] = SystemColors.HighlightBrush;
        Resources["ButtonBrush"] = SystemColors.ControlBrush;
        Resources["ButtonTextBrush"] = SystemColors.ControlTextBrush;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_ownsInstance) _instance?.ReleaseMutex();
        _instance?.Dispose();
        base.OnExit(e);
    }
}
