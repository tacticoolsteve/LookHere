using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Forms = System.Windows.Forms;

namespace LookHere;

public partial class MainWindow
{
    // Controls on the Standalone page that change while the page stays open.
    TextBlock? sAccount, sLobbyText, sLobbyHint, sMessage, sHostDetail, sHostCode, sInviteCode, sViewers;
    TextBlock? sShareWindowText, sShareRegionText, sWatchStatus, sWatchError, sWatchRegionText;
    Button? sDisconnectButton;
    TextBlock? sPluginNote, sInviteHint, sShareNote;
    Button? sSignButton, sHostButton, sManualShareButton, sCopyCodeButton, sCopyInviteButton, sStopWatchButton, sRetryWatchButton;
    Button? sUnlockCodeButton, sClearPointersButton, sNextStreamButton;
    CheckBox? sAutoToggle, sInviteOnlyToggle;
    ComboBox? sShareModeCombo, sShareMonitorCombo, sWatchModeCombo, sWatchMonitorCombo;
    TextBox? sManualCodeBox, sInviteBox;
    StackPanel? sStreamsPanel, sInviteUnlockRow, sWatchButtonsRow;
    DockPanel? sManualCodeRow, sInviteRow, sShareMonitorRow, sShareWindowRow, sShareRegionRow;
    DockPanel? sWatchMonitorRow, sWatchRegionRow, sLiveRow;
    TextBlock? sAccountTitle;
    Border? sAccountAvatar;
    StackPanel? sIncoming;
    string sAvatarKey = "", sIncomingKey = "";
    bool sUpdating;
    string sStreamsKey = "";

    Border Avatar(string name, string? url)
    {
        var tile = new Border { Width = 32, Height = 32, CornerRadius = new CornerRadius(16), Background = Ink("soft"), Margin = new Thickness(0,0,10,0) };
        var text = Label(name.Length == 0 ? "?" : name[..1].ToUpperInvariant(), 14, "fg", true);
        text.HorizontalAlignment = HorizontalAlignment.Center;
        tile.Child = text;
        if (url != null && System.Text.RegularExpressions.Regex.IsMatch(url, @"^https://cdn\.discordapp\.com/(avatars/[0-9]+/(a_)?[a-f0-9]{32}\.png\?size=64|embed/avatars/[0-5]\.png)$"))
        {
            try
            {
                var bitmap = new System.Windows.Media.Imaging.BitmapImage(new Uri(url));
                tile.Background = new ImageBrush(bitmap) { Stretch = Stretch.UniformToFill };
                tile.Child = null;
                bitmap.DownloadFailed += (_, _) => { tile.Background = Ink("soft"); tile.Child = text; };
                bitmap.DecodeFailed += (_, _) => { tile.Background = Ink("soft"); tile.Child = text; };
            }
            catch (Exception) { }
        }
        return tile;
    }

    Button SButton(string label, Action action, bool primary = false, double padX = 16, double padY = 10)
    {
        var button = ActionButton(label, action, primary);
        button.Padding = new Thickness(padX, padY, padX, padY);
        return button;
    }

    (DockPanel Row, TextBlock Detail, Button Button) ActionRow(StackPanel box, string title, string buttonText, Action action, bool primary = false)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var button = ActionButton(buttonText, action, primary);
        DockPanel.SetDock(button, Dock.Right);
        dock.Children.Add(button);
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label(title, 14, "fg", true));
        var detail = Label("", 13, "dim");
        text.Children.Add(detail);
        dock.Children.Add(text);
        box.Children.Add(dock);
        return (dock, detail, button);
    }

    DockPanel StandaloneRow(StackPanel box, string title, string detail, FrameworkElement control)
    {
        var dock = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        DockPanel.SetDock(control, Dock.Right);
        dock.Children.Add(control);
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Label(title, 14, "fg", true));
        if (detail.Length > 0) text.Children.Add(Label(detail, 13, "dim"));
        dock.Children.Add(text);
        box.Children.Add(dock);
        return dock;
    }

    ComboBox StandaloneCombo(string[] labels, Action<int> changed, double minWidth = 180)
    {
        var combo = new ComboBox
        {
            ItemsSource = labels,
            Padding = new Thickness(8, 6, 8, 6),
            MinWidth = minWidth,
            VerticalAlignment = VerticalAlignment.Center
        };
        combo.SelectionChanged += (_, _) =>
        {
            if (sUpdating || combo.SelectedIndex < 0) return;
            try { changed(combo.SelectedIndex); } catch (Exception ex) { Error(ex); }
        };
        return combo;
    }

    TextBox CodeBox(string tooltip)
    {
        return new TextBox
        {
            MinWidth = 100,
            Padding = new Thickness(8, 6, 8, 6),
            Background = Ink("soft"),
            Foreground = Ink("fg"),
            CaretBrush = Ink("fg"),
            BorderThickness = new Thickness(0),
            FontFamily = new FontFamily("Consolas"),
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = tooltip,
            MaxLength = 24
        };
    }

    static string[] ScreenLabels()
    {
        var screens = Forms.Screen.AllScreens
            .OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        return screens.Select((s, i) => $"{i + 1}    {s.Bounds.Width} × {s.Bounds.Height}{(s.Primary ? "   main" : "")}").ToArray();
    }

    static System.Drawing.Rectangle MonitorBounds(int index)
    {
        var screens = Forms.Screen.AllScreens
            .OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToArray();
        if (screens.Length == 0) return new System.Drawing.Rectangle(0, 0, 1280, 720);
        return screens[Math.Clamp(index - 1, 0, screens.Length - 1)].Bounds;
    }

    void BuildStandalone()
    {
        var snap = manager.Snapshot;
        sUpdating = true;
        sStreamsKey = "";
        sAvatarKey = sIncomingKey = "";
        sShareNote = null;

        // ---- Discord lobby ----
        var box = Card();
        var accountRow = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var accountInfo = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        sAccountTitle = Label("Discord", 15, "fg", true);
        accountInfo.Children.Add(sAccountTitle);
        sAccount = Label("", 13, "dim");
        accountInfo.Children.Add(sAccount);
        sSignButton = ActionButton("Sign In", () =>
        {
            var current = manager.Snapshot;
            if (current.SignedIn) manager.SignOut(); else manager.SignIn();
        }, true);
        DockPanel.SetDock(sSignButton, Dock.Right);
        accountRow.Children.Add(sSignButton);
        sAccountAvatar = new Border { Child = Avatar("?", null) };
        DockPanel.SetDock(sAccountAvatar, Dock.Left);
        accountRow.Children.Add(sAccountAvatar);
        accountRow.Children.Add(accountInfo);
        box.Children.Add(accountRow);

        sLobbyText = Label("", 14, "fg", true);
        sLobbyText.Margin = new Thickness(0, 6, 0, 2);
        box.Children.Add(sLobbyText);
        sLobbyHint = Label("", 13, "dim");
        box.Children.Add(sLobbyHint);

        sAutoToggle = new CheckBox { Content = "Automatically Find Streams In Voice Channel" };
        sAutoToggle.Click += (_, _) =>
        {
            try { manager.SetPref("autoLobby", JsonValue.Create(sAutoToggle.IsChecked == true)); } catch (Exception ex) { Error(ex); }
        };
        box.Children.Add(sAutoToggle);

        sPluginNote = Label("", 13, "dim");
        sPluginNote.Margin = new Thickness(0, 2, 0, 0);
        box.Children.Add(sPluginNote);
        sDisconnectButton = ActionButton("Disconnect Old Integration", () => RunWork(() => Task.Run<string?>(() =>
        {
            Install.Uninstall();
            return "Old integration removed. You can reopen Discord.";
        })));
        sDisconnectButton.HorizontalAlignment = HorizontalAlignment.Left;
        sDisconnectButton.Visibility = Visibility.Collapsed;
        box.Children.Add(sDisconnectButton);

        sMessage = Label("", 13, "dim");
        sMessage.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(sMessage);

        // ---- Share ----
        box = Card();
        var hostCard = (Border)Body.Children[Body.Children.Count - 1];
        box.Children.Add(Label("My Stream", 16, "fg", true));
        var shareRow = new StackPanel { Margin = new Thickness(0, 6, 0, 6) };
        var shareInfo = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };

        sHostDetail = Label("", 13, "dim");
        shareInfo.Children.Add(sHostDetail);
        sManualShareButton = SButton("Use Lobby Code", () => manager.StartHostManual(), false, 12, 10);
        sManualShareButton.Margin = new Thickness(0, 0, 0, 6);
        sManualShareButton.ToolTip = "Share with a lobby code instead of the automatic Discord lobby.";
        sHostButton = ActionButton("Share", OnHostButton, true);
        var hostButtons = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
        hostButtons.Children.Add(sManualShareButton);
        hostButtons.Children.Add(sHostButton);
        shareRow.Children.Add(shareInfo);
        hostButtons.Margin = new Thickness(0,8,0,0);
        box.Children.Add(shareRow);

        sViewers = Label("", 13, "dim");
        box.Children.Add(sViewers);

        sManualCodeRow = new DockPanel { Margin = new Thickness(0, 6, 0, 2), LastChildFill = false };
        sManualCodeRow.Children.Add(Label("Lobby Code    ", 13, "dim"));
        sHostCode = Label("", 14, "fg", true);
        sHostCode.FontFamily = new FontFamily("Consolas");
        sHostCode.Margin = new Thickness(0, 0, 12, 0);
        sManualCodeRow.Children.Add(sHostCode);
        sCopyCodeButton = SButton("Copy", () =>
        {
            var code = manager.Snapshot.HostLobbyCode;
            if (code.Length > 0) Clipboard.SetText(code);
        }, false, 10, 5);
        sManualCodeRow.Children.Add(sCopyCodeButton);
        box.Children.Add(sManualCodeRow);

        sInviteRow = new DockPanel { Margin = new Thickness(0, 2, 0, 2), LastChildFill = false };
        sInviteRow.Children.Add(Label("Invite Code    ", 13, "dim"));
        sInviteCode = Label("", 14, "fg", true);
        sInviteCode.FontFamily = new FontFamily("Consolas");
        sInviteCode.Margin = new Thickness(0, 0, 12, 0);
        sInviteRow.Children.Add(sInviteCode);
        sCopyInviteButton = SButton("Copy", () =>
        {
            var code = manager.Snapshot.InviteCode;
            if (code.Length > 0) Clipboard.SetText(code);
        }, false, 10, 5);
        sInviteRow.Children.Add(sCopyInviteButton);
        box.Children.Add(sInviteRow);

        sInviteOnlyToggle = new CheckBox { Content = "Require Invite Code To Point" };
        sInviteOnlyToggle.Click += (_, _) =>
        {
            try { manager.SetPref("hostInviteOnly", JsonValue.Create(sInviteOnlyToggle.IsChecked == true)); } catch (Exception ex) { Error(ex); }
        };
        box.Children.Add(sInviteOnlyToggle);
        sClearPointersButton = ActionButton("Clear Pointers", () => manager.ClearPointers());
        box.Children.Add(Label("Incoming Pointers", 14, "fg", true));
        sIncoming = new StackPanel { Margin = new Thickness(0,8,0,8) };
        box.Children.Add(sIncoming);
        box.Children.Add(sClearPointersButton);

        var shareSettings = new StackPanel();
        box.Children.Add(new Expander { Header = "Share Area", Content = shareSettings, Foreground = Ink("fg"),
            IsExpanded = snap.ShareMode != "monitor", Margin = new Thickness(0, 8, 0, 0) });
        box = shareSettings;
        var areaTitle = Label("Match the source you share in Discord.", 13, "dim");
        areaTitle.Margin = new Thickness(0, 10, 0, 0);
        box.Children.Add(areaTitle);
        string[] shareModes = ["monitor", "window", "region"];
        sShareModeCombo = StandaloneCombo(["Whole Monitor", "Window", "Custom Region"], i => manager.SetPref("shareMode", shareModes[i]));
        StandaloneRow(box, "Area", "What your Discord stream shows.", sShareModeCombo);

        sShareMonitorCombo = StandaloneCombo(ScreenLabels(), i => manager.SetPref("shareMonitor", JsonValue.Create(i + 1)));
        sShareMonitorRow = StandaloneRow(box, "Monitor", "The display you share.", sShareMonitorCombo);

        var windowPick = ActionRow(box, "Window", "Choose Window…", PickShareWindow);
        sShareWindowRow = windowPick.Row;
        sShareWindowText = windowPick.Detail;
        var regionPick = ActionRow(box, "Custom Region", "Select Area", PickShareRegion);
        sShareRegionRow = regionPick.Row;
        sShareRegionText = regionPick.Detail;

        sShareNote = Label("For a cropped stream, select the exact region your friends see.", 13, "dim");
        sShareNote.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(sShareNote);

        // ---- Watch ----
        box = Card();
        ((StackPanel)hostCard.Child).Children.Add(hostButtons);
        var watchCard = (Border)Body.Children[Body.Children.Count - 1];
        box.Children.Add(Label("Watch A Stream", 16, "fg", true));
        sLiveRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 8, 0, 0) };
        sNextStreamButton = SButton("Next Stream", () => manager.NextStream(), false, 10, 5);
        DockPanel.SetDock(sNextStreamButton, Dock.Right);
        sLiveRow.Children.Add(sNextStreamButton);
        var refresh = SButton("Refresh", manager.RefreshLobby, false, 10, 5);
        DockPanel.SetDock(refresh, Dock.Right);
        sLiveRow.Children.Add(refresh);
        sLiveRow.Children.Add(Label("Live In Your Voice Channel", 13, "dim"));
        box.Children.Add(sLiveRow);
        sStreamsPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        box.Children.Add(sStreamsPanel);

        sWatchStatus = Label("", 14, "fg", true);
        sWatchStatus.Margin = new Thickness(0, 10, 0, 2);
        box.Children.Add(sWatchStatus);
        sWatchError = Label("", 13, "dim");
        box.Children.Add(sWatchError);
        sWatchButtonsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
        sStopWatchButton = ActionButton("Stop Watching", () => manager.StopViewer());
        sRetryWatchButton = ActionButton("Watch Again", () => manager.RetryViewer(), true);
        sRetryWatchButton.Margin = new Thickness(8, 0, 0, 0);
        sWatchButtonsRow.Children.Add(sStopWatchButton);
        sWatchButtonsRow.Children.Add(sRetryWatchButton);
        box.Children.Add(sWatchButtonsRow);

        sInviteUnlockRow = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        sInviteHint = Label("Enter the host's invite code to point.", 13, "dim");
        sInviteUnlockRow.Children.Add(sInviteHint);
        var unlockLine = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 6, 0, 0) };
        sInviteBox = CodeBox("Invite code from the host");
        unlockLine.Children.Add(sInviteBox);
        sUnlockCodeButton = ActionButton("Unlock Pointing", () =>
        {
            if (sInviteBox != null && manager.Snapshot.VerifyingCode == false) manager.SubmitViewerCode(sInviteBox.Text);
        }, true);
        sUnlockCodeButton.Margin = new Thickness(0, 6, 0, 0);
        unlockLine.Children.Add(sUnlockCodeButton);
        sInviteUnlockRow.Children.Add(unlockLine);
        box.Children.Add(sInviteUnlockRow);

        var manualTitle = Label("DM Or Group Call", 14, "fg", true);
        manualTitle.Margin = new Thickness(0, 12, 0, 0);
        box.Children.Add(manualTitle);
        var manualLine = new StackPanel { Orientation = Orientation.Vertical, Margin = new Thickness(0, 6, 0, 0) };
        sManualCodeBox = CodeBox("ABCD-EFGH-JKLM-NPQR");
        manualLine.Children.Add(sManualCodeBox);
        var manualButton = ActionButton("Watch With Code", () =>
        {
            if (sManualCodeBox != null) manager.StartViewerManual(sManualCodeBox.Text);
        }, true);
        manualButton.Margin = new Thickness(0, 6, 0, 0);
        manualLine.Children.Add(manualButton);
        box.Children.Add(manualLine);
        var manualHint = Label("Ask the streamer for their lobby code. No sign-in required.", 13, "dim");
        manualHint.Margin = new Thickness(0, 4, 0, 0);
        box.Children.Add(manualHint);

        var watchSettings = new StackPanel();
        box.Children.Add(new Expander { Header = "Watch Area", Content = watchSettings, Foreground = Ink("fg"),
            IsExpanded = snap.WatchMode != "monitor", Margin = new Thickness(0, 12, 0, 0) });
        box = watchSettings;
        sWatchModeCombo = StandaloneCombo(["Discord Focus", "Whole Monitor", "Custom Region"], i => manager.SetPref("watchMode", i == 0 ? "focus" : i == 1 ? "monitor" : "region"));
        StandaloneRow(box, "Area", "Where the Discord stream video is shown.", sWatchModeCombo);
        sWatchMonitorCombo = StandaloneCombo(ScreenLabels(), i => manager.SetPref("watchMonitor", JsonValue.Create(i + 1)));
        sWatchMonitorRow = StandaloneRow(box, "Monitor", "The display with the stream.", sWatchMonitorCombo);
        var watchRegion = ActionRow(box, "Custom Region", "Select Area", PickWatchRegion);
        sWatchRegionRow = watchRegion.Row;
        sWatchRegionText = watchRegion.Detail;
        var watchNote = Label("Choose the display showing Discord. Use Custom Region if the video is not detected.", 13, "dim");
        watchNote.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(watchNote);

        Body.Children.Remove(hostCard);
        Body.Children.Remove(watchCard);
        var grid = new Grid();
        void Arrange()
        {
            bool columns = grid.ActualWidth >= 760;
            grid.ColumnDefinitions.Clear();
            grid.RowDefinitions.Clear();
            grid.ColumnDefinitions.Add(new ColumnDefinition());
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            if (columns) grid.ColumnDefinitions.Add(new ColumnDefinition());
            else grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetColumn(watchCard, columns ? 1 : 0);
            Grid.SetRow(watchCard, columns ? 0 : 1);
            hostCard.Margin = new Thickness(0,0,columns ? 6 : 0,12);
            watchCard.Margin = new Thickness(columns ? 6 : 0,0,0,12);
        }
        grid.Children.Add(hostCard);
        grid.Children.Add(watchCard);
        grid.SizeChanged += (_, e) => { if ((e.PreviousSize.Width >= 760) != (e.NewSize.Width >= 760)) Arrange(); };
        Body.Children.Add(grid);
        Arrange();
        var footer = Card();
        footer.Children.Add(Label(Standalone.InstructionText(savedOptions["holdHotkey"]?.ToString(), savedOptions["drawing"]?.GetValue<bool>() ?? true,
            savedOptions["pingKey"]?.ToString() ?? "VK:4", savedOptions["drawKey"]?.ToString() ?? "VK:4",
            savedOptions["independentActions"]?.GetValue<bool>() ?? false), 13, "dim"));
        sUpdating = false;
        ApplyStandalone(snap);
    }

    void OnHostButton()
    {
        var s = manager.Snapshot;
        if (s.HostActive) manager.StopHost();
        else if (s.CanAutoHost) manager.ResumeAutoHost();
        else manager.StartHostManual();
    }

    void PickShareWindow()
    {
        var chosen = WindowPicker.Pick();
        if (chosen == null) return;
        manager.SetPref("shareHwnd", JsonValue.Create(chosen.Hwnd));
        manager.SetPref("sharePid", JsonValue.Create(chosen.Pid));
        manager.SetPref("shareTitle", JsonValue.Create(chosen.Title));
        manager.SetPref("shareMode", JsonValue.Create("window"));
    }

    void PickShareRegion()
    {
        var rect = RegionPicker.Pick(MonitorBounds(manager.Snapshot.ShareMonitor));
        if (string.IsNullOrEmpty(rect)) return;
        try
        {
            manager.SetPref("shareRegion", JsonNode.Parse(rect));
            manager.SetPref("shareMode", JsonValue.Create("region"));
        }
        catch (JsonException) { }
    }

    void PickWatchRegion()
    {
        var rect = RegionPicker.Pick(MonitorBounds(manager.Snapshot.WatchMonitor));
        if (string.IsNullOrEmpty(rect)) return;
        try
        {
            manager.SetPref("watchRegion", JsonNode.Parse(rect));
            manager.SetPref("watchMode", JsonValue.Create("region"));
        }
        catch (JsonException) { }
    }

    void RebuildStreams(StandaloneSnapshot s)
    {
        if (sStreamsPanel == null) return;
        sStreamsPanel.Children.Clear();
        if (s.OtherStreams.Count == 0)
        {
            var empty = Label(s.InLobby ? "No signed-in LookHere streams found. Check the relay version or use a lobby code." : "Live streams in your voice channel appear here.", 13, "dim");
            empty.Margin = new Thickness(0, 4, 0, 2);
            sStreamsPanel.Children.Add(empty);
            return;
        }
        foreach (var stream in s.OtherStreams)
        {
            string userId = stream.UserId;
            bool watching = s.ViewerMode == "auto" && s.WatchingOwnerId == userId;
            var line = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            bool selected = s.SelectedOwners.Contains(userId);
            var button = selected
                ? ActionButton("Remove", () => manager.UnwatchOwner(userId))
                : ActionButton(watching ? "Watching" : "Watch", () => manager.WatchOwner(userId), !watching);
            button.IsEnabled = selected || !watching;
            DockPanel.SetDock(button, Dock.Right);
            if (s.WatchMode != "focus") line.Children.Add(button);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            string displayName = string.IsNullOrWhiteSpace(stream.Name)
                ? stream.Handle ?? "Discord stream · " + userId[^Math.Min(4, userId.Length)..] : stream.Name;
            if (stream.Handle != null) text.ToolTip = "@" + stream.Handle;
            text.Children.Add(Label(displayName, 14, "fg", true));
            bool connected = watching && s.ViewerStatus == "watching";
            text.Children.Add(Label(connected ? "Watching" : selected ? "Selected" : "Sharing Now", 13, connected ? "live" : "dim"));
            var avatar = Avatar(displayName, stream.AvatarUrl);
            DockPanel.SetDock(avatar, Dock.Left);
            line.Children.Add(avatar);
            line.Children.Add(text);
            sStreamsPanel.Children.Add(line);
        }
    }
}
