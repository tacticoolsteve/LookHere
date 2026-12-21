global using System.Drawing;
using LookHere;
using LookHereOverlay;
using System.Windows.Forms;
using System.Runtime.InteropServices;

static class Test
{
    [DllImport("user32.dll")] static extern long GetWindowLongPtrW(nint hwnd, int index);
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    static void Assert(bool ok, string test)
    {
        if (!ok) throw new Exception(test);
        Console.WriteLine("PASS " + test);
    }

    [DllImport("user32.dll")] static extern nint WindowFromPoint(Point point);
    delegate bool WindowCallback(nint hwnd, nint state);
    [DllImport("user32.dll")] static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(nint hwnd, out int pid);

    [STAThread]
    static void Main(string[] args)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        if (args is ["--probe", var pid, var mode])
        {
            nint hwnd = 0;
            EnumWindows((h, _) =>
            {
                GetWindowThreadProcessId(h, out int id);
                if (id != int.Parse(pid) || !NativeMethods.IsWindowVisible(h)) return true;
                NativeMethods.GetWindowRect(h, out var rect);
                if (mode == "idle" ? rect.Right - rect.Left == 1 :
                    rect.Left <= 500 && rect.Right > 500 && Math.Abs((rect.Top + rect.Bottom) / 2 - 775) <= 2)
                    hwnd = h;
                return hwnd == 0;
            }, 0);
            Assert(hwnd != 0, "packaged overlay " + mode);
            Assert(GetForegroundWindow() != hwnd, "visible overlay does not own focus");
            if (mode == "active") Assert(WindowFromPoint(new Point(500, 775)) != hwnd, "hit test passes through overlay");
            return;
        }
        var temp = Directory.CreateTempSubdirectory("LookHere-Test-").FullName;
        Environment.SetEnvironmentVariable("LOCALAPPDATA", temp);
        Environment.SetEnvironmentVariable("APPDATA", Path.Combine(temp, "Roaming"));
        Environment.SetEnvironmentVariable("VENCORD_USER_DATA_DIR", null);
        Assert(Install.Local == temp && Install.Config.StartsWith(temp), "isolated environment");
        var resources = Directory.CreateDirectory(Path.Combine(temp, "Discord", "app-1.0.9999", "resources")).FullName;
        var file = Path.Combine(resources, "app.asar");
        File.WriteAllText(file, "fixture");
        Directory.CreateDirectory(Path.GetDirectoryName(Install.Config)!);
        File.WriteAllText(Install.Config, """{"plugins":{"Other":{"keep":true},"LookHere":{"holdHotkey":"KeyP","relayUrl":"old"}}}""");
        foreach (var name in Updates.Names.Values.Append("manifest.json"))
            File.Copy(Path.Combine("release", "bundle", name), Path.Combine(Install.App, name), true);
        void Apply() => Updates.Apply(["overlay", "plugin"], null, true, _ => { }).GetAwaiter().GetResult();
        Apply();
        var discord = Discord.Detect()!;
        Assert(discord.Managed && File.ReadAllText(discord.Original) == "fixture", "Vencord CLI install");
        Assert(Install.Options()["holdHotkey"]!.ToString() == "KeyP" && Install.Options()["relayUrl"]!.ToString() == Relay.Origin
            && Install.Load(Install.Config)["plugins"]!["Other"]!["keep"]!.GetValue<bool>(), "settings migration");
        File.Delete(Install.Patcher);
        File.WriteAllText(Install.Overlay, "corrupt");
        Apply();
        Assert(File.Exists(Install.Patcher) && Install.VersionOf("overlay") == "0.3.3", "repair");
        File.WriteAllText(Install.Overlay, "old");
        File.AppendAllText(Path.Combine(Install.App, "Plugin.zip"), "corrupt");
        try { Apply(); throw new Exception("Corrupt download accepted"); }
        catch (InvalidDataException) { Assert(File.ReadAllText(Install.Overlay) == "old", "bad checksum rolls back preceding component"); }
        using (var locked = File.Open(Install.Patcher, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { using var batch = new FileBatch(); batch.Text(Install.Overlay, "new"); batch.Text(Install.Patcher, "next"); throw new Exception("locked write"); }
            catch (IOException) { Assert(File.ReadAllText(Install.Overlay) == "old", "locked file rollback"); }
        }
        Install.Uninstall();
        Assert(File.ReadAllText(file) == "fixture" && !File.Exists(Install.Overlay) && !File.Exists(Install.Patcher) && File.Exists(Install.Config), "uninstall");
        File.Copy(Path.Combine("release", "bundle", "Plugin.zip"), Path.Combine(Install.App, "Plugin.zip"), true);
        var standard = Path.Combine(Install.Standard, "dist", "patcher.js");
        Directory.CreateDirectory(Path.GetDirectoryName(standard)!);
        File.WriteAllText(standard, "// Vencord abcdefg\n// Standalone: true");
        var originalLoader = "require(" + JsonSerializer.Serialize(standard) + ")";
        File.Move(file, discord.Original);
        File.WriteAllText(file, originalLoader);
        Apply();
        Install.Uninstall();
        Assert(File.ReadAllText(file) == originalLoader && File.Exists(standard), "restore prior standalone Vencord");
        File.WriteAllText(standard, "// Standalone: false");
        try { Apply(); throw new Exception("Unexpected replacement of custom build"); }
        catch (IOException) { Assert(File.ReadAllText(file) == originalLoader && !File.Exists(Install.Overlay), "unrelated custom build protected"); }
        using var app = new Form { Text = "LookHere test window", StartPosition = FormStartPosition.Manual, Location = new Point(100, 110), ClientSize = new Size(740, 410) };
        app.Show();
        bool FrameMatches() => CaptureArea.Frame(app.Handle, Environment.ProcessId) is Rectangle frame
            && frame.Contains(app.RectangleToScreen(app.ClientRectangle)) && frame.Width <= app.Width && frame.Height <= app.Height;
        Assert(FrameMatches(), "window frame bounds cover client area");
        Assert(CaptureArea.WindowForProcess(Environment.ProcessId, "LookHere test window") == app.Handle, "process window lookup by title");
        Assert(CaptureArea.WindowForProcess(Environment.ProcessId, "") == app.Handle, "process window lookup by size");
        Assert(LookHere.Windows.Frame(app.Handle, Environment.ProcessId) is Area testFrame && testFrame.Width > 0 && testFrame.Height > 0
            && LookHere.Windows.Frame(app.Handle, Environment.ProcessId + 1) == null && LookHere.Windows.IsWindow(app.Handle) && !LookHere.Windows.IsWindow(0), "standalone window frame validation");
        app.Location = new Point(200, 160);
        Assert(FrameMatches(), "window frame follows the window");
        foreach (var n in new[] { 0d, .25, .5, .75, 1d })
            foreach (var w in new[] { 1080, 1920, 3440, 3840, 5120 })
                if (Math.Abs(CaptureArea.Pixel(n, w) - Math.Min(n * w, w - 1)) > .01) throw new Exception("pixel");
        Assert(CaptureArea.Valid(new Rectangle(-3440, -200, 3440, 1440)) != null, "negative origin, corners and intermediate pixels");
        for (int trial = 0; trial < 5; trial++)
        {
            var before = GetForegroundWindow();
            using var overlay = new OverlayForm(new StartupPayload { WsUrl = Relay.WebSocketUrl, SessionId = "fixture1", OverlayToken = new string('a', 30) });
            long flags = GetWindowLongPtrW(overlay.Handle, -20);
            long required = NativeMethods.WS_EX_LAYERED | NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TRANSPARENT | NativeMethods.WS_EX_TOOLWINDOW;
            Assert((flags & required) == required, $"layered, transparent, no-activate tool window (styles 0x{flags:X})");
            // Foreground ownership can change independently, especially on shared CI desktops.
            var after = GetForegroundWindow();
            Assert(after != overlay.Handle && (flags & 8) != 0, $"topmost without focus, foreground {before:X} -> {after:X}, overlay {overlay.Handle:X}");
        }
        // Standalone helpers, Discord sign-in storage, lobby parsing and overlay payloads.
        Assert(Standalone.DiscoveryKey("guild9", "chan1", "owner1") == "zKY9v_WZ5NeEUFISvVSkRQ"
            && Standalone.DiscoveryKey(null, "chan1", "owner1") == "iiZt3K2lNPGlnBcW7eOKYQ", "discovery key matches the Vencord plugin formula");
        string lobbyCode = Standalone.NewLobbyCode();
        Assert(Standalone.FormatLobbyCode(Standalone.NormalizeLobbyCode(lobbyCode)!) == lobbyCode
            && Standalone.NormalizeLobbyCode(lobbyCode.ToLowerInvariant())?.Length == 16
            && Standalone.NormalizeLobbyCode("ABCD-EFGH-JKLM-NPQR") == "ABCDEFGHJKLMNPQR"
            && Standalone.NormalizeLobbyCode("ABCD-EFGH-JKLM-NPQ0") == null
            && Standalone.NormalizeLobbyCode("ABCD-EFGH-JKL") == null, "manual lobby code format and validation");
        Assert(Standalone.VirtualKey("ShiftLeft") == 0xA0 && Standalone.VirtualKey("KeyP") == 'P' && Standalone.VirtualKey("Digit7") == '7'
            && Standalone.VirtualKey("F12") == 0x7B && Standalone.VirtualKey("Backquote") == 0xC0 && Standalone.VirtualKey("bogus") == 0xA0, "standalone hotkey virtual keys");
        string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        string authorize = Standalone.AuthorizeUrl("123456789", "chal", "st");
        Assert(Standalone.PkceChallenge(verifier) == "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM"
            && Standalone.NewPkceVerifier().Length is >= 43 and <= 128
            && authorize.Contains("code_challenge_method=S256") && authorize.Contains("scope=identify")
            && authorize.Contains("redirect_uri=http%3A%2F%2F127.0.0.1%3A47800%2Fcallback"), "PKCE challenge and Discord authorize URL");
        foreach (var dpi in new[] { 96, 120, 144, 192 })
        {
            int scale(int n) => n * dpi / 96;
            var watch = new Rectangle(-scale(1600), -scale(120), scale(1600), scale(900));
            var picture = CaptureArea.FitContent(watch, 4d / 3);
            Assert(picture == new Rectangle(-scale(1400), -scale(120), scale(1200), scale(900))
                && !picture.Contains(watch.Left, watch.Top)
                && CaptureArea.Pixel((watch.Left + watch.Width / 2 - picture.Left) / (double)picture.Width, 2560) == 1280
                && CaptureArea.Pixel(1, 1440) == 1439, $"physical pixels, pillarbox and negative monitor at {dpi} DPI");
            var resized = CaptureArea.FitContent(watch, 2);
            Assert(resized.Y == watch.Y + watch.Height / 18 && resized.Height == scale(800)
                && !resized.Contains(watch.Left, watch.Top), $"resize and letterbox at {dpi} DPI");
        }
        var fitArea = Area.FitContent(new Area(0, 0, 1000, 1000), 2.0);
        Assert(fitArea == new Area(0, 250, 1000, 500) && Area.FitContent(new Area(10, 20, 100, 50), null) == new Area(10, 20, 100, 50)
            && Area.FitContent(new Area(0, 0, 400, 800), 1.0) == new Area(0, 200, 400, 400) && Area.FromJson(fitArea.ToJson()) == fitArea
            && Area.FromJson(JsonNode.Parse("""{"x":0,"y":0,"width":0,"height":10}""")) == null, "aspect fit and area JSON validation");
        var tokenFile = Path.Combine(temp, "discord.dat");
        var auth = new DiscordAuth(tokenFile);
        var token = new DiscordToken(new string('t', 40), new string('r', 40), DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeMilliseconds(), "123456789");
        auth.SaveToken(token);
        Assert(!System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(tokenFile)).Contains("tttttttttt"), "Discord token is encrypted at rest");
        Assert(new DiscordAuth(tokenFile).LoadToken() == token, "Discord token DPAPI round trip");
        auth.SignOut();
        Assert(!File.Exists(tokenFile) && new DiscordAuth(tokenFile).LoadToken() == null, "Discord sign out removes the stored token");
        var lobbyInfo = RelayApi.ParseLobby(JsonNode.Parse("""{"guildId":"g1","guildName":"Guild","channelId":"c1","channelName":"Voice","members":[{"id":"u1","name":"Ana","streaming":true},{"id":"u2","name":"Ben","streaming":false}],"streams":[{"userId":"u1","name":"Ana"}]}"""));
        Assert(lobbyInfo != null && Standalone.LobbyLabel(lobbyInfo) == "Guild / Voice" && Standalone.IsStreaming(lobbyInfo, "u1") && !Standalone.IsStreaming(lobbyInfo, "u2")
            && Standalone.PickStream(lobbyInfo, "u2", "u1")?.UserId == "u1" && Standalone.PickStream(lobbyInfo, "u1", null) == null
            && Standalone.NextStream(lobbyInfo, "u2", "u1")?.UserId == "u1" && RelayApi.ParseLobby(JsonNode.Parse("""{"guildId":"g1","channelId":""}""")) == null, "Discord lobby parsing and stream choice");
        Assert(Standalone.PickStream(lobbyInfo!, "u2", null) == null
            && Standalone.PickStream(lobbyInfo!, "u2", "gone") == null, "no automatic fallback to someone else's stream");
        foreach (var video in new[] { new Rectangle(0, 0, 1920, 1080), new Rectangle(3069, 113, 1280, 719) })
        {
            var picture = CaptureArea.FitContent(video, 1.7778);
            foreach (double f in new[] { 0.0, 0.25, 0.5, 0.75, 0.99 })
            {
                int x = (int)Math.Round(f * picture.Width), y = (int)Math.Round(f * picture.Height);
                Assert(CaptureArea.TryNormalize(picture, picture.Left + x, picture.Top + y, out double nx, out double ny)
                    && Math.Abs(CaptureArea.Pixel(Math.Round(nx, 4), 2560) - 2560 * f) < 1.2
                    && Math.Abs(CaptureArea.Pixel(Math.Round(ny, 4), 1440) - 1440 * f) < 1.2,
                    $"1080p viewer to 1440p host at {f:P0} in {video}");
            }
            Assert(!CaptureArea.TryNormalize(picture, picture.Left, picture.Bottom + 12, out _, out _), "exclude thumbnail strip");
        }
        var big = new FocusedTile(1, "friend", new Area(3069, 113, 1280, 719));
        var small = new FocusedTile(1, "someone", new Area(2946, 839, 132, 113));
        Assert(FocusedTile.Largest([small, big]) == big && FocusedTile.Largest([big, big]) == null
            && FocusedTile.Largest([small]) == null && FocusedTile.Largest([big with { Name = "" }, small]) == null,
            "focus ignores thumbnails, equal grids and cameras");
        var focusedLobby = lobbyInfo! with { Streams = [new LobbyStream("a", "Member", "friend"), new LobbyStream("b", "Friend", "another")] };
        Assert(big.Match(focusedLobby, "b")?.UserId == "a" && big.Match(focusedLobby, "a") == null
            && small.Match(focusedLobby, "b") == null, "match verified handle, exclude self and unrelated streams");
        var viewerPayload = StartupPayload.Parse(JsonSerializer.Serialize(new
        {
            wsUrl = Relay.WebSocketUrl, monitor = 1,
            viewer = new { sessionId = "session12345", viewerToken = new string('v', 30), wsUrl = Relay.WebSocketUrl, area = new { x = -1920, y = 0, width = 1920, height = 1080 }, hotkeyVk = 0xA0, requireDiscordFocus = true },
            scale = 1.0, dot = false, showNames = true
        }));
        Assert(!viewerPayload.HasHost && viewerPayload.Viewer != null && viewerPayload.Viewer.Area == new Rectangle(-1920, 0, 1920, 1080)
            && viewerPayload.Viewer.HotkeyVk == 0xA0, "viewer-only overlay payload");
        var bothPayload = StartupPayload.Parse(JsonSerializer.Serialize(new
        {
            wsUrl = Relay.WebSocketUrl, sessionId = "session12345", overlayToken = new string('o', 30), monitor = 1, region = new { x = 0, y = 0, width = 2560, height = 1440 },
            viewer = new { sessionId = "session67890", viewerToken = new string('w', 30), area = new { x = 0, y = 0, width = 1280, height = 720 } },
            scale = 1.25, dot = true, showNames = false
        }));
        Assert(bothPayload.HasHost && bothPayload.Viewer != null && bothPayload.Region == new Rectangle(0, 0, 2560, 1440)
            && bothPayload.Viewer.Area == new Rectangle(0, 0, 1280, 720) && bothPayload.Viewer.WsUrl == Relay.WebSocketUrl
            && bothPayload.Scale == 1.25f && bothPayload.Dot && !bothPayload.ShowNames, "host and viewer overlay payload together");
        bool missingAreaRejected = false;
        try { StartupPayload.Parse("""{"wsUrl":"wss://lookhere-relay.onrender.com/ws","viewer":{"sessionId":"session12345","viewerToken":"vvvvvvvvvvvvvvvvvvvvvvvvvvvvvv"}}"""); }
        catch (FormatException) { missingAreaRejected = true; }
        Assert(missingAreaRejected, "viewer overlay payload requires a watch area");
        Directory.Delete(temp, true);
    }
}
