using System.Globalization;
using System.Text.Json;

namespace LookHereOverlay;

internal sealed class StartupPayload
{
    public string WsUrl { get; init; } = "";
    /// <summary>The launcher's number for this session. The same number again means: keep the connection, only update.</summary>
    public int Layer { get; init; }
    public string SessionId { get; init; } = "";
    public string OverlayToken { get; init; } = "";
    public int Monitor { get; init; } = 1;
    public int? Pid { get; init; }
    public string WindowTitle { get; init; } = "";

    public long Hwnd { get; init; }
    public Rectangle? Region { get; init; }
    public bool ShowNames { get; init; } = true;
    public float Scale { get; init; } = 1;
    public bool Dot { get; init; }
    public bool Drawing { get; init; } = true;

    /// <summary>Optional standalone viewer layer. Plugin payloads never include it.</summary>
    public ViewerLayer? Viewer { get; init; }

    /// <summary>True when this overlay draws remote pointers for a hosted session (the plugin mode).</summary>
    public bool HasHost => SessionId.Length > 0 && OverlayToken.Length > 0;

    public static StartupPayload Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("Startup payload must be a JSON object.");

        var wsUrl = GetString(root, "wsUrl");
        var sessionId = GetString(root, "sessionId");
        var token = GetString(root, "overlayToken");
        if (string.IsNullOrEmpty(wsUrl))
            throw new FormatException("Startup payload is missing required fields.");

        if (!Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            throw new FormatException("wsUrl must be a ws:// or wss:// URL.");

#if !DEBUG
        if (wsUrl != Relay.WebSocketUrl) throw new FormatException("Unexpected relay.");
#endif
        bool hasHost = sessionId.Length > 0 || token.Length > 0;
        if (hasHost && (sessionId.Length is < 8 or > 128 || token.Length is < 20 or > 128))
            throw new FormatException("Invalid session or token length.");

        ViewerLayer? viewer = null;
        if (root.TryGetProperty("viewer", out var viewerEl) && viewerEl.ValueKind == JsonValueKind.Object)
            viewer = ParseViewer(viewerEl, uri.ToString());
        if (!hasHost && viewer == null)
            throw new FormatException("Startup payload is missing required fields.");

        int monitor = 1;
        if (root.TryGetProperty("monitor", out var monitorEl) && monitorEl.TryGetInt32(out var parsedMonitor))
            monitor = Math.Clamp(parsedMonitor, 1, 16);

        int? pid = null;
        if (root.TryGetProperty("pid", out var pidEl) && pidEl.ValueKind == JsonValueKind.Number && pidEl.TryGetInt32(out var parsedPid) && parsedPid > 0)
            pid = parsedPid;

        string title = "";
        if (root.TryGetProperty("windowTitle", out var titleEl) && titleEl.ValueKind == JsonValueKind.String)
            title = titleEl.GetString() ?? "";

        Rectangle? region = null;
        if (root.TryGetProperty("region", out var area) && area.ValueKind == JsonValueKind.Object)
            region = CaptureArea.Valid(new Rectangle(area.GetProperty("x").GetInt32(), area.GetProperty("y").GetInt32(),
                area.GetProperty("width").GetInt32(), area.GetProperty("height").GetInt32()))
                ?? throw new FormatException("Invalid capture area.");

        return new StartupPayload
        {
            WsUrl = uri.ToString(),
            Layer = GetInt(root, "layer"),
            SessionId = sessionId,
            OverlayToken = token,
            Monitor = monitor,
            Hwnd = root.TryGetProperty("hwnd", out var hwnd) && hwnd.TryGetInt64(out long h) ? h : 0,
            Region = region,
            ShowNames = !root.TryGetProperty("showNames", out var names) || names.GetBoolean(),
            Scale = root.TryGetProperty("scale", out var scale) ? Math.Clamp(scale.GetSingle(), 0.6f, 2f) : 1f,
            Dot = root.TryGetProperty("dot", out var dot) && dot.GetBoolean(),
            Drawing = !root.TryGetProperty("drawing", out var drawingEl) || drawingEl.ValueKind != JsonValueKind.False,
            Pid = pid,
            WindowTitle = title,
            Viewer = viewer
        };
    }

    private static ViewerLayer ParseViewer(JsonElement el, string defaultWsUrl)
    {
        var sessionId = GetString(el, "sessionId");
        var token = GetString(el, "viewerToken");
        if (sessionId.Length is < 8 or > 128 || token.Length is < 20 or > 128)
            throw new FormatException("Invalid viewer session or token length.");
        var wsUrl = GetString(el, "wsUrl");
        if (string.IsNullOrEmpty(wsUrl)) wsUrl = defaultWsUrl;
        if (!Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            throw new FormatException("wsUrl must be a ws:// or wss:// URL.");
#if !DEBUG
        if (wsUrl != Relay.WebSocketUrl) throw new FormatException("Unexpected relay.");
#endif
        if (!el.TryGetProperty("area", out var areaEl) || areaEl.ValueKind != JsonValueKind.Object
            || !areaEl.TryGetProperty("x", out var xEl) || !xEl.TryGetInt32(out int x)
            || !areaEl.TryGetProperty("y", out var yEl) || !yEl.TryGetInt32(out int y)
            || !areaEl.TryGetProperty("width", out var wEl) || !wEl.TryGetInt32(out int width)
            || !areaEl.TryGetProperty("height", out var hEl) || !hEl.TryGetInt32(out int height))
            throw new FormatException("Viewer payload is missing the watch area.");
        var area = CaptureArea.Valid(new Rectangle(x, y, width, height)) ?? throw new FormatException("Invalid watch area.");
        double? aspect = null;
        if (el.TryGetProperty("aspect", out var aspectEl) && aspectEl.ValueKind == JsonValueKind.Number
            && aspectEl.TryGetDouble(out double parsedAspect) && parsedAspect >= 0.05 && parsedAspect <= 20)
            aspect = parsedAspect;
        int hotkey = 0xA0;
        if (el.TryGetProperty("hotkeyVk", out var keyEl) && keyEl.TryGetInt32(out int vk) && vk > 0 && vk < 255)
            hotkey = vk;
        bool requireFocus = !el.TryGetProperty("requireDiscordFocus", out var focusEl) || focusEl.ValueKind != JsonValueKind.False;
        return new ViewerLayer
        {
            Layer = GetInt(el, "layer"),
            Paused = el.TryGetProperty("paused", out var paused) && paused.ValueKind == JsonValueKind.True,
            SessionId = sessionId,
            ViewerToken = token,
            WsUrl = uri.ToString(),
            Area = area,
            Aspect = aspect,
            HotkeyVk = hotkey,
            PingVk = el.TryGetProperty("pingVk", out var p) && p.TryGetInt32(out int ping) && ping is > 0 and < 255 ? ping : 4,
            DrawVk = el.TryGetProperty("drawVk", out var d) && d.TryGetInt32(out int draw) && draw is > 0 and < 255 ? draw : 4,
            IndependentActions = el.TryGetProperty("independentActions", out var independent) && independent.ValueKind == JsonValueKind.True,
            CursorColor = el.TryGetProperty("cursorColor", out var color) && color.ValueKind == JsonValueKind.String ? color.GetString() : null,
            FocusWindow = el.TryGetProperty("focusWindow", out var handle) && handle.ValueKind == JsonValueKind.Number ? handle.GetInt64() : 0,
            RequireDiscordFocus = requireFocus
        };
    }

    private static int GetInt(JsonElement root, string name) =>
        root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int value) ? value : 0;

    private static string GetString(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? "";
        return "";
    }
}

/// <summary>Standalone viewer layer: draws other viewers' pointers over a watched stream area and sends local pointing.</summary>
internal sealed class ViewerLayer
{
    public int Layer { get; init; }
    /// <summary>The video is not on screen right now. Stay connected, but show and send nothing.</summary>
    public bool Paused { get; init; }
    public required string SessionId { get; init; }
    public required string ViewerToken { get; init; }
    public required string WsUrl { get; init; }
    public Rectangle Area { get; init; }
    public double? Aspect { get; init; }
    public string? CursorColor { get; init; }
    public int PingVk { get; init; } = 4;
    public int DrawVk { get; init; } = 4;
    public bool IndependentActions { get; init; }
    public int HotkeyVk { get; init; } = 0xA0;
    public long FocusWindow { get; init; }
    public bool RequireDiscordFocus { get; init; } = true;
}

/// <summary>One status line per event for the launcher, "&lt;layer&gt; &lt;status&gt;". Without a layer number, just the status.</summary>
internal static class StatusPipe
{
    public static void Write(int layer, string status)
    {
        try { Console.Out.WriteLine(layer == 0 ? status : layer + " " + status); }
        catch (IOException) { /* Parent closed the pipe. */ }
    }
}

internal sealed class ViewerInfo
{
    public required string Id { get; init; }
    public string Name { get; set; } = "Viewer";
    public System.Drawing.Color Color { get; set; } = ColorUtil.Blurple;
}

internal sealed class PointerState
{
    public double X;
    public double Y;
    public double TargetX;
    public double TargetY;
    public bool ViewerLayer;
}

internal sealed class PingState
{
    public double X;
    public double Y;
    public System.Drawing.Color Color;
    public long StartMs;
    public bool ViewerLayer;
}

internal static class ColorUtil
{
    public static readonly System.Drawing.Color Blurple = System.Drawing.Color.FromArgb(0x58, 0x65, 0xF2);

    public static System.Drawing.Color ParseHex(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return Blurple;
        var hex = value.Trim();
        if (hex.StartsWith('#')) hex = hex[1..];
        if (hex.Length != 6 || !int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            return Blurple;
        return System.Drawing.Color.FromArgb((rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    public static System.Drawing.Color ContrastText(System.Drawing.Color background)
    {
        double luminance = 0.2126 * background.R + 0.7152 * background.G + 0.0722 * background.B;
        return luminance > 150 ? System.Drawing.Color.FromArgb(20, 20, 24) : System.Drawing.Color.White;
    }
}
