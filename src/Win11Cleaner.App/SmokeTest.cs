using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Win11Cleaner.Windows.Startup;
using Win11Cleaner.Windows.Monitoring;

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
        var checks = new List<string>();
        var captures = new List<string>();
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
                    await CaptureClientAsync(window, output, $"{page}-{(int)size.Item1}.png", captures);
                }
            }
            checks.Add("PASS: all seven pages rendered at window sizes 1280x840 and 1000x700.");
            await CheckGpuAsync(window, output, checks, captures);
            await CheckProcessesAsync(window, output, checks, captures);
            await CheckProfilesAsync(window, output, checks, captures);
            await CheckStartupAsync(window, output, checks, captures);
            await CheckReviewDialogsAsync(window, output, captures);
            checks.Add("PASS: cleanup and settings consent starts unchecked, enables confirmation only when checked, and disables it again when unchecked. Confirmation buttons were never invoked.");
            checks.Add("PASS: both review dialogs rendered at default and minimum sizes, including their scroll bottoms. Cancel, confirm and acknowledgement bounds fit the actual client/root areas and ancestor clips in every capture.");
            listener.Flush();
            var errors = bindingLog.ToString();
            if (!string.IsNullOrWhiteSpace(errors)) throw new InvalidOperationException("WPF binding errors:\n" + errors);
            checks.Add("PASS: no WPF binding errors during navigation, profile selection, startup selection or dialog rendering.");
            checks.Add("DATA: page overview captures use live read-only Windows counters and registrations. Supplemental GPU, process, profile and review rows are explicitly labeled UI tests; the UI smoke does not query native GPU drivers.");
            checks.Add("SAFETY: no cleanup, profile application, profile recovery, startup mutation, command execution or other system change performed.");
            checks.Add("CAPTURES: actual client content at 96 DPI; native window borders are excluded. The dropdown image includes its real popup visual.");
            await File.WriteAllTextAsync(Path.Combine(output, "smoke-result.txt"),
                string.Join(Environment.NewLine, checks.Concat(captures)) + Environment.NewLine);
        }
        finally { PresentationTraceSources.DataBindingSource.Listeners.Remove(listener); }
    }

    private static async Task CheckGpuAsync(MainWindow window, string output, List<string> checks, List<string> captures)
    {
        window.SelectPage("overview");
        var model = (MainViewModel)window.DataContext;
        var page = (ScrollViewer)window.FindName("OverviewPage");
        var button = (Button)window.FindName("ReadGpuButton");
        var panel = (Border)window.FindName("GpuTemperaturePanel");
        panel.BringIntoView();
        await RenderAsync(window);
        if (!button.IsEnabled || model.GpuRows.Count != 0 || !model.GpuStatus.StartsWith("Noch nicht abgefragt", StringComparison.Ordinal))
            throw new InvalidOperationException("GPU sensors must not be queried automatically.");
        await CaptureClientAsync(window, output, "gpu-before-query-1000.png", captures);
        var completion = new TaskCompletionSource<GpuTemperatureSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = window.ReadGpuTemperaturesAsync(() => completion.Task.GetAwaiter().GetResult());
        try
        {
            await RenderAsync(window);
            if (button.IsEnabled || !model.GpuReading || model.GpuRows.Count != 0)
                throw new InvalidOperationException("A pending driver query must disable duplicate requests and clear old values.");
            var duplicateCalled = false;
            await window.ReadGpuTemperaturesAsync(() => { duplicateCalled = true; return new(DateTimeOffset.Now, [], "UI-Test"); });
            if (duplicateCalled) throw new InvalidOperationException("Duplicate GPU read was allowed.");
            completion.SetResult(new(DateTimeOffset.Now,
                [new("ui-test:1", "UI-Test · GPU A", 42.5, "UI-Test · simulierte Anzeige"),
                 new("ui-test:2", "UI-Test · GPU B", null, "UI-Test · nicht verfügbar")],
                "UI-Test · keine echte Sensormessung"));
            await pending;
            panel.BringIntoView();
            await RenderAsync(window);
            if (!button.IsEnabled || model.GpuRows.Count != 2 || model.GpuRows[0].Temperature != "42,5 °C"
                || model.GpuRows[1].Temperature != "—" || !model.GpuStatus.StartsWith("Letzte Abfrage:", StringComparison.Ordinal))
                throw new InvalidOperationException("GPU temperature formatting or read-only result state is wrong.");
            await CaptureClientAsync(window, output, "gpu-results-1000.png", captures);
            await window.ReadGpuTemperaturesAsync(() => new(DateTimeOffset.Now, [], "UI-Test · keine unterstützten Sensoren"));
            if (model.GpuRows.Count != 0 || !model.GpuStatus.Contains("keine unterstützten Sensoren", StringComparison.Ordinal))
                throw new InvalidOperationException("An unsupported query must remove old GPU temperatures.");

            var slow = new TaskCompletionSource<GpuTemperatureSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timed = window.ReadGpuTemperaturesAsync(() => slow.Task.GetAwaiter().GetResult(), TimeSpan.FromMilliseconds(10));
            try
            {
                await Task.Delay(100);
                await RenderAsync(window);
                if (button.IsEnabled || !model.GpuStatus.Contains("Zeitlimit erreicht", StringComparison.Ordinal))
                    throw new InvalidOperationException("Timeout must be visible while a native call is still outstanding.");
                slow.TrySetResult(new(DateTimeOffset.Now, [new("late", "UI-Test · verspätet", 60, "UI-Test")], "UI-Test"));
                await timed;
                if (!button.IsEnabled || model.GpuRows.Count != 0 || !model.GpuStatus.Contains("Zeitlimit erreicht", StringComparison.Ordinal))
                    throw new InvalidOperationException("A late result must be discarded; retry becomes available only after completion.");
            }
            finally { slow.TrySetResult(new(DateTimeOffset.Now, [], "UI-Test")); }
            checks.Add("PASS: GPU query is opt-in; duplicate requests are blocked, missing and timed-out data clear prior readings, late results are discarded. German Celsius formatting and UI-Test fixtures rendered.");
        }
        finally
        {
            completion.TrySetResult(new(DateTimeOffset.Now, [], "UI-Test"));
            model.ClearGpuReadings("Noch nicht abgefragt. Keine automatische Sensorabfrage.");
            page.ScrollToTop();
        }
    }

    private static async Task CheckProcessesAsync(MainWindow window, string output, List<string> checks, List<string> captures)
    {
        window.SelectPage("processes");
        await window.RefreshMetricsAsync();
        await RenderAsync(window);
        var model = (MainViewModel)window.DataContext;
        var grid = (DataGrid)window.FindName("ProcessGrid");
        var search = (TextBox)window.FindName("ProcessSearchBox");
        var original = model.ProcessView.Cast<ProcessViewModel>().Select(row => row.Snapshot).ToArray();
        if (!original.Any(row => row.Pid == Environment.ProcessId) || !model.ProcessSelfText.Contains("Working Set", StringComparison.Ordinal))
            throw new InvalidOperationException("The live process inventory must expose its own measured working set.");
        if (grid.Columns[2].SortMemberPath != nameof(ProcessViewModel.CpuSortValue)
            || grid.Columns[3].SortMemberPath != nameof(ProcessViewModel.WorkingSetBytes))
            throw new InvalidOperationException("CPU and RAM columns must sort numeric counters, not formatted strings.");

        void Search(string text)
        {
            search.SetCurrentValue(TextBox.TextProperty, text);
            search.GetBindingExpression(TextBox.TextProperty)!.UpdateSource();
        }

        try
        {
            Search(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            await RenderAsync(window);
            if (!model.ProcessView.Cast<ProcessViewModel>().Any(row => row.Pid == Environment.ProcessId))
                throw new InvalidOperationException("Searching the actual cleaner PID must keep its live row.");
            await CaptureClientAsync(window, output, "processes-search-1000.png", captures);
            Search("");

            // Inert in-memory rows exercise changing measurements, identity reuse,
            // sorting and filtering without touching the live process monitor.
            var first = new ProcessSnapshot(1000001, DateTime.UnixEpoch, "UI-Test Alpha", 9, 100, false);
            var second = new ProcessSnapshot(1000002, DateTime.UnixEpoch, "UI-Test Beta", 12, 20, false);
            var unknown = new ProcessSnapshot(1000003, DateTime.UnixEpoch, "UI-Test Unknown", null, 40, false);
            model.ShowProcesses([first, second, unknown]);
            await RenderAsync(window);
            var selected = model.ProcessView.Cast<ProcessViewModel>().Single(row => row.Pid == first.Pid);
            grid.SetCurrentValue(Selector.SelectedItemProperty, selected);
            await RenderAsync(window);
            model.ShowProcesses([first with { CpuPercent = 15 }, second, unknown]);
            await RenderAsync(window);
            var sorted = model.ProcessView.Cast<ProcessViewModel>().ToArray();
            if (sorted.Length != 3 || !ReferenceEquals(sorted[0], selected) || sorted[2].Pid != unknown.Pid
                || !ReferenceEquals(grid.SelectedItem, selected))
                throw new InvalidOperationException("A surviving selected process must retain its row while numeric CPU sorting updates.");
            Search("beta");
            await RenderAsync(window);
            if (model.ProcessView.Cast<ProcessViewModel>().Single().Pid != second.Pid)
                throw new InvalidOperationException("Case-insensitive process-name filtering failed.");
            Search("1000003");
            await RenderAsync(window);
            if (model.ProcessView.Cast<ProcessViewModel>().Single().Pid != unknown.Pid)
                throw new InvalidOperationException("Exact PID filtering failed.");
            Search("no-such-ui-test-process");
            await RenderAsync(window);
            if (model.ProcessView.Cast<ProcessViewModel>().Any())
                throw new InvalidOperationException("A search with no matches must not show unrelated rows.");
            Search("");
            using (model.ProcessView.DeferRefresh())
            {
                model.ProcessView.SortDescriptions.Clear();
                model.ProcessView.SortDescriptions.Add(new(nameof(ProcessViewModel.WorkingSetBytes), ListSortDirection.Ascending));
            }
            await RenderAsync(window);
            if (!model.ProcessView.Cast<ProcessViewModel>().Select(row => row.Pid)
                .SequenceEqual(new[] { second.Pid, unknown.Pid, first.Pid }))
                throw new InvalidOperationException("RAM sorting must use byte counts.");
            model.ShowProcesses([first with { StartTimeUtc = first.StartTimeUtc.AddSeconds(1) }, second]);
            await RenderAsync(window);
            if (model.ProcessView.Cast<ProcessViewModel>().Any(row => ReferenceEquals(row, selected) || row.Pid == unknown.Pid))
                throw new InvalidOperationException("Exited processes and reused PIDs must not keep old row identities.");
            checks.Add("PASS: process-name and PID search, no-match state, numeric CPU/RAM sorting, stable selected row, exited process removal and reused PID isolation. Live cleaner working set is displayed without extra process enumeration.");
        }
        finally
        {
            Search("");
            using (model.ProcessView.DeferRefresh())
            {
                model.ProcessView.SortDescriptions.Clear();
                model.ProcessView.SortDescriptions.Add(new(nameof(ProcessViewModel.CpuSortValue), ListSortDirection.Descending));
                model.ProcessView.SortDescriptions.Add(new(nameof(ProcessViewModel.WorkingSetBytes), ListSortDirection.Descending));
                model.ProcessView.SortDescriptions.Add(new(nameof(ProcessViewModel.Pid), ListSortDirection.Ascending));
            }
            model.ShowProcesses(original);
        }
    }

    private static async Task CheckProfilesAsync(MainWindow window, string output, List<string> checks, List<string> captures)
    {
        window.SelectPage("profiles");
        await window.LoadPerformancePageAsync();
        var model = (MainViewModel)window.DataContext;
        var page = (ScrollViewer)window.FindName("ProfilesPage");
        var mode = (ComboBox)window.FindName("ProfileMode");
        page.ScrollToTop();
        await RenderAsync(window);
        if (!mode.IsEnabled || mode.Items.Count != 2 || !BindingOperations.IsDataBound(mode, Selector.SelectedIndexProperty))
            throw new InvalidOperationException("The actual profile selector must be available and bound to both profiles.");
        var detail = Descendants<TextBlock>(page).Single(item =>
            BindingOperations.GetBinding(item, TextBlock.TextProperty)?.Path?.Path == nameof(MainViewModel.ProfileDetail));
        var previousResults = model.ProfileResults;
        var results = Descendants<Expander>(page).Single();
        try
        {
            mode.SetCurrentValue(ComboBox.IsDropDownOpenProperty, true);
            await RenderAsync(window);
            if (mode.Template.FindName("PART_Popup", mode) is not Popup { IsOpen: true, Child: FrameworkElement popup }
                || !popup.IsVisible || popup.ActualWidth <= 0 || popup.ActualHeight <= 0
                || mode.Items.OfType<ComboBoxItem>().Any(item => !item.IsVisible))
                throw new InvalidOperationException("The profile dropdown did not render both options.");
            await CaptureClientAsync(window, output, "profiles-dropdown-1000.png", captures, popup);
            mode.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            mode.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            await RenderAsync(window);
            if (model.ProfileIndex != 1 || !model.ProfileDetail.StartsWith("Gaming:", StringComparison.Ordinal)
                || !model.ProfileDetail.Contains("Unter normal", StringComparison.Ordinal) || detail.Text != model.ProfileDetail)
                throw new InvalidOperationException("Gaming selection must update the model and the visible priority explanation.");
            await CaptureClientAsync(window, output, "profiles-gaming-1000.png", captures);
            mode.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            await RenderAsync(window);
            if (model.ProfileIndex != 0 || !model.ProfileDetail.StartsWith("Desktop:", StringComparison.Ordinal)
                || detail.Text != model.ProfileDetail || !BindingOperations.IsDataBound(mode, Selector.SelectedIndexProperty))
                throw new InvalidOperationException("Returning to Desktop must preserve the two-way selector and explanation bindings.");
            checks.Add("PASS: the actual profile dropdown renders Desktop and Gaming; selecting Gaming updates its visible explanation, then selection returns to Desktop. No background process is selected or changed.");

            // A display-only fixture makes wrapping in the expanded result area visible.
            // It never enters the native service or recovery/history persistence.
            model.ProfileResults = "UI-Test · Ergebnisanzeige, keine Profilaktion ausgeführt.\n" +
                "UI-Test · Eine längere Rückmeldung muss vollständig lesbar bleiben: Hier würden Hinweise zu übersprungenen Programmen und zur Wiederherstellung erscheinen.";
            results.SetCurrentValue(Expander.IsExpandedProperty, true);
            await RenderAsync(window);
            page.ScrollToBottom();
            await RenderAsync(window);
            if (!results.IsExpanded || Math.Abs(page.VerticalOffset - page.ScrollableHeight) > 1)
                throw new InvalidOperationException("The expanded profile results and lower controls must be reachable at minimum size.");
            await CaptureClientAsync(window, output, "profiles-results-bottom-1000.png", captures);
            checks.Add("PASS: expanded, explicitly labeled profile result text and lower controls are reachable at 1000x700.");
        }
        finally
        {
            mode.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            mode.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            results.SetCurrentValue(Expander.IsExpandedProperty, false);
            model.ProfileResults = previousResults;
            page.ScrollToTop();
        }
    }

    private static async Task CheckStartupAsync(MainWindow window, string output, List<string> checks, List<string> captures)
    {
        window.SelectPage("startup");
        await window.LoadPerformancePageAsync();
        await RenderAsync(window);
        var model = (MainViewModel)window.DataContext;
        var page = (ScrollViewer)window.FindName("AutostartPage");
        var grid = (DataGrid)window.FindName("StartupGrid");
        var command = Descendants<TextBox>(page).Single(item =>
            BindingOperations.GetBinding(item, TextBox.TextProperty)?.Path?.Path == nameof(MainViewModel.StartupCommand));
        var previousSelection = model.SelectedStartup;
        var previousStatus = model.StartupStatus;
        StartupViewModel? fixture = null;
        var selected = model.StartupEntries.LastOrDefault(item => !item.Entry.IsNotice);
        if (selected is null)
        {
            // Machines with no Run entries still exercise the actual selection binding.
            // The fixture is visibly labeled and cannot be passed to a startup action.
            fixture = new StartupViewModel(new StartupEntry("smoke:readonly-command", "UI-Test · Befehlsansicht",
                "UI-Test · Schreibgeschützte Textanzeige; kein ausführbarer Startbefehl.", "UI-Test · kein Autostarteintrag",
                false, false, false, "UI-Test · nur Anzeige, keine Registrierung und keine Aktion.", null));
            model.StartupEntries.Add(fixture);
            model.StartupStatus = "UI-Test · Auf diesem PC wurden keine Autostarteinträge gefunden. Diese Testzeile prüft ausschließlich die schreibgeschützte Befehlsansicht.";
            selected = fixture;
        }
        try
        {
            grid.SetCurrentValue(Selector.SelectedItemProperty, selected);
            grid.ScrollIntoView(selected);
            await RenderAsync(window);
            if (!ReferenceEquals(model.SelectedStartup, selected) || !command.IsReadOnly
                || command.Text != selected.Entry.Command
                || BindingOperations.GetBinding(command, TextBox.TextProperty)?.Mode != BindingMode.OneWay)
                throw new InvalidOperationException("Selecting a startup row must display its exact command in a read-only, one-way-bound view.");
            page.ScrollToBottom();
            await RenderAsync(window);
            if (Math.Abs(page.VerticalOffset - page.ScrollableHeight) > 1)
                throw new InvalidOperationException("Startup command details and lower controls must be reachable at minimum size.");
            await CaptureClientAsync(window, output, "startup-selected-bottom-1000.png", captures);
            checks.Add(fixture is null
                ? "PASS: selecting an actual startup entry shows its exact command read-only; command details and lower controls are reachable at 1000x700. No command or action was invoked."
                : "PASS: no live startup entry was available; an explicitly labeled, non-actionable UI fixture verified the exact read-only command binding and lower controls at 1000x700.");
        }
        finally
        {
            if (fixture is not null) model.StartupEntries.Remove(fixture);
            model.SelectedStartup = previousSelection;
            model.StartupStatus = previousStatus;
            page.ScrollToTop();
        }
    }

    private static async Task CheckReviewDialogsAsync(MainWindow window, string output, List<string> captures)
    {
        var review = new CleanupReviewWindow(new CleanupReviewModel()) { Owner = window };
        try
        {
            review.Show();
            await CheckConsentAsync(review, "ConfirmDeleteButton");
            await CaptureClientAsync(review, output, "cleanup-review.png", captures);
            await CaptureMinimumDialogAsync(review, output, "cleanup-review-minimum", captures);
        }
        finally { review.Close(); }

        var actionReview = new ActionReviewWindow(new("Profil prüfen", "UI-Test · keine Prozessänderung",
            "UI-Test · Diese Testvorschau verändert keine Einstellungen.",
            [new ActionReviewItem("UI-Test · Hintergrundprogramm", "UI-Test · Eine längere Änderungsvorschau prüft den Zeilenumbruch bei Mindestgröße. Es werden keine Prozesse angepasst und keine Einstellungen gespeichert.")],
            "Änderung bestätigen")) { Owner = window };
        try
        {
            actionReview.Show();
            await CheckConsentAsync(actionReview, "ConfirmActionButton");
            await CaptureClientAsync(actionReview, output, "action-review.png", captures);
            await CaptureMinimumDialogAsync(actionReview, output, "action-review-minimum", captures);
        }
        finally { actionReview.Close(); }
    }

    private static async Task CheckConsentAsync(Window window, string confirmName)
    {
        await RenderAsync(window);
        var confirm = (Button)window.FindName(confirmName);
        var consent = (CheckBox)window.FindName("Acknowledgement");
        if (confirm.IsEnabled || consent.IsChecked == true)
            throw new InvalidOperationException("Changes must initially require explicit acknowledgement.");
        consent.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        await RenderAsync(window);
        if (!confirm.IsEnabled) throw new InvalidOperationException("Confirmation is not connected to acknowledgement.");
        consent.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        await RenderAsync(window);
        if (confirm.IsEnabled) throw new InvalidOperationException("Clearing acknowledgement must disable confirmation again.");
    }

    private static async Task CaptureMinimumDialogAsync(Window window, string output, string name, List<string> captures)
    {
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        await CaptureClientAsync(window, output, name + ".png", captures);
        var scroll = Descendants<ScrollViewer>((FrameworkElement)window.Content).First(item => Grid.GetRow(item) == 1);
        scroll.ScrollToBottom();
        await RenderAsync(window);
        if (Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) > 1)
            throw new InvalidOperationException("The review dialog scroll bottom must be reachable at minimum size.");
        await CaptureClientAsync(window, output, name + "-bottom.png", captures);
    }

    private static async Task RenderAsync(Window window)
    {
        await window.Dispatcher.InvokeAsync(window.UpdateLayout, DispatcherPriority.Render);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    private static async Task CaptureClientAsync(Window window, string output, string name, List<string> captures,
        FrameworkElement? popup = null)
    {
        await RenderAsync(window);
        if (window.Content is not FrameworkElement root || !root.IsVisible || root.ActualWidth <= 0 || root.ActualHeight <= 0)
            throw new InvalidOperationException("The window client content has not finished layout.");
        var clientBounds = GetClientBounds(window);
        AssertReviewControlsVisible(window, root, clientBounds);
        var width = checked((int)Math.Ceiling(clientBounds.Width));
        var height = checked((int)Math.Ceiling(clientBounds.Height));
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            context.PushClip(new RectangleGeometry(clientBounds));
            context.DrawRectangle(window.Background, null, clientBounds);
            DrawElement(context, root, root.TransformToAncestor(window).Transform(new Point()));
            if (popup is not null)
            {
                // A WPF Popup has a separate native surface. Include its real visual
                // at its client-relative location rather than fabricating dropdown rows.
                var origin = window.PointFromScreen(popup.PointToScreen(new Point()));
                DrawElement(context, popup, origin);
            }
            context.Pop();
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var file = File.Create(Path.Combine(output, name))) encoder.Save(file);
        captures.Add($"CAPTURE: {name} · client {width}x{height}px");
    }

    private static void DrawElement(DrawingContext context, FrameworkElement element, Point origin)
    {
        var size = new Size(element.ActualWidth, element.ActualHeight);
        // VisualBrush absolute viewboxes are in the visual's parent space. Its
        // layout offset already includes Margin; source at that offset so drawing
        // at the real client-relative destination does not apply Margin twice.
        var offset = VisualTreeHelper.GetOffset(element);
        var brush = new VisualBrush(element)
        {
            AutoLayoutContent = false,
            ViewboxUnits = BrushMappingMode.Absolute,
            Viewbox = new Rect(new Point(offset.X, offset.Y), size),
            Stretch = Stretch.Fill
        };
        context.DrawRectangle(brush, null, new Rect(origin, size));
    }

    private static Rect GetClientBounds(Window window)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource source || source.CompositionTarget is null
            || !GetClientRect(source.Handle, out var bounds) || bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top)
            throw new InvalidOperationException("The actual native client area is unavailable for UI verification.");
        var client = new Rect(bounds.Left, bounds.Top, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        client.Transform(source.CompositionTarget.TransformFromDevice);
        return client;
    }

    private static void AssertReviewControlsVisible(Window window, FrameworkElement root, Rect clientBounds)
    {
        var confirmName = window switch
        {
            CleanupReviewWindow => "ConfirmDeleteButton",
            ActionReviewWindow => "ConfirmActionButton",
            _ => null
        };
        if (confirmName is null) return;
        var rootBounds = new Rect(new Point(), root.RenderSize);
        foreach (var name in new[] { "CancelReview", confirmName, "Acknowledgement" })
        {
            if (window.FindName(name) is not FrameworkElement control || !control.IsVisible
                || control.ActualWidth <= 0 || control.ActualHeight <= 0)
                throw new InvalidOperationException($"Review control {name} is not rendered.");
            var localBounds = new Rect(new Point(), control.RenderSize);
            var inRoot = control.TransformToAncestor(root).TransformBounds(localBounds);
            var inClient = control.TransformToAncestor(window).TransformBounds(localBounds);
            if (!ContainsBounds(rootBounds, inRoot) || !ContainsBounds(clientBounds, inClient))
                throw new InvalidOperationException($"Review control {name} is clipped: root={rootBounds}, control/root={inRoot}, client={clientBounds}, control/client={inClient}.");

            for (DependencyObject? ancestor = control; ancestor is Visual visual; ancestor = VisualTreeHelper.GetParent(ancestor))
            {
                if (ancestor is UIElement { IsVisible: false } || VisualTreeHelper.GetOpacity(visual) <= 0)
                    throw new InvalidOperationException($"Review control {name} has an invisible ancestor.");
                var bounds = ReferenceEquals(visual, control) ? localBounds
                    : control.TransformToAncestor(visual).TransformBounds(localBounds);
                var clip = VisualTreeHelper.GetClip(visual);
                if (clip is not null)
                {
                    // A small inset ignores antialiased edges without accepting an
                    // actually hidden button, checkbox or wrapped consent line.
                    bounds.Inflate(-0.5, -0.5);
                    if (clip.FillContainsWithDetail(new RectangleGeometry(bounds)) != IntersectionDetail.FullyContains)
                        throw new InvalidOperationException($"Review control {name} is clipped by {visual.GetType().Name}.");
                }
                if (ReferenceEquals(visual, window)) break;
            }
        }
    }

    private static bool ContainsBounds(Rect outer, Rect inner)
    {
        outer.Inflate(0.5, 0.5);
        return !inner.IsEmpty && outer.Contains(inner);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ClientRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out ClientRect rectangle);

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T match) yield return match;
            foreach (var descendant in Descendants<T>(child)) yield return descendant;
        }
    }
}
