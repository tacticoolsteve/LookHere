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
        Assert(File.Exists(Install.Patcher) && Install.VersionOf("overlay") == "0.2.2", "repair");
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
        Directory.Delete(temp, true);
    }
}
