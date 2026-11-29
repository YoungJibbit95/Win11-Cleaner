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
            try
            {
                using var identity = WindowsIdentity.GetCurrent();
                var sid = identity.User?.Value ?? throw new InvalidOperationException("Das Benutzerkonto konnte nicht geprüft werden.");
                // Recovery files belong to the user, not to one logon session. A Local
                // mutex would allow two sessions to overwrite each other's saved state.
                _instance = new Mutex(false, @"Global\Win11Cleaner-" + sid);
                try { _ownsInstance = _instance.WaitOne(0); }
                catch (AbandonedMutexException) { _ownsInstance = true; }
            }
            catch (Exception error) when (error is UnauthorizedAccessException or IOException or InvalidOperationException
                or WaitHandleCannotBeOpenedException)
            {
                MessageBox.Show("Die Sperre für das Benutzerkonto konnte nicht geöffnet werden. Die Anwendung startet nicht, damit Wiederherstellungsdaten geschützt bleiben.\n\n" + error.Message,
                    "Win11 Cleaner", MessageBoxButton.OK, MessageBoxImage.Warning);
                Shutdown(1); return;
            }
            if (!_ownsInstance)
            {
                MessageBox.Show("Win11 Cleaner ist für dieses Benutzerkonto bereits geöffnet, möglicherweise in einer anderen Windows-Anmeldesitzung.", "Win11 Cleaner", MessageBoxButton.OK, MessageBoxImage.Information);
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
        Resources["SelectionBrush"] = SystemColors.WindowBrush;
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
