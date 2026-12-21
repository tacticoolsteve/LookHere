using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace LookHere;

public partial class MainWindow
{
    static Visibility Shown(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Updates the Standalone page in place. Called on the UI thread from manager.Changed.</summary>
    void ApplyStandalone(StandaloneSnapshot s)
    {
        if (sAccount == null || sSignButton == null || sHostButton == null || sAutoToggle == null) return;
        sUpdating = true;
        try
        {
            // ---- Discord lobby ----
            sAccount!.Text = !s.Configured ? "Discord lobbies not set up on this relay"
                : s.SignedIn ? "Signed in as " + s.AccountName
                : s.SigningIn ? "Waiting for your browser…"
                : "Not signed in";
            sAccount.Text += "  ·  " + s.RelayStatus + (s.Configured ? s.BotReady ? "  ·  Bot online" : "  ·  Bot offline" : "");
            sSignButton.Content = s.SignedIn ? "Sign out" : s.SigningIn ? "Signing in…" : "Sign in";
            sSignButton.IsEnabled = !s.SigningIn && (s.SignedIn || s.Configured);
            sLobbyText!.Text = s.LobbyText;
            sLobbyHint!.Text = s.LobbyHint;
            sLobbyHint.Visibility = Shown(s.LobbyHint.Length > 0);
            sAutoToggle.IsChecked = s.AutoLobby;
            sPluginNote!.Text = s.PluginActive
                ? "The Vencord plugin is active. Automatic lobby sharing pauses to avoid double pointers; the manual controls below still work."
                : "";
            sPluginNote.Visibility = Shown(s.PluginActive);
            sMessage!.Text = s.Message ?? "";
            sMessage.Visibility = Shown(!string.IsNullOrEmpty(s.Message));

            // ---- Share ----
            string hostStatus;
            if (s.HostActive)
            {
                hostStatus = s.HostStatus switch
                {
                    "starting" => "Starting the session…",
                    "connecting" => "Connecting to the relay…",
                    "connected" => s.HostMode == "manual" ? "Live on your lobby code" : "Live in " + s.HostLobbyName,
                    "reconnecting" => s.HostError ?? "Reconnecting…",
                    "error" => s.HostError ?? "Sharing failed.",
                    _ => "Starting…"
                };
            }
            else if (s.HostStatus == "error")
            {
                hostStatus = s.HostError ?? "Sharing failed.";
            }
            else if (s.CanAutoHost && s.AutoHostPaused)
            {
                hostStatus = "Automatic sharing is paused for this stream.";
            }
            else if (s.CanAutoHost)
            {
                hostStatus = "Starting automatically…";
            }
            else if (s.PluginActive && s.SelfStreaming)
            {
                hostStatus = "The Vencord plugin shares this stream.";
            }
            else
            {
                hostStatus = s.SelfStreaming ? "Not sharing." : "Start a stream in Discord or share with a lobby code.";
            }
            sHostDetail!.Text = hostStatus;

            string hostButton;
            bool hostEnabled = true;
            if (s.HostActive) hostButton = "Stop sharing";
            else if (s.CanAutoHost && s.AutoHostPaused) hostButton = "Share again";
            else if (s.CanAutoHost && s.HostStatus == "error") hostButton = "Try sharing again";
            else if (s.CanAutoHost) { hostButton = "Starting…"; hostEnabled = false; }
            else hostButton = "Share with lobby code";
            sHostButton.Content = hostButton;
            sHostButton.IsEnabled = hostEnabled;
            sManualShareButton!.Visibility = Shown(!s.HostActive && s.CanAutoHost);

            bool manualHost = s.HostActive && s.HostMode == "manual";
            sManualCodeRow!.Visibility = Shown(manualHost);
            sHostCode!.Text = s.HostLobbyCode;
            sInviteRow!.Visibility = Shown(s.InviteCode.Length > 0);
            sInviteCode!.Text = s.InviteCode;
            sInviteOnlyToggle!.IsChecked = s.InviteOnly;
            sViewers!.Text = s.HostConnected
                ? s.ViewerCount + (s.ViewerCount == 1 ? " viewer" : " viewers")
                    + (s.PointingCount > 0 ? "   ·   " + s.PointingCount + " pointing" : "")
                : "";
            sViewers.Visibility = Shown(s.HostConnected);
            sClearPointersButton!.IsEnabled = s.HostConnected;

            // Share area
            sShareModeCombo!.SelectedIndex = s.ShareMode == "window" ? 1 : s.ShareMode == "region" ? 2 : 0;
            sShareMonitorCombo!.SelectedIndex = Math.Clamp(s.ShareMonitor - 1, 0, Math.Max(0, sShareMonitorCombo.Items.Count - 1));
            sShareMonitorRow!.Visibility = Shown(s.ShareMode != "window");
            sShareWindowRow!.Visibility = Shown(s.ShareMode == "window");
            sShareRegionRow!.Visibility = Shown(s.ShareMode == "region");
            sShareWindowText!.Text = s.ShareTitle.Length > 0
                ? "Sharing window: " + s.ShareTitle
                : "No window chosen yet. Choose the window your Discord stream shows.";
            string sharedRegion = s.ShareRegion is Area sr
                ? "Sharing region: " + sr.Width + " × " + sr.Height + " at " + sr.X + ", " + sr.Y
                : "No region chosen yet. Select the area your Discord stream shows.";
            sShareRegionText!.Text = sharedRegion + "   (pick on monitor " + s.ShareMonitor + ")";

            // ---- Watch ----
            string streamsKey = string.Join("|", s.OtherStreams.Select(x => x.UserId + "=" + x.Name + "=" + x.Handle))
                + "#" + s.WatchMode + "#" + s.WatchingOwnerId + "#" + s.ViewerMode;
            if (streamsKey != sStreamsKey)
            {
                sStreamsKey = streamsKey;
                RebuildStreams(s);
            }
            sLiveRow!.Visibility = Shown(s.InLobby);
            sNextStreamButton!.Visibility = Shown(s.WatchMode != "focus" && s.OtherStreams.Count > 1 && s.AutoLobby && !s.PluginActive);

            string watchText;
            string watchError = "";
            bool showStop = false;
            bool showRetry = false;
            if (s.ViewerActive)
            {
                string name = s.WatchingName.Length > 0 ? s.WatchingName : "stream";
                bool manual = s.ViewerMode == "manual";
                watchText = s.ViewerStatus switch
                {
                    "focus" => "Enlarge the selected stream in Discord on the chosen monitor.",
                    "waiting" => "Waiting for " + name + " to share with LookHere…",
                    "joining" => (manual ? "Looking for lobby " : "Joining ") + name + "…",
                    "connecting" => (manual ? "Joining lobby " : "Connecting to ") + name + "…",
                    "watching" => (manual ? "Watching lobby " : "Watching ") + name + (s.CanPoint ? "" : "   ·   view only"),
                    "reconnecting" => (manual ? "Looking for lobby " : "Reconnecting to ") + name + "…",
                    _ => "Watching " + name
                };
                watchError = s.ViewerError ?? "";
                showStop = true;
            }
            else if (s.OtherStreams.Count > 0 && s.AutoWatchPaused)
            {
                watchText = "Automatic watching is paused.";
                showRetry = true;
            }
            else if (s.OtherStreams.Count > 0 && s.PluginActive)
            {
                watchText = "The Vencord plugin handles streams.";
            }
            else if (s.ViewerError != null)
            {
                watchText = s.ViewerStatus == "reconnecting" ? "Trying to watch…" : "Could not watch.";
                watchError = s.ViewerError;
                showRetry = s.CanAutoWatch;
            }
            else
            {
                watchText = s.WatchMode == "focus" && s.OtherStreams.Count > 0 ? "Enlarge a stream in Discord. If it stays unmatched, use a lobby code." : s.InLobby ? "Not watching." : "Join a voice channel or enter a lobby code.";
            }
            sWatchStatus!.Text = watchText;
            sWatchError!.Text = watchError;
            sWatchError.Visibility = Shown(watchError.Length > 0);
            sWatchButtonsRow!.Visibility = Shown(showStop || showRetry);
            sStopWatchButton!.Visibility = Shown(showStop);
            sRetryWatchButton!.Visibility = Shown(showRetry);

            sInviteUnlockRow!.Visibility = Shown(s.ViewerWatching && s.CodeRequired);
            sInviteHint!.Text = "This stream needs the host's invite code to point.";
            sUnlockCodeButton!.Content = s.VerifyingCode ? "Checking…" : "Unlock pointing";
            sUnlockCodeButton.IsEnabled = !s.VerifyingCode;

            sWatchModeCombo!.SelectedIndex = s.WatchMode == "region" ? 2 : s.WatchMode == "monitor" ? 1 : 0;
            sWatchMonitorRow!.Visibility = Shown(s.WatchMode != "focus");
            sWatchMonitorCombo!.SelectedIndex = Math.Clamp(s.WatchMonitor - 1, 0, Math.Max(0, sWatchMonitorCombo.Items.Count - 1));
            sWatchRegionRow!.Visibility = Shown(s.WatchMode == "region");
            sWatchRegionText!.Text = s.WatchRegion is Area wr
                ? "Watching region: " + wr.Width + " × " + wr.Height + " at " + wr.X + ", " + wr.Y
                : "No region chosen yet. Select the area where the stream video is shown.";

            // ---- Overlay ----
            bool installed = !s.OverlayMissing;
            string? overlayVersion = installed ? Install.VersionOf("overlay") : null;
            sOverlayDetail!.Text = installed
                ? "v" + (overlayVersion ?? "?") + (s.OverlayRunning ? "   ·   Running" : "   ·   Installed")
                : "Not installed yet — needed to draw pointers.";
            sOverlayButton!.Content = installed ? "Overlay settings" : "Install overlay";
            sOverlayButton.Background = Ink(installed ? "soft" : "accent");
            sOverlayButton.Foreground = installed ? Ink("fg") : Brushes.White;
        }
        finally
        {
            sUpdating = false;
        }
    }
}
