using System.Runtime.InteropServices;
using System.Windows.Automation;

namespace LookHere;

internal static class DiscordTiles
{
    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint pid);

    const string TilePrefix = "Call tile, ", StreamPrefix = "Call tile, stream, ";
    static readonly CacheRequest NameAndPlace = Request();

    static CacheRequest Request()
    {
        var cache = new CacheRequest { TreeScope = TreeScope.Element, AutomationElementMode = AutomationElementMode.None };
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        return cache;
    }

    static Area Place(System.Windows.Rect rect) => rect.IsEmpty ? default :
        new((int)Math.Round(rect.X), (int)Math.Round(rect.Y), (int)Math.Round(rect.Width), (int)Math.Round(rect.Height));

    /// <summary>
    /// Finds the enlarged stream in a Discord window. Queries accessible call buttons only. No images, chat
    /// contents or Discord hooks. Walking the whole window is heavy work for Discord, so while the video stays
    /// put this only asks its own button where it is, and walks again every two seconds or when that changes.
    /// </summary>
    internal sealed class Reader
    {
        FocusedTile? tile;
        AutomationElement? button;
        long nextWalk;
        int misses;

        /// <summary>Why the last reading found no video.</summary>
        public string Why { get; private set; } = "";

        public FocusedTile? Read(nint hwnd)
        {
            long now = Environment.TickCount64;
            if (tile?.Hwnd == hwnd ? now < nextWalk && StillThere() : tile == null && now < nextWalk) return tile;
            tile = null;
            nextWalk = 0;
            tile = Walk(hwnd);
            // Look again quickly after losing the video, and less often when there is no call on screen.
            misses = tile == null ? misses + 1 : 0;
            nextWalk = now + (tile != null ? 2000 : misses > 15 ? 600 : 0);
            return tile;
        }

        bool StillThere()
        {
            try
            {
                if (button?.GetUpdatedCache(NameAndPlace).Cached is not { } current) return false;
                return Place(current.BoundingRectangle) == tile!.Bounds && current.Name.EndsWith(tile.Name, StringComparison.Ordinal);
            }
            catch (ElementNotAvailableException) { return false; }
        }

        FocusedTile? Walk(nint hwnd)
        {
            var root = AutomationElement.FromHandle(hwnd);
            var tiles = new List<FocusedTile>();
            var names = new Dictionary<FocusedTile, string>();
            using (NameAndPlace.Activate())
            {
                foreach (AutomationElement found in root.FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                {
                    var info = found.Cached;
                    if (!info.Name.StartsWith(TilePrefix, StringComparison.OrdinalIgnoreCase)) continue;
                    var rect = info.BoundingRectangle;
                    if (rect.IsEmpty || rect.Width < 80 || rect.Height < 45) continue;
                    var one = new FocusedTile(hwnd, info.Name.StartsWith(StreamPrefix, StringComparison.OrdinalIgnoreCase)
                        ? info.Name[StreamPrefix.Length..].Trim() : "", Place(rect));
                    tiles.Add(one);
                    names[one] = info.Name;
                }
            }
            var largest = FocusedTile.Largest(tiles);
            if (largest == null)
            {
                button = null;
                Why = tiles.Count == 0 ? "no call on screen" : "no enlarged stream among " + tiles.Count + " tiles";
                return null;
            }
            Why = "";
            // The walk returns copies. Get a live handle once per video for the quick checks.
            tile = largest;
            if (!StillThere())
                button = root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.NameProperty, names[largest]));
            return largest;
        }
    }

    public static async Task Follow(StandaloneManager manager, CancellationToken ct)
    {
        var reader = new Reader();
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
                        var tile = reader.Read(hwnd);
                        if (hwnd == GetForegroundWindow()) manager.SetFocus(tile, reader.Why);
                    }
                }
                else if (!active) manager.SetFocus(null);
            }
            catch (Exception ex) { manager.SetFocus(null, "Windows could not read Discord: " + ex.GetType().Name); }
            await Task.Delay(active ? 200 : 500, ct);
        }
    }
}
