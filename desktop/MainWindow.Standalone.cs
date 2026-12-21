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
    TextBlock? sOverlayDetail, sPluginNote, sInviteHint, sShareNote;
    Button? sSignButton, sHostButton, sManualShareButton, sCopyCodeButton, sCopyInviteButton, sStopWatchButton, sRetryWatchButton;
    Button? sUnlockCodeButton, sClearPointersButton, sOverlayButton, sNextStreamButton;
    CheckBox? sAutoToggle, sInviteOnlyToggle;
    ComboBox? sShareModeCombo, sShareMonitorCombo, sWatchModeCombo, sWatchMonitorCombo;
    TextBox? sManualCodeBox, sInviteBox;
    StackPanel? sStreamsPanel, sInviteUnlockRow, sWatchButtonsRow;
    DockPanel? sManualCodeRow, sInviteRow, sShareMonitorRow, sShareWindowRow, sShareRegionRow;
    DockPanel? sWatchMonitorRow, sWatchRegionRow, sLiveRow;
    bool sUpdating;
    string sStreamsKey = "";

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
            Width = 220,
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
        sShareNote = null;

        // ---- Discord lobby ----
        var box = Card();
        var accountRow = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var accountInfo = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        accountInfo.Children.Add(Label("Discord lobby", 15, "fg", true));
        sAccount = Label("", 13, "dim");
        accountInfo.Children.Add(sAccount);
        sSignButton = ActionButton("Sign in", () =>
        {
            var current = manager.Snapshot;
            if (current.SignedIn) manager.SignOut(); else manager.SignIn();
        }, true);
        DockPanel.SetDock(sSignButton, Dock.Right);
        accountRow.Children.Add(sSignButton);
        accountRow.Children.Add(accountInfo);
        box.Children.Add(accountRow);

        sLobbyText = Label("", 14, "fg", true);
        sLobbyText.Margin = new Thickness(0, 6, 0, 2);
        box.Children.Add(sLobbyText);
        sLobbyHint = Label("", 13, "dim");
        box.Children.Add(sLobbyHint);

        sAutoToggle = new CheckBox { Content = "Find my voice channel and match streams automatically" };
        sAutoToggle.Click += (_, _) =>
        {
            try { manager.SetPref("autoLobby", JsonValue.Create(sAutoToggle.IsChecked == true)); } catch (Exception ex) { Error(ex); }
        };
        box.Children.Add(sAutoToggle);

        sPluginNote = Label("", 13, "dim");
        sPluginNote.Margin = new Thickness(0, 2, 0, 0);
        box.Children.Add(sPluginNote);

        sMessage = Label("", 13, "dim");
        sMessage.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(sMessage);

        // ---- Share ----
        box = Card();
        box.Children.Add(Label("Share your screen", 16, "fg", true));
        var shareRow = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var shareInfo = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        shareInfo.Children.Add(Label("LookHere host", 15, "fg", true));
        sHostDetail = Label("", 13, "dim");
        shareInfo.Children.Add(sHostDetail);
        sManualShareButton = SButton("Use lobby code", () => manager.StartHostManual(), false, 12, 10);
        sManualShareButton.Margin = new Thickness(0, 0, 8, 0);
        sManualShareButton.ToolTip = "Share with a lobby code instead of the automatic Discord lobby.";
        sHostButton = ActionButton("Share", OnHostButton, true);
        var hostButtons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        hostButtons.Children.Add(sManualShareButton);
        hostButtons.Children.Add(sHostButton);
        DockPanel.SetDock(hostButtons, Dock.Right);
        shareRow.Children.Add(hostButtons);
        shareRow.Children.Add(shareInfo);
        box.Children.Add(shareRow);

        sViewers = Label("", 13, "dim");
        box.Children.Add(sViewers);

        sManualCodeRow = new DockPanel { Margin = new Thickness(0, 6, 0, 2), LastChildFill = false };
        sManualCodeRow.Children.Add(Label("Lobby code    ", 13, "dim"));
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
        sInviteRow.Children.Add(Label("Invite code    ", 13, "dim"));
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

        sInviteOnlyToggle = new CheckBox { Content = "Require the invite code to point" };
        sInviteOnlyToggle.Click += (_, _) =>
        {
            try { manager.SetPref("hostInviteOnly", JsonValue.Create(sInviteOnlyToggle.IsChecked == true)); } catch (Exception ex) { Error(ex); }
        };
        box.Children.Add(sInviteOnlyToggle);
        sClearPointersButton = ActionButton("Clear pointers", () => manager.ClearPointers());
        StandaloneRow(box, "Pointers", "Hide every viewer pointer from your overlay.", sClearPointersButton);

        var areaTitle = Label("Share area", 14, "fg", true);
        areaTitle.Margin = new Thickness(0, 10, 0, 0);
        box.Children.Add(areaTitle);
        string[] shareModes = ["monitor", "window", "region"];
        sShareModeCombo = StandaloneCombo(["Whole monitor", "Window", "Custom region"], i => manager.SetPref("shareMode", shareModes[i]));
        StandaloneRow(box, "Area", "What your Discord stream shows.", sShareModeCombo);

        sShareMonitorCombo = StandaloneCombo(ScreenLabels(), i => manager.SetPref("shareMonitor", JsonValue.Create(i + 1)));
        sShareMonitorRow = StandaloneRow(box, "Monitor", "The display you share.", sShareMonitorCombo);

        var windowPick = ActionRow(box, "Window", "Choose window…", PickShareWindow);
        sShareWindowRow = windowPick.Row;
        sShareWindowText = windowPick.Detail;
        var regionPick = ActionRow(box, "Custom region", "Select area", PickShareRegion);
        sShareRegionRow = regionPick.Row;
        sShareRegionText = regionPick.Detail;

        sShareNote = Label("Stream the same area in Discord: Entire screen for a monitor, the whole window, or the same region. If pointers are offset, share a whole monitor or reselect the region around the video.", 13, "dim");
        sShareNote.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(sShareNote);

        // ---- Watch ----
        box = Card();
        box.Children.Add(Label("Watch a stream", 16, "fg", true));
        sLiveRow = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 8, 0, 0) };
        sLiveRow.Children.Add(Label("Live in your voice channel", 13, "dim"));
        sNextStreamButton = SButton("Next stream", () => manager.NextStream(), false, 10, 5);
        DockPanel.SetDock(sNextStreamButton, Dock.Right);
        sLiveRow.Children.Add(sNextStreamButton);
        var refresh = SButton("Refresh", manager.RefreshLobby, false, 10, 5);
        DockPanel.SetDock(refresh, Dock.Right);
        sLiveRow.Children.Add(refresh);
        box.Children.Add(sLiveRow);
        sStreamsPanel = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        box.Children.Add(sStreamsPanel);

        sWatchStatus = Label("", 14, "fg", true);
        sWatchStatus.Margin = new Thickness(0, 10, 0, 2);
        box.Children.Add(sWatchStatus);
        sWatchError = Label("", 13, "dim");
        box.Children.Add(sWatchError);
        sWatchButtonsRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 2) };
        sStopWatchButton = ActionButton("Stop watching", () => manager.StopViewer());
        sRetryWatchButton = ActionButton("Watch again", () => manager.RetryViewer(), true);
        sRetryWatchButton.Margin = new Thickness(8, 0, 0, 0);
        sWatchButtonsRow.Children.Add(sStopWatchButton);
        sWatchButtonsRow.Children.Add(sRetryWatchButton);
        box.Children.Add(sWatchButtonsRow);

        sInviteUnlockRow = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        sInviteHint = Label("Enter the host's invite code to point.", 13, "dim");
        sInviteUnlockRow.Children.Add(sInviteHint);
        var unlockLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        sInviteBox = CodeBox("Invite code from the host");
        unlockLine.Children.Add(sInviteBox);
        sUnlockCodeButton = ActionButton("Unlock pointing", () =>
        {
            if (sInviteBox != null && manager.Snapshot.VerifyingCode == false) manager.SubmitViewerCode(sInviteBox.Text);
        }, true);
        sUnlockCodeButton.Margin = new Thickness(8, 0, 0, 0);
        unlockLine.Children.Add(sUnlockCodeButton);
        sInviteUnlockRow.Children.Add(unlockLine);
        box.Children.Add(sInviteUnlockRow);

        var manualTitle = Label("Join with a lobby code", 14, "fg", true);
        manualTitle.Margin = new Thickness(0, 12, 0, 0);
        box.Children.Add(manualTitle);
        var manualLine = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        sManualCodeBox = CodeBox("ABCD-EFGH-JKLM-NPQR");
        manualLine.Children.Add(sManualCodeBox);
        var manualButton = ActionButton("Watch with code", () =>
        {
            if (sManualCodeBox != null) manager.StartViewerManual(sManualCodeBox.Text);
        }, true);
        manualButton.Margin = new Thickness(8, 0, 0, 0);
        manualLine.Children.Add(manualButton);
        box.Children.Add(manualLine);
        var manualHint = Label("Works without Discord sign-in. Ask the host for their lobby code.", 13, "dim");
        manualHint.Margin = new Thickness(0, 4, 0, 0);
        box.Children.Add(manualHint);

        var watchAreaTitle = Label("Watch area", 14, "fg", true);
        watchAreaTitle.Margin = new Thickness(0, 12, 0, 0);
        box.Children.Add(watchAreaTitle);
        sWatchModeCombo = StandaloneCombo(["Discord focus", "Whole monitor", "Custom region"], i => manager.SetPref("watchMode", i == 0 ? "focus" : i == 1 ? "monitor" : "region"));
        StandaloneRow(box, "Area", "Where the Discord stream video is shown.", sWatchModeCombo);
        sWatchMonitorCombo = StandaloneCombo(ScreenLabels(), i => manager.SetPref("watchMonitor", JsonValue.Create(i + 1)));
        sWatchMonitorRow = StandaloneRow(box, "Monitor", "The display with the stream.", sWatchMonitorCombo);
        var watchRegion = ActionRow(box, "Custom region", "Select area", PickWatchRegion);
        sWatchRegionRow = watchRegion.Row;
        sWatchRegionText = watchRegion.Detail;
        var watchNote = Label("Whole monitor: choose Watch, then enlarge that stream in Discord on the selected display. Hold Left Shift over the video. Use Custom region if detection fails.", 13, "dim");
        watchNote.Margin = new Thickness(0, 6, 0, 0);
        box.Children.Add(watchNote);

        // ---- Overlay ----
        box = Card();
        var overlayRow = ActionRow(box, "Desktop overlay", "Overlay settings", OnOverlayAction);
        sOverlayDetail = overlayRow.Detail;
        sOverlayButton = overlayRow.Button;
        box.Children.Add(Label("The overlay draws pointers over Discord. It never captures your screen or takes focus. Lobby codes work without Discord sign-in; automatic matching needs the relay's Discord bot and your sign-in.", 13, "dim"));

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

    void OnOverlayAction()
    {
        if (manager.Snapshot.OverlayMissing)
        {
            RunWork(async () =>
            {
                await Updates.Apply(["overlay"], null, false, Report);
                return "Desktop overlay installed.";
            });
        }
        else ShowPage(3);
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
            var button = ActionButton(watching ? "Watching" : "Watch", () => manager.WatchOwner(userId), !watching);
            button.IsEnabled = !watching;
            DockPanel.SetDock(button, Dock.Right);
            if (s.WatchMode != "focus") line.Children.Add(button);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
            text.Children.Add(Label(stream.Handle ?? (stream.Name == "Member" ? "Discord stream · " + userId[^Math.Min(4, userId.Length)..] : stream.Name), 14, "fg", true));
            text.Children.Add(Label(watching ? "Live stream" : "Sharing now", 13, "dim"));
            line.Children.Add(text);
            sStreamsPanel.Children.Add(line);
        }
    }
}
