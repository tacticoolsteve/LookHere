using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Forms = System.Windows.Forms;
using Path = System.IO.Path;

namespace LookHere;

public partial class MainWindow : Window
{
    readonly string[] pages = ["Home", "Standalone", "Plugin", "Overlay", "Updates", "Settings"];
    readonly string[] icons = ["\uE80F", "\uE72D", "\uE74C", "\uE7F4", "\uE895", "\uE713"];
    readonly StandaloneManager manager;
    readonly string prefsPath = Path.Combine(Install.Root, "launcher.json");
    readonly JsonObject prefs;
    readonly Forms.NotifyIcon tray = new() { Text = "LookHere", Icon = System.Drawing.SystemIcons.Application };
    readonly CancellationTokenSource lifetime = new();
    JsonObject options;
    JsonObject savedOptions;
    Discord? discord;
    Release? latest;
    int page;
    bool busy, checking, preview, exit;
    string checkResult = "Checking GitHub Releases…";

    public MainWindow()
    {
        InitializeComponent();
        prefs = Install.Load(prefsPath);
        options = Install.Options();
        savedOptions = options.DeepClone().AsObject();
        manager = new StandaloneManager(prefs, SavePrefs);
        manager.Changed += OnManagerChanged;
        Build.Text = "Launcher   v" + Install.VersionOf("launcher");
        Theme();
        tray.DoubleClick += (_, _) => Restore();
        tray.ContextMenuStrip = new();
        tray.ContextMenuStrip.Items.Add("Open LookHere", null, (_, _) => Restore());
        tray.ContextMenuStrip.Items.Add("Exit", null, (_, _) => { if (!busy) { exit = true; Close(); } });
        Closing += (_, e) =>
        {
            if (busy && !exit) { e.Cancel = true; return; }
            if (!exit && Flag("tray")) { e.Cancel = true; Hide(); return; }
            manager.Changed -= OnManagerChanged;
            lifetime.Cancel();
            manager.Dispose();
            tray.Dispose();
        };
        ShowPage(0);
    }

    void SavePrefs()
    {
        using var batch = new FileBatch();
        lock (prefs) batch.Text(prefsPath, prefs.ToJsonString());
        batch.Commit();
    }

    bool Flag(string key)
    {
        lock (prefs) return prefs[key]?.GetValue<bool>() ?? false;
    }
    void Theme()
    {
        string[] keys = ["bg", "side", "fg", "dim", "card", "soft", "live"];
        string[] light = ["#F2F2FA", "#E9E9F6", "#161728", "#55566C", "#FFFFFF", "#DEDEF4", "#037551"];
        string[] dark = ["#171820", "#111219", "#F2F2FC", "#ADAFCA", "#21222E", "#313249", "#53D8AE"];
        for (int i = 0; i < keys.Length; i++) Resources[keys[i]] = BrushOf((Flag("light") ? light : dark)[i]);
        tray.Visible = Flag("tray");
    }

    void Preference(string key, bool value)
    {
        if (key == "startup") Install.Startup(value);
        lock (prefs) prefs[key] = value;
        SavePrefs();
        Theme();
    }

    TextBlock? homeStandalone;
    string HomeStatus(StandaloneSnapshot snap) => snap.SignedIn ? "Signed in as " + snap.AccountName
        : snap.OverlayRunning ? "Overlay running"
        : !OverlayInstalled ? "Desktop overlay not installed yet" : "Works without Vencord";

    void OnManagerChanged()
    {
        if (preview) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (preview || busy || !IsLoaded) return;
                if (page == 1) ApplyStandalone(manager.Snapshot);
                else if (page == 0 && homeStandalone != null) homeStandalone.Text = HomeStatus(manager.Snapshot);
            }));
        }
        catch (InvalidOperationException) { }
    }

    static SolidColorBrush BrushOf(string value) => new((Color)ColorConverter.ConvertFromString(value));
    Brush Ink(string name) => (Brush)FindResource(name);
    TextBlock Label(string value, double size = 14, string color = "fg", bool bold = false) =>
        new()
        {
            Text = value,
            FontSize = size,
            Foreground = Ink(color),
            TextWrapping = TextWrapping.Wrap,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            VerticalAlignment = VerticalAlignment.Center
        };

    Button ActionButton(string label, Action action, bool primary = false)
    {
        var button = new Button
        {
            Content = label,
            Background = Ink(primary ? "accent" : "soft"),
            Foreground = primary ? Brushes.White : Ink("fg"),
            VerticalAlignment = VerticalAlignment.Center
        };
        button.Click += (_, _) => { try { action(); } catch (Exception ex) { Error(ex); } };
        return button;
    }

    StackPanel Card()
    {
        var content = new StackPanel();
        Body.Children.Add(new Border
        {
            CornerRadius = new CornerRadius(14),
            Background = Ink("card"),
            Padding = new Thickness(22, 15, 22, 15),
            Margin = new Thickness(0, 0, 0, 12),
            Child = content
        });
        return content;
    }

    TextBlock Row(StackPanel box, string title, string detail, FrameworkElement control)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        DockPanel.SetDock(control, Dock.Right);
        dock.Children.Add(control);
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label(title, 15, "fg", true));
        var description = Label(detail, 13, "dim");
        if (detail.Length > 0) text.Children.Add(description);
        dock.Children.Add(text);
        box.Children.Add(dock);
        return description;
    }

    void Toggle(StackPanel box, string text, bool value, Action<bool> change)
    {
        var check = new CheckBox { Content = text, IsChecked = value };
        check.Click += (_, _) => { try { change(check.IsChecked == true); } catch (Exception ex) { Error(ex); } };
        box.Children.Add(check);
    }

    ComboBox Choice(string[] labels, int index, Action<int> changed)
    {
        var combo = new ComboBox
        {
            ItemsSource = labels,
            SelectedIndex = Math.Clamp(index, 0, labels.Length - 1),
            Padding = new Thickness(8, 6, 8, 6),
            MinWidth = 146
        };
        combo.SelectionChanged += (_, _) => changed(combo.SelectedIndex);
        return combo;
    }

    public void Preview(int index)
    {
        preview = true;
        Body.BeginAnimation(OpacityProperty, null);
        Status.Text = "Connecting";
        ShowPage(index);
    }

    void ShowPage(int index)
    {
        page = index;
        discord = Discord.Detect();
        Nav.Children.Clear();
        Body.Children.Clear();
        Scroll.ScrollToTop();
        for (int i = 0; i < pages.Length; i++)
        {
            int target = i;
            var b = ActionButton("", () => ShowPage(target), page == i);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(new TextBlock
            {
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                Text = icons[i],
                FontSize = 17,
                Margin = new Thickness(0, 2, 14, 0)
            });
            content.Children.Add(new TextBlock { Text = pages[i] });
            b.Content = content;
            b.HorizontalContentAlignment = HorizontalAlignment.Left;
            b.Margin = new Thickness(0, 0, 0, 6);
            b.Padding = new Thickness(15, 13, 8, 13);
            if (page != i) b.Background = Brushes.Transparent;
            Nav.Children.Add(b);
        }
        var header = Label(pages[page], 28, "fg", true);
        header.Margin = new Thickness(0, 0, 0, 20);
        Body.Children.Add(header);
        switch (page)
        {
            case 0: Home(); break;
            case 1: BuildStandalone(); break;
            case 2: Plugin(); break;
            case 3: Overlay(); break;
            case 4: UpdatePage(); break;
            case 5: Settings(); break;
        }
        if (!preview && SystemParameters.ClientAreaAnimation)
            Body.BeginAnimation(OpacityProperty, new DoubleAnimation(.35, 1, TimeSpan.FromMilliseconds(150)));
    }

    bool Ready => Install.VersionOf("plugin") is string installed && Version.TryParse(installed, out var pluginVersion) && pluginVersion >= new Version(0, 2, 0) && discord?.Managed == true && File.Exists(Install.Patcher) && (options["enabled"]?.GetValue<bool>() ?? false);
    string Installed(string key) => Install.VersionOf(key) is string v ? "v" + v : "Not installed";
    bool OverlayInstalled => Install.VersionOf("overlay") != null;
    bool ReadyToPoint => OverlayInstalled && (manager.Snapshot.SignedIn || Ready || manager.Snapshot.OverlayRunning);
    void Home()
    {
        var hero = new Grid { Height = 184, ClipToBounds = true };
        var backdrop = new LinearGradientBrush(BrushOf("#392A85").Color, BrushOf("#6853D6").Color, 15);
        Body.Children.Add(new Border { Child = hero, CornerRadius = new CornerRadius(18), Background = backdrop, Margin = new Thickness(0, 0, 0, 14) });
        var art = new Canvas { Width = 206, HorizontalAlignment = HorizontalAlignment.Right, IsHitTestVisible = false };
        foreach (var r in new[] { 34, 55, 78 })
        {
            var ring = new Ellipse { Width = r * 2, Height = r * 2, Stroke = BrushOf("#45EEEEFF"), StrokeThickness = 1.5 };
            Canvas.SetLeft(ring, 102 - r); Canvas.SetTop(ring, 87 - r); art.Children.Add(ring);
        }
        art.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M100,80 L152,117 L131,121 L142,144 L129,150 L117,127 L100,143 Z"),
            Fill = Brushes.White,
            Stroke = BrushOf("#362675"),
            StrokeThickness = 2
        });
        art.Children.Add(new System.Windows.Shapes.Path
        {
            Data = Geometry.Parse("M77,70 L47,77 L56,66 L44,54 L51,48 L63,60 L75,51 Z"),
            Fill = BrushOf("#FF9CD2"),
            Stroke = Brushes.White,
            StrokeThickness = 1.5
        });
        hero.Children.Add(art);
        var intro = new StackPanel { Margin = new Thickness(25, 23, 0, 0) };
        intro.Children.Add(new TextBlock { Text = ReadyToPoint ? "Ready to point" : "Set up LookHere", FontSize = 25, FontWeight = FontWeights.Bold, Foreground = Brushes.White });
        intro.Children.Add(new TextBlock { Text = ReadyToPoint ? "Watch a stream and hold your pointer key." : "Add shared pointers to Discord streams.", Foreground = BrushOf("#E0DEFF"), Margin = new Thickness(0, 5, 0, 20) });
        var go = ActionButton(ReadyToPoint ? "Launch Discord   ↗" : "Get started   →", () => { if (ReadyToPoint) Launch(); else ShowPage(1); });
        go.Background = Brushes.White; go.Foreground = BrushOf("#382B80"); go.HorizontalAlignment = HorizontalAlignment.Left;
        intro.Children.Add(go);
        hero.Children.Add(intro);
        var box = Card();
        Row(box, "Discord", discord == null ? "Desktop app not detected" : discord.Name + "  " + discord.Version,
            ActionButton(discord == null ? "Get Discord" : "Launch", Launch));
        homeStandalone = Row(box, "Standalone", HomeStatus(manager.Snapshot), ActionButton("Open", () => ShowPage(1), true));
        Row(box, "Desktop overlay", Installed("overlay") + "   ·   " + (Enabled ? "Automatic" : "Manual"),
            ActionButton("Configure", () => ShowPage(3)));
        Row(box, "LookHere plugin (optional)", Installed("plugin") + "   ·   Vencord " + Install.VencordVersion(discord),
            ActionButton("Manage", () => ShowPage(2)));
        Body.Children.Add(Label("Hold " + Binding + " to point. Left-click to ping and release the key to hide.", 14, "dim"));
    }

    string Binding => (options["holdHotkey"]?.ToString() ?? "ShiftLeft").Replace("ShiftLeft", "Left Shift").Replace("ShiftRight", "Right Shift");
    bool Enabled => options["autoLaunchOverlay"]?.GetValue<bool>() ?? true;
    void Launch()
    {
        if (discord != null) discord.Launch();
        else Process.Start(new ProcessStartInfo("https://discord.com/download") { UseShellExecute = true });
    }

    void Plugin()
    {
        var box = Card();
        Row(box, discord?.Name ?? "Discord missing", discord?.Version ?? "Install the Windows desktop app first.", ActionButton(discord == null ? "Download" : "Launch", Launch));
        Row(box, "Vencord", Install.VencordVersion(discord), Label(discord?.Managed == true ? "LookHere build" : "Setup required", 14, "dim"));
        Row(box, "LookHere", Installed("plugin"), ActionButton(Ready ? "Repair" : "Install and enable", Setup, true));
        box.Children.Add(Label("Optional: the Standalone tab works without Vencord. The plugin adds an in-Discord menu and needs Vencord.", 13, "dim"));
        box = Card();
        box.Children.Add(Label("Before installing", 16, "fg", true));
        box.Children.Add(Label("Setup uses Vencord’s installer to connect Discord to a custom build with LookHere. LookHere closes Discord to apply changes and starts it again when done. Existing settings and themes stay in place. Third-party client modifications may violate Discord’s terms.", 14, "dim"));
        Row(box, "Remove LookHere", "Keep your preferences and launcher.", ActionButton("Remove", () =>
        {
            if (Confirm("Remove the LookHere plugin and desktop overlay? LookHere closes Discord to do this and starts it again afterwards.")) RunWork(() => Task.Run(() =>
            {
                var shouldRestart = Install.DiscordRunning();
                var restarted = false;
                try { Install.CloseDiscord(); Install.Uninstall(); }
                finally { restarted = Install.RestartDiscord(shouldRestart); }
                return restarted ? "Removed. Discord restarted." : "Removed.";
            }));
        }));
    }

    string Component(string key) => key == "plugin" ? "Vencord plugin" : key == "overlay" ? "desktop overlay" : "launcher";

    bool Confirm(string text) => MessageBox.Show(this, text, "LookHere", MessageBoxButton.OKCancel, MessageBoxImage.Information) == MessageBoxResult.OK;
    void Setup()
    {
        if (discord == null) { Launch(); return; }
        if (!Confirm("Install or repair LookHere and the desktop overlay? LookHere closes Discord, connects it to the bundled Vencord build and restarts Discord.")) return;
        RunWork(async () =>
        {
            var restarted = await Updates.Apply(["overlay", "plugin"], null, true, Report, true);
            return restarted ? "Installed. Discord restarted." : "Installed. Launch Discord to use LookHere.";
        });
    }
    void Overlay()
    {
        var box = Card();
        Toggle(box, "Start the desktop overlay when I share", Enabled, b => options["autoLaunchOverlay"] = b);
        var modes = new[] { "auto", "monitor", "region" };
        var mode = options["captureMode"]?.ToString() ?? "auto";
        Row(box, "Capture area", "Auto follows the shared window or display.",
            Choice(["Automatic", "Monitor", "Custom region"], Array.IndexOf(modes, mode), i => { options["captureMode"] = modes[i]; ShowPage(3); }));
        var screens = Forms.Screen.AllScreens.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        int monitor = Math.Clamp(options["overlayMonitor"]?.GetValue<int>() ?? 1, 1, screens.Length);
        Row(box, "Monitor", "Also used if Discord omits the display ID.",
            Choice(screens.Select((s, i) => $"{i + 1}    {s.Bounds.Width} × {s.Bounds.Height}").ToArray(), monitor - 1, i => { options["overlayMonitor"] = i + 1; ShowPage(3); }));
        if (mode == "region")
        {
            Row(box, "Custom region", options["region"]?.ToString() ?? "Drag across the capture area.",
                ActionButton("Select area", () =>
                {
                    var rect = RegionPicker.Pick(screens[monitor - 1].Bounds);
                    if (rect != null) options["region"] = rect;
                    ShowPage(3);
                }));
        }
        box = Card();
        string[] keys = ["ShiftLeft", "ShiftRight", "Backquote", "ControlLeft", "AltLeft", "Space", "KeyP", "KeyQ", "KeyX"];
        var hotkey = options["holdHotkey"]?.ToString() ?? "ShiftLeft";
        if (!keys.Contains(hotkey)) keys = [hotkey, .. keys];
        Row(box, "Hold to point", "Used by the standalone overlay too.",
            Choice(keys.Select(k => k.Replace("ShiftLeft", "Left Shift").Replace("ShiftRight", "Right Shift")).ToArray(), Array.IndexOf(keys, hotkey), i => options["holdHotkey"] = keys[i]));
        double[] scales = [.75, 1, 1.25, 1.5, 2];
        Row(box, "Pointer size", "", Choice(["75%", "100%", "125%", "150%", "200%"], Array.IndexOf(scales, options["scale"]?.GetValue<double>() ?? 1), i => options["scale"] = scales[i]));
        Toggle(box, "Show viewer names", options["showNames"]?.GetValue<bool>() ?? true, b => options["showNames"] = b);
        Toggle(box, "Use dots instead of arrows", options["dot"]?.GetValue<bool>() ?? false, b => options["dot"] = b);
        Row(Body, Ready ? "Save with Discord closed" : "Save changes", Ready ? "Settings apply at the next Discord launch." : "Standalone pointers use the new settings right away.", ActionButton("Save changes", () =>
        {
            if (Ready) Install.RequireClosed();
            if (options["captureMode"]?.ToString() == "region" && string.IsNullOrEmpty(options["region"]?.ToString()))
                throw new IOException("Select a region first.");
            using var batch = new FileBatch();
            var changed = new JsonObject();
            foreach (var (key, value) in options)
                if (!JsonNode.DeepEquals(savedOptions[key], value)) changed[key] = value?.DeepClone();
            Install.SaveOptions(batch, changed);
            batch.Commit();
            options = Install.Options();
            savedOptions = options.DeepClone().AsObject();
            manager.Refresh();
            Notice.Text = Ready ? "Saved. Launch Discord to apply your settings." : "Saved. Shared pointers use the new settings now.";
        }, true));
    }

    void UpdatePage()
    {
        var box = Card();
        Row(box, "GitHub Releases", checkResult, ActionButton("Check for updates", () => Check(false), true));
        foreach (var (key, name) in new Dictionary<string, string> { { "launcher", "Launcher" }, { "plugin", "Vencord plugin" }, { "overlay", "Desktop overlay" } })
        {
            var available = latest?.Components[key];
            bool newer = available != null && Updates.Newer(key, available);
            Row(box, name, Installed(key) + (available == null ? "" : "    →    v" + available.Version),
                newer ? ActionButton("Update", () => Update(key)) : Label(available == null ? "—" : Install.VersionOf(key) == null ? "Optional" : "Current", 14, "dim"));
        }
        Toggle(box, "Install compatible updates automatically on launch", Flag("auto"), b => Preference("auto", b));
        box = Card();
        box.Children.Add(Label("Release notes", 16, "fg", true));
        box.Children.Add(Label(latest?.Notes ?? "Notes will appear when a compatible release is available.", 14, "dim"));
    }

    void Settings()
    {
        var box = Card();
        Toggle(box, "Use the light theme", Flag("light"), b => { Preference("light", b); ShowPage(5); });
        Toggle(box, "Start LookHere with Windows", Flag("startup"), b => Preference("startup", b));
        Toggle(box, "Keep LookHere in the system tray when closed", Flag("tray"), b => Preference("tray", b));
        box = Card();
        Row(box, "Diagnostics", "Launcher and overlay logs are stored locally.", ActionButton("Open logs", () => Process.Start(new ProcessStartInfo(Install.Root) { UseShellExecute = true })));
        Row(box, "Relay connection", Relay.Origin, ActionButton("Retry", () => Health()));
        box.Children.Add(Label("If a pointer is offset, select the shared monitor or drag a custom region. Use borderless mode for games. If Discord updates and LookHere disappears, choose Repair on the Plugin tab. Repair closes and restarts Discord for you.", 14, "dim"));
    }

    void Error(Exception ex)
    {
        Install.Log(ex.ToString());
        Notice.Text = ex.GetBaseException().Message;
        Notice.ToolTip = Notice.Text;
    }

    public void Begin(string[] args)
    {
        if (args.Contains("--startup") && Flag("tray")) Hide();
        if (args.Contains("--rollback")) Notice.Text = "Launcher update failed. Restored the previous build.";
        if (!args.Contains("--updated")) try { File.Delete(Path.Combine(Install.App, "LookHereUpdater.exe")); } catch (IOException) { }
        manager.Start();
        _ = Task.Run(() => DiscordTiles.Follow(manager, lifetime.Token));
        Health();
        Check(!args.Contains("--rollback"));
    }

    int healthSequence;
    async void Health()
    {
        int seq = ++healthSequence;
        for (int i = 0; i < 4; i++)
        {
            Status.Text = i == 0 ? "Connecting" : "Reconnecting";
            Indicator.Fill = Ink("dim");
            try
            {
                var health = JsonNode.Parse(await Updates.Client.GetStringAsync(Relay.Origin + "/health", lifetime.Token));
                if (seq != healthSequence) return;
                if (health?["status"]?.ToString() == "ok") { Status.Text = "Relay online"; Indicator.Fill = Ink("live"); return; }
            }
            catch (Exception ex) { Install.Log("Relay check: " + ex.Message); }
            if (seq != healthSequence || lifetime.IsCancellationRequested) return;
            if (i < 3) await Task.Delay(1000 << i);
            if (seq != healthSequence || lifetime.IsCancellationRequested) return;
        }
        Status.Text = "Offline";
    }

    async void Check(bool automatic)
    {
        if (checking || busy) return;
        checking = true;
        checkResult = "Checking…";
        try
        {
            latest = await Updates.Latest();
            checkResult = "Latest release   v" + latest.Version;
            var pending = Updates.Names.Keys.Where(k => Updates.Newer(k, latest.Components[k])).ToArray();
            if (pending.Length > 0) Notice.Text = "Updates available. Open Updates for release notes.";
            if (automatic && Flag("auto") && pending.Length > 0 && !busy && !lifetime.IsCancellationRequested)
            {
                if (pending.Contains("launcher")) Update("launcher");
                else RunWork(async () =>
                {
                    var restarted = await Updates.Apply(pending, latest, false, Report, true);
                    return restarted ? "Updates installed. Discord restarted." : "Updates installed. Open Discord to use them.";
                });
            }
        }
        catch (Exception ex) { checkResult = "No compatible manifest found. Try again later."; Install.Log(ex.Message); }
        finally { checking = false; if (page == 4) ShowPage(4); }
    }

    void Report(double n) => Dispatcher.InvokeAsync(() => Progress.Value = n);
    void Update(string key)
    {
        var name = Component(key);
        RunWork(async () =>
        {
            var restarted = await Updates.Apply([key], latest, false, Report, key != "launcher");
            return "Updated the " + name + "." + (restarted ? " Discord restarted." : " Open Discord to use it.");
        }, key == "launcher");
    }

    async void RunWork(Func<Task<string>> work, bool restart = false)
    {
        if (busy) return;
        busy = true;
        Body.IsEnabled = Nav.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        Notice.Text = "Preparing files…";
        // Stop standalone host/viewer and the overlay child before files or Discord change.
        manager.Suspend();
        try
        {
            var success = await Task.Run(work);
            if (restart) { exit = true; Close(); return; }
            options = Install.Options();
            savedOptions = options.DeepClone().AsObject();
            Notice.Text = success;
            ShowPage(page);
        }
        catch (Exception ex) { Error(ex); }
        finally
        {
            busy = false; Body.IsEnabled = Nav.IsEnabled = true; Progress.Visibility = Visibility.Collapsed;
            if (!exit) { manager.Resume(); if (page == 1) ApplyStandalone(manager.Snapshot); }
        }
    }

    internal void Restore() { Show(); WindowState = WindowState.Normal; Activate(); }
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Dismiss(object sender, RoutedEventArgs e) => Close();
}
