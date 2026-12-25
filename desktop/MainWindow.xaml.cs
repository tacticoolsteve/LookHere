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
    readonly string[] icons = ["\uE7F4", "\uE713", "\uE895"];
    readonly StandaloneManager manager;
    readonly string prefsPath = Path.Combine(Install.Root, "launcher.json");
    readonly JsonObject prefs;
    readonly Forms.NotifyIcon tray = new() { Text = "LookHere", Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application };
    readonly CancellationTokenSource lifetime = new();
    JsonObject options;
    JsonObject savedOptions;
    Release? latest;
    int page;
    bool busy, checking, confirmedUpdate, preview, exit, rolledBack;
    // An automatic update that waits for the end of a call.
    readonly System.Windows.Threading.DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    bool updateWaiting;
    int idleTicks;

    public MainWindow()
    {
        InitializeComponent();
        prefs = Install.LoadOrReset(prefsPath);
        options = Install.Options();
        savedOptions = options.DeepClone().AsObject();
        manager = new StandaloneManager(prefs, SavePrefs);
        manager.Changed += OnManagerChanged;
        Build.Text = "v" + Install.VersionOf("launcher");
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
            updateTimer.Stop();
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
        lock (prefs) return prefs[key] is JsonValue value && value.TryGetValue(out bool on) && on;
    }
    static readonly Dictionary<string, string[]> Themes = new()
    {
        // Background, sidebar, text, secondary text, card, control, online
        ["Dark"] = ["#171820", "#111219", "#F2F2FC", "#ADAFCA", "#21222E", "#313249", "#53D8AE"],
        ["Midnight"] = ["#0C1424", "#080F1B", "#EDF5FF", "#A3B8D4", "#142137", "#243957", "#58DAB4"],
        ["Rose"] = ["#261921", "#1B1118", "#FFF3F8", "#DCB7CA", "#34232F", "#513449", "#71E3BC"],
        ["Light"] = ["#F2F2FA", "#E9E9F6", "#161728", "#55566C", "#FFFFFF", "#DEDEF4", "#037551"]
    };

    static readonly Dictionary<string, (string Button, string Highlight)> Accents = new()
    {
        ["Violet"] = ("#6B54DC", "#B9ABFF"),
        ["Pink"] = ("#BC286F", "#FF94C9"),
        ["Blue"] = ("#2560C3", "#85BFFF"),
        ["Teal"] = ("#00766C", "#60DCCA"),
        ["Amber"] = ("#9D5107", "#FFC471"),
        ["Coral"] = ("#B93441", "#FF9797")
    };

    string Selection(string key, IEnumerable<string> choices, string fallback)
    {
        lock (prefs)
        {
            var value = prefs[key]?.ToString();
            return value != null && choices.Contains(value) ? value : fallback;
        }
    }

    string ThemeName => Selection("theme", Themes.Keys, Flag("light") ? "Light" : "Dark");
    string AccentName => Selection("accent", Accents.Keys, "Violet");

    void Theme()
    {
        string[] keys = ["bg", "side", "fg", "dim", "card", "soft", "live"];
        var palette = Themes[ThemeName];
        for (int i = 0; i < keys.Length; i++) Resources[keys[i]] = BrushOf(palette[i]);
        var accent = Accents[AccentName];
        Resources["accent"] = BrushOf(accent.Button);
        Resources["highlight"] = BrushOf(ThemeName == "Light" ? accent.Button : accent.Highlight);
        tray.Visible = Flag("tray");
    }

    void ChangeColor(string key, string value)
    {
        lock (prefs) prefs[key] = value;
        SavePrefs();
        if (key == "cursorColor") manager.Refresh();
        Theme();
        ShowPage(1);
    }

    void Appearance()
    {
        var box = Card();
        var names = Themes.Keys.ToArray();
        Row(box, "Theme", "", Choice(names, Array.IndexOf(names, ThemeName), i => ChangeColor("theme", names[i])));
        ColorRow(box, "Accent Color", "accent", AccentName, Accents.ToDictionary(pair => pair.Key, pair => pair.Value.Button));
        ColorRow(box, "Cursor Color", "cursorColor", Selection("cursorColor", CursorColors.Palette.Keys, CursorColors.Default), CursorColors.Palette);
    }

    void ColorRow(StackPanel box, string label, string key, string selected, IReadOnlyDictionary<string, string> palette)
    {
        var swatches = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (name, color) in palette)
        {
            var button = ActionButton("", () => ChangeColor(key, name));
            if (key == "cursorColor" && name == "Rainbow")
            {
                var gradient = new LinearGradientBrush { EndPoint = new Point(1, 1) };
                string[] stops = ["#B49AFB", "#FF98C8", "#FF9393", "#FFD37A", "#65E5D1", "#80C5FF"];
                for (int i = 0; i < stops.Length; i++)
                    gradient.GradientStops.Add(new GradientStop(BrushOf(stops[i]).Color, i / (double)(stops.Length - 1)));
                button.Background = gradient;
            }
            else button.Background = BrushOf(color);
            button.Width = button.Height = 34;
            button.Margin = new Thickness(6, 0, 0, 0);
            button.Padding = new Thickness(0);
            button.ToolTip = name;
            System.Windows.Automation.AutomationProperties.SetName(button, label + " " + name + (name == selected ? " selected" : ""));
            if (name == selected)
                button.Content = new TextBlock { Text = "\uE73E", FontFamily = new FontFamily("Segoe MDL2 Assets"), Foreground = key == "cursorColor" ? Brushes.Black : Brushes.White };
            swatches.Children.Add(button);
        }
        Row(box, label, selected, swatches);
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
                var s = manager.Snapshot;
                // The first check only covers startup. After that the running connections know best.
                if (s.RelayStatus is "Relay online" or "Reconnecting")
                {
                    healthSequence++;
                    Status.Text = s.RelayStatus;
                    Indicator.Fill = Ink(s.RelayStatus == "Relay online" ? "live" : "dim");
                }
                if (page == 0) ApplyStandalone(s);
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
        Nav.Children.Clear();
        Body.Children.Clear();
        Scroll.ScrollToTop();
        for (int i = 0; i < pages.Length; i++)
        {
            int target = i;
            var b = new Button { Style = (Style)FindResource("Navigation"), Tag = page == i ? "selected" : "" };
            b.Click += (_, _) => ShowPage(target);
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

    string Binding => Standalone.DisplayHotkey(savedOptions["holdHotkey"]?.ToString());

    void Pointer()
    {
        var box = Card();
        var save = ActionButton("Save Changes", Save, true);
        save.Click += (_, _) => RefreshSave();
        save.HorizontalAlignment = HorizontalAlignment.Right;
        save.Margin = new Thickness(0, 8, 0, 0);
        void RefreshSave() => save.Visibility = Shown(!JsonNode.DeepEquals(options, savedOptions));

        void Set(string key, JsonNode value, JsonNode fallback)
        {
            if (savedOptions[key] == null && JsonNode.DeepEquals(value, fallback))
                options.Remove(key);
            else
                options[key] = value;
            RefreshSave();
        }

        void Recorder(string title, string field, string fallback, string detail)
        {
            string Current() => options[field]?.ToString() ?? fallback;
            var button = ActionButton(Standalone.DisplayHotkey(Current()), () => { });
            var hint = Row(box, title, detail, button);
            void Stop()
            {
                hint.Text = detail;
                PreviewKeyDown -= KeyPressed;
                PreviewMouseDown -= MousePressed;
                Deactivated -= Cancel;
                button.Content = Standalone.DisplayHotkey(Current());
            }
            void Cancel(object? sender, EventArgs e) => Stop();
            void Record(int vk)
            {
                Stop();
                if (vk == 27 || vk <= 0 || vk >= 255) return;
                bool conflict = field == "holdHotkey"
                    ? new[] { "pingKey", "drawKey" }.Any(k => Standalone.VirtualKey(options[k]?.ToString() ?? "VK:4") == vk)
                    : Standalone.VirtualKey(options["holdHotkey"]?.ToString()) == vk;
                if (conflict) { hint.Text = "Point needs a different binding from Ping and Draw."; return; }
                var original = savedOptions[field]?.ToString() ?? fallback;
                Set(field, Standalone.VirtualKey(original) == vk ? original : "VK:" + vk, fallback);
                button.Content = Standalone.DisplayHotkey(Current());
                hint.Text = detail;
            }
            void KeyPressed(object sender, System.Windows.Input.KeyEventArgs e)
            {
                e.Handled = true;
                if (!e.IsRepeat) Record(System.Windows.Input.KeyInterop.VirtualKeyFromKey(
                    e.Key == System.Windows.Input.Key.System ? e.SystemKey : e.Key));
            }
            void MousePressed(object sender, System.Windows.Input.MouseButtonEventArgs e)
            {
                e.Handled = true;
                Record(e.ChangedButton switch {
                    System.Windows.Input.MouseButton.Left => 1, System.Windows.Input.MouseButton.Right => 2,
                    System.Windows.Input.MouseButton.Middle => 4, System.Windows.Input.MouseButton.XButton1 => 5, _ => 6 });
            }
            button.Click += (_, _) =>
            {
                button.Focus();
                button.Content = "Press A Key...";
                hint.Text = "Press a key or mouse button. Esc cancels.";
                PreviewKeyDown += KeyPressed;
                PreviewMouseDown += MousePressed;
                Deactivated += Cancel;
            };
            button.Unloaded += (_, _) => Stop();
            button.LostKeyboardFocus += (_, _) => Stop();
        }
        Recorder("Hold To Point", "holdHotkey", "ShiftLeft", "Select a binding to record a key or mouse button.");
        Recorder("Ping", "pingKey", "VK:4", "Tap to ping.");
        Recorder("Draw", "drawKey", "VK:4", "Hold to draw. You can share this binding with Ping.");
        Toggle(box, "Ping And Draw Without Holding Point", options["independentActions"]?.GetValue<bool>() ?? false,
            b => Set("independentActions", b, false));
        Toggle(box, "Enable Drawing", options["drawing"]?.GetValue<bool>() ?? true, b => Set("drawing", b, true));
        double[] scales = [.75, 1, 1.25, 1.5, 2];
        Row(box, "Pointer Size", "", Choice(["75%", "100%", "125%", "150%", "200%"], Array.IndexOf(scales, options["scale"]?.GetValue<double>() ?? 1), i => Set("scale", scales[i], 1.0)));
        Toggle(box, "Show Viewer Names", options["showNames"]?.GetValue<bool>() ?? true, b => Set("showNames", b, true));
        Toggle(box, "Use Dots Instead Of Arrows", options["dot"]?.GetValue<bool>() ?? false, b => Set("dot", b, false));
        box.Children.Add(save);
        RefreshSave();

        void Save()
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
        }
    }

    void UpdatePage()
    {
        var box = Card();
        bool available = latest != null && confirmedUpdate && Updates.Newer("launcher", latest.Components["launcher"]);
        var card = UpdateCard.For(checking, available, latest?.Version);
        var line = new Grid { Margin = new Thickness(0, 6, 0, 6) };
        line.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        line.ColumnDefinitions.Add(new ColumnDefinition());
        Action act = card.CanUpdate ? Update : () => Check(false);
        var action = ActionButton(card.LeftLabel, act, true);
        action.IsEnabled = card.CanCheck || card.CanUpdate;
        action.HorizontalAlignment = HorizontalAlignment.Left;
        line.Children.Add(action);
        if (card.RightVersion is string version)
        {
            var right = Label(version, 14, "dim", true);
            right.HorizontalAlignment = HorizontalAlignment.Right;
            right.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(right, 1);
            line.Children.Add(right);
        }
        box.Children.Add(line);
        Toggle(box, "Automatically Install Updates", Flag("auto"), enabled =>
        {
            Preference("auto", enabled);
            if (enabled) Check(true);
        });
    }

    void Settings()
    {
        Appearance();
        var box = Card();
        Pointer();
        Toggle(box, "Start LookHere With Windows", Install.StartsWithWindows(), b => Preference("startup", b));
        Toggle(box, "Keep LookHere In The System Tray When Closed", Flag("tray"), b => Preference("tray", b));
        box = Card();
        Row(box, "Diagnostics", "Launcher and overlay logs are stored locally.", ActionButton("Open Logs", () => Process.Start(new ProcessStartInfo(Install.Root) { UseShellExecute = true })));
        Row(box, "Relay Connection", Relay.Origin, ActionButton("Retry", () => Health()));
        box.Children.Add(Label("If pointers land in the wrong place, the streamer should check under Streams → You Share that it matches what they share in Discord.", 14, "dim"));
    }

    void Error(Exception ex)
    {
        Install.Log(ex.ToString());
        Notice.Text = ex.GetBaseException().Message;
        Notice.ToolTip = Notice.Text;
    }

    public bool StartsInTray(string[] args) => args.Contains("--startup") && Flag("tray");

    public void Begin(string[] args)
    {
        try { if (Flag("startup")) Install.RepairStartup(); } catch (Exception ex) { Install.Log("Start with Windows: " + ex.Message); }
        rolledBack = args.Contains("--rollback");
        if (rolledBack) Notice.Text = "Launcher update failed. Restored the previous build.";
        if (!args.Contains("--updated")) try { File.Delete(Path.Combine(Install.App, "LookHereUpdater.exe")); } catch (IOException) { }
        manager.Start();
        _ = Task.Run(() => DiscordTiles.Follow(manager, lifetime.Token));
        Health();
        Check(true, true);
        updateTimer.Tick += (_, _) => UpdateWhenIdle();
        updateTimer.Start();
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

    // Also true after Stop Sharing, because a restart would share the same stream again.
    bool InUse { get { var s = manager.Snapshot; return s.HostActive || s.ViewerActive || s.AutoHostPaused; } }

    // Installing restarts LookHere, so an automatic update does not interrupt a call.
    void PostponeUpdate()
    {
        updateWaiting = true;
        idleTicks = 0;
        Notice.Text = "LookHere v" + latest?.Version + " installs when you finish sharing and watching. Open Updates to install it now.";
    }

    void UpdateWhenIdle()
    {
        if (!updateWaiting || busy || checking) return;
        if (InUse) idleTicks = 0;
        // Two quiet minutes. A shorter gap can be a reconnect or a friend who restarts their stream.
        else if (++idleTicks >= 6)
        {
            updateWaiting = false;
            Check(true);
        }
    }

    async void Check(bool background, bool starting = false)
    {
        if (checking || busy) return;
        checking = true;
        confirmedUpdate = false;
        if (!background) Notice.Text = "Checking For Updates...";
        if (page == 2) ShowPage(2);
        try
        {
            try
            {
                latest = await Updates.Latest();
            }
            catch (Exception ex) when (background && Flag("auto") && !rolledBack &&
                ex is System.Net.Http.HttpRequestException or TaskCanceledException)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), lifetime.Token);
                latest = await Updates.Latest();
            }
            if (lifetime.IsCancellationRequested) return;
            if (Updates.Newer("launcher", latest.Components["launcher"]))
            {
                confirmedUpdate = true;
                if (Flag("auto") && !rolledBack && !busy)
                {
                    if (InUse && !starting) PostponeUpdate();
                    else Update(!starting);
                }
                else if (!rolledBack || !background) Notice.Text = "LookHere update available. Open Updates to install.";
            }
            else
            {
                confirmedUpdate = false;
                if (!background) Notice.Text = "LookHere is up to date.";
            }
        }
        catch (Exception ex)
        {
            confirmedUpdate = false;
            if (lifetime.IsCancellationRequested) return;
            if (!background || (Flag("auto") && !rolledBack))
                Notice.Text = "Could not check for updates. Try again in Updates.";
            Install.Log(ex.Message);
        }
        finally { checking = false; if (page == 2) ShowPage(2); }
    }

    void Report(double n) => Dispatcher.InvokeAsync(() => Progress.Value = n);
    void Update() => Update(false);
    void Update(bool yielding)
    {
        if (latest is not Release release) return;
        updateWaiting = false;
        RunWork(async () =>
        {
            // Sharing and watching go on during the download and only stop for the restart.
            var bytes = await Updates.Fetch(release, Report);
            if (yielding && InUse) return null;
            manager.Suspend();
            Updates.Apply(release, bytes);
            return "Restarting LookHere…";
        }, true);
    }

    async void RunWork(Func<Task<string?>> work, bool restart = false)
    {
        if (busy) return;
        busy = true;
        Body.IsEnabled = Nav.IsEnabled = false;
        Progress.Visibility = Visibility.Visible;
        Progress.Value = 0;
        Notice.Text = "Preparing files…";
        // Stop standalone host/viewer and the overlay child before files or Discord change.
        if (!restart) manager.Suspend();
        try
        {
            var success = await Task.Run(work);
            if (success == null) { PostponeUpdate(); return; }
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

    internal void Restore()
    {
        Show();
        WindowState = WindowState.Normal;
        Activate();
        if (Flag("auto") && !rolledBack) Check(true);
    }
    void Minimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Maximize(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void Dismiss(object sender, RoutedEventArgs e) => Close();
}
