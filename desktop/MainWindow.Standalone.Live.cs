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
            sAccountTitle!.Text = s.SignedIn ? s.AccountName : "Discord";
            var avatarKey = s.AccountName + "|" + s.AccountAvatar;
            if (avatarKey != sAvatarKey)
            {
                sAvatarKey = avatarKey;
                sAccountAvatar!.Child = Avatar(s.AccountName, s.AccountAvatar);
            }
            sAccount!.Text = !s.Configured ? "Discord lobbies not set up on this relay"
                : s.SignedIn ? "Discord connected"
                : s.SigningIn ? "Waiting for your browser…"
                : "Not signed in";
            sAccount.Text += "  ·  " + s.RelayStatus + (s.Configured ? s.BotReady ? "  ·  Bot online" : "  ·  Bot offline" : "");
            sSignButton.Content = s.SignedIn ? "Sign Out" : s.SigningIn ? "Signing In…" : "Sign In";
            sSignButton.IsEnabled = !s.SigningIn && (s.SignedIn || s.Configured);
            sLobbyText!.Text = s.LobbyText;
            sLobbyHint!.Text = s.LobbyHint;
            sLobbyHint.Visibility = Shown(s.LobbyHint.Length > 0);
            sAutoToggle.IsChecked = s.AutoLobby;
            sPluginNote!.Text = s.PluginActive
                ? "Quit Discord, then disconnect the old integration to enable automatic matching."
                : "";
            sPluginNote.Visibility = Shown(s.PluginActive);
            sDisconnectButton!.Visibility = Shown(s.PluginActive);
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
                hostStatus = "Disconnect the old integration above.";
            }
            else
            {
                hostStatus = s.SelfStreaming ? "Not sharing." : "Start a stream in Discord or share with a lobby code.";
            }
            sHostDetail!.Text = hostStatus;

            string hostButton;
            bool hostEnabled = true;
            if (s.HostActive) hostButton = "Stop Sharing";
            else if (s.CanAutoHost && s.AutoHostPaused) hostButton = "Share Again";
            else if (s.CanAutoHost && s.HostStatus == "error") hostButton = "Try Sharing Again";
            else if (s.CanAutoHost) { hostButton = "Starting…"; hostEnabled = false; }
            else hostButton = "Share With Lobby Code";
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
            sHostDetail.Foreground = Ink(s.HostConnected ? "live" : "dim");
            string incomingKey = string.Join("|", s.IncomingViewers.Select(v => v.Id + "=" + v.Name + "=" + v.AvatarUrl));
            if (incomingKey != sIncomingKey || sIncoming!.Children.Count == 0)
            {
                sIncomingKey = incomingKey;
                sIncoming!.Children.Clear();
                if (s.IncomingViewers.Count == 0) sIncoming.Children.Add(Label("No Viewers Connected", 13, "dim"));
                foreach (var viewer in s.IncomingViewers)
                {
                    var row = new DockPanel { Margin = new Thickness(0,3,0,3) };
                    row.Children.Add(Avatar(viewer.Name, viewer.AvatarUrl));
                    row.Children.Add(Label(viewer.Name, 14, "fg", true));
                    sIncoming.Children.Add(row);
                }
            }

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
            string streamsKey = string.Join("|", s.OtherStreams.Select(x => x.UserId + "=" + x.Name + "=" + x.Handle + "=" + x.AvatarUrl + "=" + x.Ready))
                + "#" + s.WatchMode + "#" + s.WatchingOwnerId + "#" + s.ViewerMode
                + "#" + string.Join(",", s.SelectedOwners) + "#" + (s.ViewerStatus == "watching");
            if (streamsKey != sStreamsKey)
            {
                sStreamsKey = streamsKey;
                RebuildStreams(s);
            }
            sLiveRow!.Visibility = Shown(s.InLobby);
            sNextStreamButton!.Visibility = Shown(s.WatchMode == "region" && s.OtherStreams.Count > 1 && s.AutoLobby && !s.PluginActive);

            sStopWatchButton!.Content = s.SelectedOwners.Length > 1 ? "Stop All" : "Stop Watching";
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
                    "focus" => s.SelectedOwners.Length > 1 ? "Enlarge any selected stream in Discord to point." : "Enlarge the selected stream in Discord on the chosen monitor.",
                    "waiting" => name + " is streaming on Discord. Waiting for their LookHere host to connect…",
                    "refreshing" => "Refreshing voice access for " + name + "…",
                    "joining" => (manual ? "Looking for lobby " : "Joining ") + name + "…",
                    "connecting" => (manual ? "Joining lobby " : "Connecting to ") + name + "…",
                    "watching" => (manual ? "Watching lobby " : "Watching ") + name + (s.CanPoint ? "" : "   ·   View Only"),
                    "reconnecting" => (manual ? "Looking for lobby " : "Reconnecting to ") + name + "…",
                    _ => "Watching " + name
                };
                watchError = s.ViewerError ?? (s.ViewerStatus == "focus" && s.WatchMode != "region"
                    ? "Discord must be the active window and set to English. For other layouts, choose Custom Region." : "");
                showStop = true;
                showRetry = true;
            }
            else if (s.WaitingFor != null)
            {
                watchText = s.InLobby ? "Waiting for " + s.WaitingFor + " to stream again…"
                    : "Reconnecting. Still set to watch " + s.WaitingFor + ".";
                showStop = true;
            }
            else if (s.OtherStreams.Count > 0 && s.AutoWatchPaused)
            {
                watchText = "Automatic watching is paused.";
                showRetry = true;
            }
            else if (s.OtherStreams.Count > 0 && s.PluginActive)
            {
                watchText = "Disconnect the old integration above.";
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
            sWatchStatus.Foreground = Ink(s.ViewerStatus == "watching" ? "live" : "dim");
            sWatchError!.Text = watchError;
            sWatchError.Visibility = Shown(watchError.Length > 0);
            sWatchButtonsRow!.Visibility = Shown(showStop || showRetry);
            sStopWatchButton!.Visibility = Shown(showStop);
            sRetryWatchButton!.Content = showStop ? "Reconnect" : "Watch Again";
            sRetryWatchButton.Visibility = Shown(showRetry);

            sInviteUnlockRow!.Visibility = Shown(s.ViewerWatching && s.CodeRequired);
            sInviteHint!.Text = "This stream needs the host's invite code to point.";
            sUnlockCodeButton!.Content = s.VerifyingCode ? "Checking…" : "Unlock Pointing";
            sUnlockCodeButton.IsEnabled = !s.VerifyingCode;

            sWatchModeCombo!.SelectedIndex = s.WatchMode == "region" ? 2 : s.WatchMode == "monitor" ? 1 : 0;
            sWatchMonitorRow!.Visibility = Shown(s.WatchMode != "focus");
            sWatchMonitorCombo!.SelectedIndex = Math.Clamp(s.WatchMonitor - 1, 0, Math.Max(0, sWatchMonitorCombo.Items.Count - 1));
            sWatchRegionRow!.Visibility = Shown(s.WatchMode == "region");
            sWatchRegionText!.Text = s.WatchRegion is Area wr
                ? "Watching region: " + wr.Width + " × " + wr.Height + " at " + wr.X + ", " + wr.Y
                : "No region chosen yet. Select the area where the stream video is shown.";

        }
        finally
        {
            sUpdating = false;
        }
    }
}
