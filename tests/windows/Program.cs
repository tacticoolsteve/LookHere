global using System.Drawing;
using LookHere;
using LookHereOverlay;
using System.Net;
using System.Net.Http;
using System.Windows.Forms;
using System.Runtime.InteropServices;

sealed class FakeDiscord : HttpMessageHandler
{
    public Func<HttpResponseMessage> Answer = () => throw new HttpRequestException("offline");
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(Answer());
}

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
        var release = Release.Parse(File.ReadAllBytes("release/assets/manifest.json"));
        var appBytes = File.ReadAllBytes("release/bundle/LookHere.exe");
        Updates.Verify(appBytes, release.Components["launcher"].Sha256);
        Assert(Updates.Names.Count == 1 && release.Version == "0.6.11"
            && Directory.GetFiles("release/bundle").Length == 1, "one app, no plugin or separate overlay");
        appBytes[0] ^= 1;
        try { Updates.Verify(appBytes, release.Components["launcher"].Sha256); throw new Exception("Bad hash accepted"); }
        catch (InvalidDataException) { Assert(true, "damaged unified update rejected"); }
        Directory.CreateDirectory(Path.GetDirectoryName(Install.Patcher)!);
        File.WriteAllText(Install.Patcher, "fixture");
        var originalSettings = File.ReadAllText(Install.Config);
        Assert(Install.Options()["drawing"] == null, "drawing enabled by default");
        using (var batch = new FileBatch()) {
            Install.SaveOptions(batch, new JsonObject { ["scale"] = 1.25, ["drawing"] = false });
            batch.Commit();
        }
        Assert(Install.Options()["holdHotkey"]!.ToString() == "KeyP" && Install.Options()["scale"]!.GetValue<double>() == 1.25
            && Install.Options()["drawing"]!.GetValue<bool>() == false
            && File.ReadAllText(Install.Config) == originalSettings, "import preferences without editing Discord settings");
        File.WriteAllText(Install.Overlay, "old");
        using (var locked = File.Open(Install.Patcher, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            try { using var batch = new FileBatch(); batch.Text(Install.Overlay, "new"); batch.Text(Install.Patcher, "next"); throw new Exception("locked write"); }
            catch (IOException) { Assert(File.ReadAllText(Install.Overlay) == "old", "locked file rollback"); }
        }
        File.WriteAllText(Install.Overlay, "old");
        var batchWithLock = new FileBatch();
        batchWithLock.Text(Install.Overlay, "new");
        var busyFile = File.Open(Install.Overlay, FileMode.Open, FileAccess.Read, FileShare.None);
        var release1 = Task.Delay(700).ContinueWith(_ => busyFile.Dispose());
        batchWithLock.Dispose();
        release1.Wait();
        Assert(File.ReadAllText(Install.Overlay) == "old", "rollback waits for a file that is still in use");
        Install.StartupKey = @"Software\LookHere-Test-" + Guid.NewGuid().ToString("N");
        try
        {
            using var hive = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(Install.StartupKey);
            using var run = hive.CreateSubKey("Run");
            using var approved = hive.CreateSubKey(@"Explorer\StartupApproved\Run");
            string Entry() => run.GetValue("LookHere")?.ToString() ?? "";
            string own = "\"" + Environment.ProcessPath + "\" --startup";
            Assert(!Install.StartsWithWindows(), "no startup entry");
            Install.Startup(true);
            Assert(Install.StartsWithWindows() && Entry() == own, "startup entry");
            approved.SetValue("LookHere", new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 });
            Install.RepairStartup();
            Assert(!Install.StartsWithWindows(), "startup switched off in Windows is shown and respected");
            Install.Startup(true);
            Assert(Install.StartsWithWindows() && approved.GetValue("LookHere") == null, "turning startup on also turns it on in Windows");
            run.SetValue("LookHere", "\"" + Path.Combine(temp, "moved", "LookHere.exe") + "\" --startup");
            Assert(!Install.StartsWithWindows(), "a moved program does not start");
            Install.RepairStartup();
            Assert(Install.StartsWithWindows() && Entry() == own, "startup entry follows a moved program");
            run.SetValue("LookHere", "\"" + file + "\" --startup");
            Install.RepairStartup();
            Assert(Entry().Contains(file), "a second copy leaves the entry alone");
            Install.Startup(false);
            Assert(!Install.StartsWithWindows() && Entry() == "", "startup off");
        }
        finally { Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(Install.StartupKey, false); }
        Install.Uninstall();
        Assert(File.ReadAllText(file) == "fixture" && !File.Exists(Install.Overlay) && !File.Exists(Install.Patcher)
            && File.ReadAllText(Install.Config) == originalSettings, "legacy cleanup preserves unrelated Discord");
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
        var discord = new FakeDiscord();
        auth.SaveToken(token);
        auth = new DiscordAuth(tokenFile, discord);
        using (File.Open(tokenFile, FileMode.Open, FileAccess.Read, FileShare.None)) Assert(!auth.SignedIn, "sign-in file is busy");
        Assert(auth.LoadToken() == token, "a busy sign-in file is read again later");
        string? Renew()
        {
            try { return auth.RefreshAsync(token.ClientId, default).GetAwaiter().GetResult(); }
            catch (RelayException ex) when (ex.Status == 503) { return "later"; }
        }
        HttpResponseMessage Reply(HttpStatusCode status, string body = "") => new(status) { Content = new StringContent(body) };
        string renewed = new('n', 40), answer = JsonSerializer.Serialize(new { access_token = renewed, refresh_token = new string('m', 40), expires_in = 3600 });
        foreach (var hiccup in new Func<HttpResponseMessage>[] { () => throw new HttpRequestException("offline"), () => Reply(HttpStatusCode.Forbidden),
            () => Reply(HttpStatusCode.BadGateway), () => Reply(HttpStatusCode.TooManyRequests), () => Reply(HttpStatusCode.OK, "<html>"), () => Reply(HttpStatusCode.OK, "{}") })
        {
            discord.Answer = hiccup;
            if (Renew() != "later" || auth.LoadToken() != token || !File.Exists(tokenFile)) throw new Exception("A hiccup at Discord ended the sign-in");
        }
        Assert(true, "hiccups at Discord never end the sign-in");
        discord.Answer = () => Reply(HttpStatusCode.OK, answer);
        using (File.Open(tokenFile, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert(Renew() == renewed && auth.LoadToken()?.AccessToken == renewed, "a renewed sign-in works even if it cannot be stored");
        Assert(Renew() == renewed && new DiscordAuth(tokenFile).LoadToken()?.AccessToken == renewed, "a renewed sign-in is stored");
        discord.Answer = () => Reply(HttpStatusCode.BadRequest, "{\"error\":\"invalid_grant\"}");
        Assert(Renew() == null && !auth.SignedIn && !File.Exists(tokenFile), "a refusal from Discord ends the sign-in");
        var damaged = Path.Combine(temp, "settings.json");
        File.WriteAllText(damaged, "{\"autoLobby\": tr");
        Assert(Install.LoadOrReset(damaged).Count == 0 && File.Exists(damaged + ".damaged") && !File.Exists(damaged)
            && Install.LoadOrReset(damaged).Count == 0, "damaged settings are set aside");
        File.WriteAllText(damaged, "{\"autoLobby\":false}");
        Assert(Install.LoadOrReset(damaged)["autoLobby"]!.GetValue<bool>() == false, "intact settings load");
        var lobbyInfo = RelayApi.ParseLobby(JsonNode.Parse("""{"guildId":"g1","guildName":"Guild","channelId":"c1","channelName":"Voice","members":[{"id":"u1","name":"Ana","streaming":true},{"id":"u2","name":"Ben","streaming":false}],"streams":[{"userId":"u1","name":"Ana"}]}"""));
        Assert(lobbyInfo != null && Standalone.LobbyLabel(lobbyInfo) == "Guild / Voice" && Standalone.IsStreaming(lobbyInfo, "u1") && !Standalone.IsStreaming(lobbyInfo, "u2")
            && Standalone.PickStream(lobbyInfo, "u2", "u1")?.UserId == "u1" && Standalone.PickStream(lobbyInfo, "u1", null) == null
            && RelayApi.ParseLobby(JsonNode.Parse("""{"guildId":"g1","channelId":""}""")) == null, "Discord lobby parsing and stream choice");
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
        Area[] monitors = [new(0, 0, 2560, 1440), new(2560, 0, 1920, 1080)];
        var between = big.Bounds with { X = 2000 };
        Assert(Standalone.OnMonitor(big.Bounds, 0, monitors) && Standalone.OnMonitor(between, 0, monitors)
            && Standalone.OnMonitor(big.Bounds, 2, monitors) && !Standalone.OnMonitor(big.Bounds, 1, monitors)
            && !Standalone.OnMonitor(between, 1, monitors) && !Standalone.OnMonitor(between, 2, monitors)
            && Standalone.OnMonitor(big.Bounds, 3, monitors), "automatic follows Discord on any monitor, a chosen one only there");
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
            && viewerPayload.Viewer.HotkeyVk == 0xA0 && viewerPayload.Drawing, "viewer-only overlay payload");
        var bothPayload = StartupPayload.Parse(JsonSerializer.Serialize(new
        {
            wsUrl = Relay.WebSocketUrl, sessionId = "session12345", overlayToken = new string('o', 30), monitor = 1, region = new { x = 0, y = 0, width = 2560, height = 1440 },
            viewer = new { sessionId = "session67890", viewerToken = new string('w', 30), area = new { x = 0, y = 0, width = 1280, height = 720 } },
            scale = 1.25, dot = true, showNames = false
        }));
        Assert(bothPayload.HasHost && bothPayload.Viewer != null && bothPayload.Region == new Rectangle(0, 0, 2560, 1440)
            && bothPayload.Viewer.Area == new Rectangle(0, 0, 1280, 720) && bothPayload.Viewer.WsUrl == Relay.WebSocketUrl
            && bothPayload.Scale == 1.25f && bothPayload.Dot && !bothPayload.ShowNames, "host and viewer overlay payload together");
        var layered = StartupPayload.Parse(JsonSerializer.Serialize(new
        {
            wsUrl = Relay.WebSocketUrl, layer = 3, sessionId = "session12345", overlayToken = new string('o', 30),
            viewer = new { layer = 4, paused = true, sessionId = "session67890", viewerToken = new string('w', 30), area = new { x = 0, y = 0, width = 1280, height = 720 } }
        }));
        Assert(layered.Layer == 3 && layered.Viewer is { Layer: 4, Paused: true } && bothPayload.Layer == 0
            && bothPayload.Viewer is { Layer: 0, Paused: false }, "overlay layers and pausing reach the payload");
        Assert(RelayConnection.IsClosing("""{"t":"closed","code":4001,"reason":"replaced"}""", out int closeCode, out string closeReason)
            && closeCode == 4001 && closeReason == "replaced"
            && RelayConnection.IsClosing("""{"t":"end","reason":"voice_ended"}""", out closeCode, out closeReason)
            && closeCode == 4004 && closeReason == "voice_ended", "the relay's goodbye is understood");
        Assert(!RelayConnection.IsClosing("""{"t":"join","viewer":{"id":"a","name":"closed"}}""", out _, out _)
            && !RelayConnection.IsClosing("""{"t":{"end":1},"closed":"end"}""", out _, out _)
            && !RelayConnection.IsClosing("[\"end\"]", out _, out _) && !RelayConnection.IsClosing("{\"closed\"", out _, out _),
            "a friend's name or a broken message is not a goodbye");
        bool missingAreaRejected = false;
        try { StartupPayload.Parse("""{"wsUrl":"wss://lookhere-relay.onrender.com/ws","viewer":{"sessionId":"session12345","viewerToken":"vvvvvvvvvvvvvvvvvvvvvvvvvvvvvv"}}"""); }
        catch (FormatException) { missingAreaRejected = true; }
        Assert(missingAreaRejected, "viewer overlay payload requires a watch area");
        var noDrawPayload = StartupPayload.Parse(JsonSerializer.Serialize(new
        {
            wsUrl = Relay.WebSocketUrl, monitor = 1, drawing = false,
            viewer = new { sessionId = "session12345", viewerToken = new string('v', 30), wsUrl = Relay.WebSocketUrl, area = new { x = 0, y = 0, width = 1280, height = 720 }, hotkeyVk = 0xA0, requireDiscordFocus = true }
        }));
        Assert(!noDrawPayload.Drawing && bothPayload.Drawing, "drawing setting reaches the overlay payload");
        Assert(Standalone.DisplayHotkey(null) == "Left Shift" && Standalone.DisplayHotkey("ShiftLeft") == "Left Shift"
            && Standalone.DisplayHotkey("ShiftRight") == "Right Shift" && Standalone.DisplayHotkey("KeyP") == "P"
            && Standalone.DisplayHotkey("Digit7") == "7" && Standalone.DisplayHotkey("Backquote") == "`", "hotkey display names");
        Assert(Standalone.InstructionText("ShiftLeft", true) == "Hold Left Shift To Point · Middle Click To Ping Or Hold To Draw"
            && Standalone.InstructionText("ShiftLeft", false) == "Hold Left Shift To Point · Middle Click To Ping"
            && Standalone.InstructionText("KeyP", true) == "Hold P To Point · Middle Click To Ping Or Hold To Draw"
            && Standalone.InstructionText(null, false) == "Hold Left Shift To Point · Middle Click To Ping", "drawing instruction text reflects the hotkey and setting");
        Assert(UpdateCard.For(false, false, null) == new UpdateCardContent("Check For Updates", null, true, false)
            && UpdateCard.For(true, false, null) == new UpdateCardContent("Checking For Updates...", null, false, false)
            && UpdateCard.For(true, true, "0.6.11") == new UpdateCardContent("Checking For Updates...", null, false, false)
            && UpdateCard.For(false, true, "0.6.11") == new UpdateCardContent("Update Now", "v0.6.11", false, true)
            && UpdateCard.For(false, true, null) == new UpdateCardContent("Check For Updates", null, true, false)
            && UpdateCard.For(false, false, "0.6.11") == new UpdateCardContent("Check For Updates", null, true, false), "update card states");
        var trails = new DrawingState();
        var trailColor = Color.FromArgb(0x25, 0xD9, 0xBE);
        trails.Add("a:1", "a", trailColor, 0.25, 0.5, 1000);
        trails.Add("a:1", "a", trailColor, 0.25, 0.5, 1010);
        trails.Add("a:1", "a", trailColor, 0.75, 0.5, 1032);
        Assert(trails.Any && trails.PointCount == 2 && trails.Prune(4031) && trails.PointCount == 1
            && !trails.Prune(4032) && !trails.Any && trails.PointCount == 0, "drawing state fades and prunes expired points after three seconds");
        trails.Add("a:2", "a", trailColor, 0.1, 0.1, 5000);
        trails.Add("b:1", "b", Color.White, 0.2, 0.2, 5000);
        trails.RemoveOwner("a");
        Assert(trails.Any && trails.PointCount == 1, "drawing cleanup removes one viewer");
        trails.Clear();
        Assert(!trails.Any && trails.PointCount == 0, "drawing cleanup clears all strokes");
        for (int i = 0; i < 4000; i++) trails.Add("c:1", "c", trailColor, i / 5000.0, 0.5, 6000 + i);
        Assert(trails.PointCount == 208, "drawing stroke point count is bounded");
        for (int i = 0; i < 300; i++) trails.Add("s" + i, "d", trailColor, i / 1000.0, 0.25, 7000 + i);
        Assert(trails.PointCount <= 2048, "drawing memory is bounded across many strokes");
        Assert(Standalone.VirtualKey("VK:5") == 5 && Standalone.DisplayHotkey("VK:5") == "Mouse 4", "recorded side button");
        var custom = new DrawPress();
        Assert(!custom.Bindings(true,false,false,false,true,true,false,0).Active, "point required by default");
        custom.Bindings(true,false,true,false,true,false,false,10);
        Assert(custom.Bindings(true,false,true,false,true,true,false,20).Ping &&
            !custom.Bindings(true,false,true,false,true,true,false,30).Ping, "independent ping once per press");
        Assert(custom.Bindings(true,false,true,false,true,false,true,40).Gesture == DrawPressResult.StartStroke, "dedicated draw starts immediately");
        Assert(!custom.Bindings(false,false,true,false,true,false,true,50).Active && !custom.Holding, "focus loss cancels stroke");
        custom.Bindings(true,false,true,true,true,false,false,60);
        custom.Bindings(true,false,true,true,true,true,true,70);
        Assert(custom.Bindings(true,false,true,true,true,false,false,100).Ping &&
            !custom.Bindings(true,false,true,true,true,false,false,110).Active, "shared independent tap pings then hides");
        var stamp = DateTime.UtcNow;
        Assert(StandaloneManager.NeedsOverlayRecovery(false, stamp, stamp)
            && !StandaloneManager.NeedsOverlayRecovery(true, stamp, stamp)
            && !StandaloneManager.NeedsOverlayRecovery(false, DateTime.MaxValue, stamp)
            && !StandaloneManager.NeedsOverlayRecovery(false, stamp.AddSeconds(1), stamp), "restart only stale host overlays");
        Assert(Rainbow.Is(ColorTranslator.FromHtml(CursorColors.Palette["Rainbow"])) &&
            Rainbow.At(0) == Rainbow.At(5000) && Rainbow.At(1000) != Rainbow.At(0)
            && Rainbow.Resolve(Color.Red) == Color.Red, "rainbow cycle and solid colors");
        var press = new DrawPress();
        Assert(press.Update(true, true, false, true, 1000) == DrawPressResult.None, "drawing press waits for hold or release");
        Assert(press.Update(true, false, true, true, 1100) == DrawPressResult.Ping && !press.Holding, "short middle-click release pings instead of drawing");
        Assert(press.Update(true, true, false, true, 2000) == DrawPressResult.None, "second press starts a pending hold");
        Assert(press.Update(true, true, true, true, 2150) == DrawPressResult.None && !press.Holding, "a hold shorter than the threshold does not draw yet");
        Assert(press.Update(true, true, true, true, 2180) == DrawPressResult.StartStroke && press.Holding, "holding past the threshold starts a stroke");
        Assert(press.Update(true, true, true, true, 2250) == DrawPressResult.None && press.Holding, "a held button keeps drawing without duplicate strokes");
        Assert(press.Update(true, false, true, true, 2300) == DrawPressResult.StopStroke && !press.Holding, "releasing stops the stroke without a ping");
        Assert(press.Update(false, true, true, true, 3000) == DrawPressResult.Ping && !press.Holding, "disabled drawing pings immediately on press");
        Assert(press.Update(false, true, true, true, 3500) == DrawPressResult.None && !press.Holding, "disabled drawing never starts strokes");
        Assert(press.Update(false, false, true, true, 3600) == DrawPressResult.None, "disabled drawing release does nothing");
        Assert(press.Update(true, true, true, true, 4000) == DrawPressResult.None, "hold pending before hotkey loss");
        Assert(press.Update(true, true, true, true, 4200) == DrawPressResult.StartStroke, "hold starts a stroke before hotkey loss");
        Assert(press.Update(true, true, true, false, 4250) == DrawPressResult.StopStroke && !press.Holding, "losing the hotkey stops drawing");
        using (var testLayer = new LayerBitmap(240, 120))
        {
            var bitmap = testLayer.Image;
            testLayer.Pixels.Clear();
            var dot = new List<TrailPoint> { new TrailPoint { X = 0.5, Y = 0.5, AtMs = 1000 } };
            Glyphs.DrawTrail(testLayer, dot, trailColor, 1000, 1f, 240, 120);
            Assert(bitmap.GetPixel(120, 60).A == 0, "a single drawing point leaves no dot");
            var line = new List<TrailPoint>();
            foreach (double x in new[] { 0.1, 0.3, 0.5, 0.7, 0.9 }) line.Add(new TrailPoint { X = x, Y = 0.5, AtMs = 1000 });
            Glyphs.DrawTrail(testLayer, line, trailColor, 1000, 1f, 240, 120);
            int mid = bitmap.GetPixel(48, 60).A, joint = bitmap.GetPixel(72, 60).A, center = bitmap.GetPixel(120, 60).A;
            int joint2 = bitmap.GetPixel(168, 60).A, off = bitmap.GetPixel(120, 40).A;
            Assert(mid >= 230 && center >= 230 && Math.Abs(mid - joint) <= 8 && Math.Abs(center - joint2) <= 8 && off <= 4,
                "drawing joins form one smooth line without darker dots");
            testLayer.Pixels.Clear();
            var circle = new List<TrailPoint>();
            for (int i = 0; i < 6; i++)
            {
                double angle = i * Math.PI / 3;
                circle.Add(new TrailPoint { X = 0.5 + (40.0 / 240.0) * Math.Cos(angle), Y = 0.5 + (40.0 / 120.0) * Math.Sin(angle), AtMs = 1000 });
            }
            Glyphs.DrawTrail(testLayer, circle, trailColor, 1000, 1f, 240, 120);
            Assert(bitmap.GetPixel(120, 20).A >= 180, "sparse points draw a curved arc instead of straight chords");
            testLayer.Pixels.Clear();
            var fade = new List<TrailPoint>
            {
                new TrailPoint { X = 0.25, Y = 0.5, AtMs = 1000 },
                new TrailPoint { X = 0.75, Y = 0.5, AtMs = 3200 }
            };
            Glyphs.DrawTrail(testLayer, fade, trailColor, 3200, 1f, 240, 120);
            int olderAlpha = bitmap.GetPixel(60, 60).A, newerAlpha = bitmap.GetPixel(180, 60).A;
            Assert(newerAlpha >= 180 && olderAlpha > 10 && olderAlpha < newerAlpha / 2, "older parts of a stroke fade before newer parts");
        }
        // Inspect the same premultiplied bitmap used by UpdateLayeredWindow.
        foreach (int width in new[] { 1920, 2560 })
        {
            int height = width * 9 / 16;
            using var layer = new LayerBitmap(width, height);
            using var g = Graphics.FromImage(layer.Image);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            var zig = new List<TrailPoint>();
            for (int i = 0; i <= 40; i++)
                zig.Add(new TrailPoint { X = .1 + .02 * i, Y = .16 + .68 * Math.Abs(i % 8 / 4d - 1),
                    AtMs = 32 * i, Tint = Rainbow.At(32 * i) });
            int gaps = 0, checkedPixels = 0;
            foreach (int age in new[] { 0, 130, 530, 1030 })
            {
                g.Clear(Color.Transparent);
                Glyphs.DrawTrail(layer, zig, Color.Blue, 1280 + age, height / 1080f, width, height);
                g.Flush();
                for (int i = 1; i < zig.Count; i++)
                {
                    var a = zig[i - 1]; var b = zig[i];
                    for (int j = 0; j <= height / 4; j++)
                    {
                        double t = 4d * j / height;
                        int x = (int)Math.Round(width * (a.X + (b.X - a.X) * t));
                        int y = (int)Math.Round(height * (a.Y + (b.Y - a.Y) * t));
                        if (layer.Image.GetPixel(x, y).A < 20) gaps++;
                        checkedPixels++;
                    }
                }
            }
            Assert(gaps == 0, $"rainbow zigzag at {height}p has {gaps} gaps in {checkedPixels} samples");
        }
        using (var layer = new LayerBitmap(960, 540))
        using (var g = Graphics.FromImage(layer.Image))
        {
            const int w = 960, h = 540;
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            var wave = new List<TrailPoint>();
            for (int i = 0; i < 80; i++)
            {
                double a = Math.PI * i / 179;
                wave.Add(new TrailPoint { X = .5 + .4 * Math.Sin(18 * a), Y = .5 + .34 * Math.Sin(46 * a),
                    AtMs = 32 * i, Tint = Rainbow.At(32 * i) });
            }
            Glyphs.DrawTrail(layer, wave, Color.Blue, 2550, 1f, w, h);
            g.Flush();
            // Flood fill nontransparent pixels from the beginning through every turn.
            var seen = new bool[w * h];
            var queue = new Queue<int>();
            int Pixel(TrailPoint p) => (int)Math.Round(p.Y * h) * w + (int)Math.Round(p.X * w);
            queue.Enqueue(Pixel(wave[0]));
            while (queue.TryDequeue(out int pixel))
            {
                if ((uint)pixel >= seen.Length || seen[pixel] || layer.Image.GetPixel(pixel % w, pixel / w).A < 10) continue;
                seen[pixel] = true;
                queue.Enqueue(pixel - 1); queue.Enqueue(pixel + 1);
                queue.Enqueue(pixel - w); queue.Enqueue(pixel + w);
            }
            Assert(wave.All(p => seen[Pixel(p)]), "fast rainbow squiggle connects every sample");
        }
        using (var layer = new LayerBitmap(320, 160))
        {
            var stroke = new List<TrailPoint>();
            for (int i = 0; i <= 12; i++)
                stroke.Add(new TrailPoint { X = (30 + i * 20) / 320d, Y = .5, AtMs = 32 * i, Tint = Rainbow.At(i * 32) });
            int maxError = 0;
            foreach (long now in new long[] { 400, 1450, 2500 })
            {
                layer.Pixels.Clear();
                Glyphs.DrawTrail(layer, stroke, Color.Blue, now, 1, 320, 160);
                for (int x = 31; x < 269; x++)
                {
                    int expected = (int)(240 * (1 - (now - (x + .5 - 30) * 1.6) / 3000));
                    int alpha = (int)(layer.Pixels[80 * 320 + x] >> 24);
                    maxError = Math.Max(maxError, Math.Abs(alpha - expected));
                }
            }
            Assert(maxError <= 2, "no bright dots at rainbow joins through three fade ages");
            stroke.Clear();
            stroke.Add(new TrailPoint { X = .1, Y = .5, AtMs = 0 });
            stroke.Add(new TrailPoint { X = .3, Y = .5, AtMs = 32 });
            layer.Pixels.Clear();
            Glyphs.DrawTrail(layer, stroke, Color.Blue, 64, 1, 320, 160);
            var before = layer.Pixels.ToArray();
            stroke.Add(new TrailPoint { X = .41, Y = .18, AtMs = 64 });
            layer.Pixels.Clear();
            Glyphs.DrawTrail(layer, stroke, Color.Blue, 64, 1, 320, 160);
            bool stable = true;
            for (int y = 0; y < 160; y++)
                stable &= layer.Pixels.Slice(y * 320, 89).SequenceEqual(before.AsSpan(y * 320, 89));
            Assert(stable, "stroke startup stays fixed when the first turn arrives");
        }
        var screenSize = new Size(1920, 1080);
        var drawTile = LayerBitmap.Fit(Rectangle.Empty, new Rectangle(460, 300, 60, 64), screenSize, true);
        Assert(drawTile == LayerBitmap.Fit(drawTile, new Rectangle(450, 295, 90, 80), screenSize, true), "overlay stays anchored through small stroke movements");
        Directory.Delete(temp, true);
    }
}
