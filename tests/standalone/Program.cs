using LookHere;

// This project links the real launcher state machine to a loopback-only relay.
if (args is ["--overlay"]) return LookHereOverlay.Program.Main();
// Never the real Discord. Port 1 answers nobody.
DiscordCarrier.Discord = ("127.0.0.1", int.Parse(Environment.GetEnvironmentVariable("TEST_DISCORD_PORT") ?? "1"));
// scripts/test-recovery.mjs keeps the folder, so a restarted app finds its settings.
var root = args is [_, "--drive", _] ? args[2] : Directory.CreateTempSubdirectory("LookHere-lobby-test-").FullName;
Environment.SetEnvironmentVariable("LOCALAPPDATA", root);
Environment.SetEnvironmentVariable("APPDATA", Path.Combine(root, "Roaming"));
Environment.SetEnvironmentVariable("VENCORD_USER_DATA_DIR", null);
if (Install.Local != root) throw new Exception("Test isolation failed");
Directory.CreateDirectory(Install.Root);
if (args is [_, "--drive", _]) return await Driver.Run(args[0]);
try
{
    new DiscordAuth().SaveToken(new DiscordToken(args[0].PadRight(32, 'x'), null,
        DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds(), "12345678"));
    bool monitor = args[0] == "A";
    var prefs = monitor ? new JsonObject { ["preferredOwner"] = "B" } : new JsonObject { ["watchMode"] = "focus", ["shareMode"] = "region" };
    using var manager = new StandaloneManager(prefs, () => { });
    manager.Start();
    var screen = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
    var bounds = new Area(screen.X + 10, screen.Y + 10, 640, 360);
    var target = new FocusedTile(1, monitor ? "B" : "A", bounds);
    var alternate = target with { Name = "C" };
    var restored = false;
    var switched = false;
    var removed = false;
    var chosen = new HashSet<string>();
    var reported = new HashSet<string>();
    for (int i = 0; i < 450; i++)
    {
        await Task.Delay(200);
        var s = manager.Snapshot;
        if (!monitor && s.ViewerCount > 1) throw new Exception("Duplicate incoming viewer after switching");
        if (s.ViewerCount != s.IncomingViewers.Count) throw new Exception("Viewer list and count disagree");
        if (s.WatchMonitor != 0 || s.ShareMode != "monitor") throw new Exception("Every installation must start with automatic monitor choice");
        if (s.InLobby && s.OtherStreams.Count == 2 && s.HostConnected && chosen.Add(s.HostLobbyName))
        {
            if (monitor)
            {
                switched = removed = false;
                await Task.Delay(700);
                if (!manager.Snapshot.SelectedOwners.Order().SequenceEqual(["B", "C"]))
                    throw new Exception("Everyone who streams should be watched without a click");
                if (manager.Snapshot.ViewerWatching || manager.Snapshot.ViewerStatus != "focus")
                    throw new Exception("A viewer token was requested before Discord showed the video");
            }
        }
        if (monitor && s.ViewerStatus == "watching" && s.WatchingOwnerId == "B" && !switched)
        {
            if (s.SelectedOwners.Length != 2) throw new Exception("Expected two selections");
            if (!restored)
            {
                manager.SetFocus(null);
                await Task.Delay(16500);
                if (manager.Snapshot.ViewerStatus != "focus" || !manager.Snapshot.HostConnected)
                    throw new Exception("Losing the video should pause watching and preserve hosting");
                manager.SetFocus(target);
                restored = true;
                continue;
            }
            if (!s.CanPoint) throw new Exception("Recovered viewer lacks pointer access");
            switched = true;
        }
        if (monitor && switched && !removed && s.WatchingOwnerId == "C" && s.ViewerStatus == "watching")
        {
            manager.UnwatchOwner("C");
            await Task.Delay(500);
            manager.SetFocus(alternate);
            await Task.Delay(400);
            if (manager.Snapshot.ViewerWatching || manager.Snapshot.SelectedOwners.Contains("C"))
                throw new Exception("Removed streamer still receives focus");
            removed = true;
        }
        // Watching starts by itself as soon as Discord shows a video, so none is shown before the check above.
        if (s.InLobby && (!monitor || chosen.Contains(s.HostLobbyName))) manager.SetFocus(monitor && switched && !removed ? alternate : target);
        if (s.HostConnected && s.ViewerStatus == "watching" &&
            (!monitor || (removed && s.WatchingOwnerId == "B" && s.ViewerCount == 2))
            && reported.Add(s.HostLobbyName)) Console.WriteLine(s.HostLobbyName);
        if (reported.Count == 3)
        {
            await Console.In.ReadLineAsync();
            if (monitor)
            {
                manager.StartHostManual();
                for (int n = 0; n < 50 && !(manager.Snapshot.HostMode == "manual" && manager.Snapshot.HostConnected); n++)
                    await Task.Delay(200);
                manager.StartViewerManual(manager.Snapshot.HostLobbyCode);
                for (int n = 0; n < 50; n++)
                {
                    manager.SetFocus(target);
                    await Task.Delay(200);
                    var manual = manager.Snapshot;
                    if (manual.ViewerMode == "manual" && manual.ViewerStatus == "watching" && manual.CanPoint)
                    {
                        Console.Error.WriteLine("PASS manual lobby in monitor mode with voice discovery enabled");
                        return 0;
                    }
                }
                throw new Exception("Manual lobby video was dropped by voice discovery");
            }
            return 0;
        }
    }
    throw new TimeoutException("Expected two-way sharing after channel switch and restart");
}
finally
{
    Directory.Delete(root, true);
}

static class Relay
{
    public static string Origin => "http://127.0.0.1:" + ushort.Parse(Environment.GetEnvironmentVariable("TEST_PORT")!);
    public static string WebSocketUrl => Origin.Replace("http:", "ws:") + "/ws";
}
