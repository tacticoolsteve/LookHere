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
    readonly string[] pages = ["Streams", "Settings", "Updates"];
    readonly string[] icons = ["\uE72D", "\uE713", "\uE895"];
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
        Build.Text = "LookHere   v" + Install.VersionOf("launcher");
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

    void OnManagerChanged()
    {
        if (preview) return;
        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (preview || busy || !IsLoaded) return;
                if (page == 0) ApplyStandalone(manager.Snapshot);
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
            case 0: BuildStandalone(); break;
            case 1: Settings(); break;
            case 2: UpdatePage(); break;

        }
        if (!preview && SystemParameters.ClientAreaAnimation)
            Body.BeginAnimation(OpacityProperty, new DoubleAnimation(.35, 1, TimeSpan.FromMilliseconds(150)));
    }

    string Binding => (options["holdHotkey"]?.ToString() ?? "ShiftLeft").Replace("ShiftLeft", "Left Shift").Replace("ShiftRight", "Right Shift");

    void Pointer()
    {
        var box = Card();
        string[] keys = ["ShiftLeft", "ShiftRight", "Backquote", "ControlLeft", "AltLeft", "Space", "KeyP", "KeyQ", "KeyX"];
        var hotkey = options["holdHotkey"]?.ToString() ?? "ShiftLeft";
        if (!keys.Contains(hotkey)) keys = [hotkey, .. keys];
        Row(box, "Hold to point", "Hold this key over the video. Click to ping.",
            Choice(keys.Select(k => k.Replace("ShiftLeft", "Left Shift").Replace("ShiftRight", "Right Shift")).ToArray(), Array.IndexOf(keys, hotkey), i => options["holdHotkey"] = keys[i]));
        double[] scales = [.75, 1, 1.25, 1.5, 2];
        Row(box, "Pointer size", "", Choice(["75%", "100%", "125%", "150%", "200%"], Array.IndexOf(scales, options["scale"]?.GetValue<double>() ?? 1), i => options["scale"] = scales[i]));
        Toggle(box, "Show viewer names", options["showNames"]?.GetValue<bool>() ?? true, b => options["showNames"] = b);
        Toggle(box, "Use dots instead of arrows", options["dot"]?.GetValue<bool>() ?? false, b => options["dot"] = b);
        Row(Body, "Apply preferences", "Save to apply the new pointer settings.", ActionButton("Save changes", () =>
        {
            using var batch = new FileBatch();
            var changed = new JsonObject();
            foreach (var (key, value) in options)
                if (!JsonNode.DeepEquals(savedOptions[key], value)) changed[key] = value?.DeepClone();
            Install.SaveOptions(batch, changed);
            batch.Commit();
            options = Install.Options();
            savedOptions = options.DeepClone().AsObject();
            manager.Refresh();
            Notice.Text = "Pointer settings saved.";
        }, true));
    }

    void UpdatePage()
    {
        var box = Card();
        Row(box, "GitHub Releases", checkResult, ActionButton("Check for updates", () => Check(false), true));
        var current = Install.VersionOf("launcher");
        bool newer = latest != null && Updates.Newer("launcher", latest.Components["launcher"]);
        Row(box, "LookHere", "App and overlay   ·   v" + current,
            newer ? ActionButton("Update LookHere", Update, true) : Label(latest == null ? "" : "Up to date", 14, "dim"));
        Toggle(box, "Install compatible updates automatically on launch", Flag("auto"), b => Preference("auto", b));
        box = Card();
        box.Children.Add(Label("Release notes", 16, "fg", true));
        box.Children.Add(Label(latest?.Notes ?? "Notes will appear when a compatible release is available.", 14, "dim"));
    }

    void Settings()
    {
        var box = Card();
        Body.Children.Add(Label("Pointer and overlay", 18, "fg", true));
        Pointer();
        Toggle(box, "Use the light theme", Flag("light"), b => { Preference("light", b); ShowPage(1); });
        Toggle(box, "Start LookHere with Windows", Flag("startup"), b => Preference("startup", b));
        Toggle(box, "Keep LookHere in the system tray when closed", Flag("tray"), b => Preference("tray", b));
        box = Card();
        Row(box, "Diagnostics", "Launcher and overlay logs are stored locally.", ActionButton("Open logs", () => Process.Start(new ProcessStartInfo(Install.Root) { UseShellExecute = true })));
        Row(box, "Relay connection", Relay.Origin, ActionButton("Retry", () => Health()));
        box.Children.Add(Label("For an offset pointer, check the shared source and select the video under Streams → Watch area → Custom region.", 14, "dim"));
        if (discord?.Managed == true)
        {
            Row(box, "Previous Discord integration", "Quit Discord first. This restores the previous Discord loader and keeps your preferences.",
                ActionButton("Disconnect", () => RunWork(() => Task.Run(() =>
                {
                    Install.Uninstall();
                    return "Old integration removed. You can reopen Discord.";
                }))));
        }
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
            if (Updates.Newer("launcher", latest.Components["launcher"]))
            {
                Notice.Text = "LookHere update available. Open Updates for release notes.";
                if (automatic && Flag("auto") && !busy && !lifetime.IsCancellationRequested) Update();
            }
        }
        catch (Exception ex) { checkResult = "No compatible manifest found. Try again later."; Install.Log(ex.Message); }
        finally { checking = false; if (page == 2) ShowPage(2); }
    }

    void Report(double n) => Dispatcher.InvokeAsync(() => Progress.Value = n);
    void Update()
    {
        if (latest is not Release release) return;
        RunWork(async () =>
        {
            await Updates.Apply(release, Report);
            return "Restarting LookHere…";
        }, true);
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
            if (!exit) { manager.Resume(); if (page == 0) ApplyStandalone(manager.Snapshot); }
        }
    }

    internal void Restore() { Show(); WindowState = WindowState.Normal; Activate(); }
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Dismiss(object sender, RoutedEventArgs e) => Close();
}
