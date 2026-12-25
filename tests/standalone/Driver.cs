using LookHere;

/// <summary>
/// Runs the real launcher state machine and overlay for scripts/test-recovery.mjs. The script types what a person
/// does on stdin and reads every state change from stdout. Only the Discord window is simulated.
/// </summary>
static class Driver
{
    public static async Task<int> Run(string person)
    {
        new DiscordAuth().SaveToken(new DiscordToken(person.PadRight(32, 'x'), null,
            DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds(), "12345678"));
        string file = Path.Combine(Install.Root, "launcher.json");
        var prefs = Install.LoadOrReset(file);
        using var manager = new StandaloneManager(prefs, () => { lock (prefs) File.WriteAllText(file, prefs.ToJsonString()); });

        var gate = new object();
        string last = "";
        manager.Changed += () =>
        {
            var s = manager.Snapshot;
            string line = JsonSerializer.Serialize(new
            {
                relay = s.RelayStatus,
                lobby = s.LobbyText,
                hint = s.LobbyHint,
                inCall = s.InLobby,
                live = s.OtherStreams.Select(o => o.UserId),
                sharing = s.HostConnected && s.HostStatus == "connected",
                sharePaused = s.AutoHostPaused,
                invite = s.InviteCode,
                guests = s.IncomingViewers.Select(v => v.Name),
                pointingAt = s.ViewerStatus == "watching" && s.CanPoint ? s.WatchingOwnerId : null,
                viewer = s.ViewerStatus,
                needsCode = s.CodeRequired,
                chosen = s.SelectedOwners,
                waitingFor = s.WaitingFor,
                overlays = OverlayStarts()
            });
            lock (gate)
            {
                if (line == last) return;
                last = line;
                Console.WriteLine(line);
            }
        };
        manager.Start();

        var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        var place = new Area(screen.X + 10, screen.Y + 10, 640, 360);
        string video = "none";
        int missed = 0;
        using var stop = new CancellationTokenSource();
        var scan = Task.Run(async () =>
        {
            // The pace and the rules of DiscordTiles.Follow.
            while (!stop.IsCancellationRequested)
            {
                lock (gate)
                {
                    bool seen = video != "none" && missed == 0 && manager.Snapshot.ViewerActive;
                    if (missed > 0) missed--;
                    manager.SetFocus(seen ? new FocusedTile(1, video, place) : null);
                }
                await Task.Delay(200);
            }
        });

        while (await Console.In.ReadLineAsync() is string line && line != "quit")
        {
            string[] words = line.Split(' ');
            lock (gate)
            {
                switch (words[0])
                {
                    case "watch": manager.WatchOwner(words[1]); break;
                    case "remove": manager.UnwatchOwner(words[1]); break;
                    case "watch-again": manager.RetryViewer(); break;
                    case "video": video = words[1]; break;
                    case "miss": missed = int.Parse(words[1]); break;
                    case "move": place = place with { X = place.X + int.Parse(words[1]) }; break;
                    case "monitor": manager.SetPref("discordMonitor", int.Parse(words[1])); break;
                    case "invite-only": manager.SetPref("hostInviteOnly", true); break;
                    case "code": manager.SubmitViewerCode(words[1]); break;
                    case "stop-sharing": manager.StopHost(); break;
                    case "stop-watching": manager.StopViewer(); break;
                    default: throw new ArgumentException(line);
                }
            }
        }
        stop.Cancel();
        await scan;
        return 0;
    }

    private static int OverlayStarts()
    {
        try
        {
            using var log = new StreamReader(new FileStream(Path.Combine(Install.Root, "launcher.log"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return log.ReadToEnd().Split("Standalone overlay started.").Length - 1;
        }
        catch (FileNotFoundException) { return 0; }
    }
}
