using System.Globalization;
using System.Text.Json;

namespace LookHereOverlay;

internal sealed class StartupPayload
{
    public required string WsUrl { get; init; }
    public required string SessionId { get; init; }
    public required string OverlayToken { get; init; }
    public int Monitor { get; init; } = 1;
    public int? Pid { get; init; }
    public string WindowTitle { get; init; } = "";

    public long Hwnd { get; init; }
    public Rectangle? Region { get; init; }
    public bool ShowNames { get; init; } = true;
    public float Scale { get; init; } = 1;
    public bool Dot { get; init; }

    public static StartupPayload Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new FormatException("Startup payload must be a JSON object.");

        var wsUrl = GetString(root, "wsUrl");
        var sessionId = GetString(root, "sessionId");
        var token = GetString(root, "overlayToken");
        if (string.IsNullOrEmpty(wsUrl) || string.IsNullOrEmpty(sessionId) || string.IsNullOrEmpty(token))
            throw new FormatException("Startup payload is missing required fields.");

        if (!Uri.TryCreate(wsUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "ws" && uri.Scheme != "wss"))
            throw new FormatException("wsUrl must be a ws:// or wss:// URL.");

#if !DEBUG
        if (wsUrl != Relay.WebSocketUrl) throw new FormatException("Unexpected relay.");
#endif
        if (sessionId.Length is < 8 or > 128 || token.Length is < 20 or > 128)
            throw new FormatException("Invalid session or token length.");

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
            SessionId = sessionId,
            OverlayToken = token,
            Monitor = monitor,
            Hwnd = root.TryGetProperty("hwnd", out var hwnd) && hwnd.TryGetInt64(out long h) ? h : 0,
            Region = region,
            ShowNames = !root.TryGetProperty("showNames", out var names) || names.GetBoolean(),
            Scale = root.TryGetProperty("scale", out var scale) ? Math.Clamp(scale.GetSingle(), 0.6f, 2f) : 1f,
            Dot = root.TryGetProperty("dot", out var dot) && dot.GetBoolean(),
            Pid = pid,
            WindowTitle = title
        };
    }

    private static string GetString(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String)
            return el.GetString() ?? "";
        return "";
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
}

internal sealed class PingState
{
    public double X;
    public double Y;
    public System.Drawing.Color Color;
    public long StartMs;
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
