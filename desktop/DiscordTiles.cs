using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace LookHere;

internal static class DiscordTiles
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    // Query accessible call buttons only. No images, chat contents or Discord hooks.
    internal static FocusedTile? Read(nint hwnd)
    {
        var root = AutomationElement.FromHandle(hwnd);
        var cache = new CacheRequest();
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.TreeScope = TreeScope.Element;
        cache.AutomationElementMode = AutomationElementMode.None;
        var tiles = new List<FocusedTile>();
        using (cache.Activate())
        {
            var controls = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (AutomationElement button in controls)
            {
                var info = button.Cached;
                if (!info.Name.StartsWith("Call tile, ", StringComparison.OrdinalIgnoreCase)) continue;
                var rect = info.BoundingRectangle;
                if (rect.IsEmpty || rect.Width < 80 || rect.Height < 45) continue;
                const string prefix = "Call tile, stream, ";
                string name = info.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    ? info.Name[prefix.Length..].Trim() : "";
                tiles.Add(new FocusedTile(hwnd, name, new Area((int)Math.Round(rect.X), (int)Math.Round(rect.Y),
                    (int)Math.Round(rect.Width), (int)Math.Round(rect.Height))));
            }
        }
        return FocusedTile.Largest(tiles);
    }

    public static async Task Follow(StandaloneManager manager, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var s = manager.Snapshot;
            bool active = (s.WatchMode == "monitor" && s.ViewerActive) || s.WatchMode == "focus" && (s.ViewerMode == "manual" ||
                (s.AutoLobby && !s.PluginActive && s.OtherStreams.Count > 0));
            try
            {
                var hwnd = GetForegroundWindow();
                if (active && hwnd != 0 && GetWindowThreadProcessId(hwnd, out var pid) != 0)
                {
                    using var process = Process.GetProcessById((int)pid);
                    if (process.ProcessName is "Discord" or "DiscordPTB" or "DiscordCanary")
                    {
                        var tile = Read(hwnd);
                        if (hwnd == GetForegroundWindow()) manager.SetFocus(tile);
                    }
                }
                else if (!active) manager.SetFocus(null);
            }
            catch (Exception) { manager.SetFocus(null); }
            await Task.Delay(active ? 300 : 1000, ct);
        }
    }
}
