using System.Security.Cryptography;
using System.Text;

namespace LookHere;

internal static class CursorColors
{
    public const string Default = "Violet";
    public static readonly IReadOnlyDictionary<string, string> Palette = new Dictionary<string, string>
    {
        ["Violet"] = "#9775FF",
        ["Pink"] = "#FF63B4",
        ["Blue"] = "#49ACFF",
        ["Teal"] = "#25D9BE",
        ["Amber"] = "#FFBE40",
        ["Coral"] = "#FF6868",
        ["Rainbow"] = "#B49AFB"
    };
}

/// <summary>Desktop-pixel rectangle used by the standalone share and watch areas. Physical pixels on the PerMonitorV2 desktop.</summary>
internal readonly record struct Area(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool IsEmpty => Width <= 0 || Height <= 0;
    public double Aspect => Height > 0 ? (double)Width / Height : 0;

    /// <summary>Centred "contain" picture rectangle for a video with the given aspect ratio (width / height).</summary>
    public static Area FitContent(Area area, double? aspect)
    {
        if (area.Width <= 0 || area.Height <= 0) return default;
        if (aspect is not double a || !(a >= 0.05) || !(a <= 20)) return area;
        double areaAspect = (double)area.Width / area.Height;
        double width, height;
        if (a > areaAspect) { width = area.Width; height = width / a; }
        else { height = area.Height; width = height * a; }
        int w = Math.Max(1, Math.Min(area.Width, (int)Math.Round(width)));
        int h = Math.Max(1, Math.Min(area.Height, (int)Math.Round(height)));
        return new Area(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    public JsonObject ToJson() => new() { ["x"] = X, ["y"] = Y, ["width"] = Width, ["height"] = Height };

    public static Area? FromJson(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        try
        {
            int x = obj["x"]?.GetValue<int>() ?? int.MinValue;
            int y = obj["y"]?.GetValue<int>() ?? int.MinValue;
            int w = obj["width"]?.GetValue<int>() ?? 0;
            int h = obj["height"]?.GetValue<int>() ?? 0;
            if (w <= 0 || h <= 0 || w > 20000 || h > 20000) return null;
            if (x is < -100000 or > 100000 || y is < -100000 or > 100000) return null;
            if ((long)w * h > 36_000_000) return null;
            return new Area(x, y, w, h);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return null;
        }
    }
}

internal sealed record LobbyStream(string UserId, string Name, string? Handle = null, bool? Ready = null, string? AvatarUrl = null);
internal sealed record LobbyMember(string Id, string Name, bool Streaming);
internal sealed record LobbyInfo(string GuildId, string? GuildName, string ChannelId, string? ChannelName, IReadOnlyList<LobbyMember> Members, IReadOnlyList<LobbyStream> Streams);
internal sealed record DiscordConfigInfo(bool Configured, string? ClientId, bool BotReady);
internal sealed record LobbyResult(bool Configured, bool BotReady, string? UserId, string? UserName, LobbyInfo? Lobby, string? HostGrant = null, string? ViewerGrant = null, string? AvatarUrl = null);
internal sealed record ConnectedViewer(string Id, string Name, string? AvatarUrl, string? PresenceId = null);
internal sealed record SessionCreated(string SessionId, string HostToken, string OverlayToken, string JoinCode, string WsUrl, bool Enabled, string Access);
internal sealed record SessionJoined(string SessionId, string ViewerToken, string WsUrl, bool CanPoint, bool CodeRequired, double? Aspect);

/// <summary>Pure helpers shared by the standalone launcher, the relay and the tests.</summary>
internal static class Standalone
{
    // Same 32-character alphabet as relay join codes: no 0/O, 1/I.
    public const string LobbyAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
    public const int LobbyCodeLength = 16;
    public const string RedirectUri = "http://127.0.0.1:47800/callback";
    public const string AuthorizeEndpoint = "https://discord.com/oauth2/authorize";
    public const string TokenEndpoint = "https://discord.com/api/v10/oauth2/token";
    public const string IdentifyEndpoint = "https://discord.com/api/v10/users/@me";

    /// <summary>
    /// Same lookup key the Vencord plugin computes. A standalone host and a plugin viewer (or the reverse)
    /// in the same Discord voice channel derive the same key, so lobby matching works across both.
    /// </summary>
    public static string DiscoveryKey(string? guildId, string channelId, string ownerId)
    {
        var input = $"lookhere:v1:{guildId ?? "dm"}:{channelId}:{ownerId}";
        return Base64Url(SHA256.HashData(Encoding.UTF8.GetBytes(input)).AsSpan(0, 16));
    }

    public static string Base64Url(ReadOnlySpan<byte> data)
    {
        return Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Creates a random 80-bit manual lobby code in XXXX-XXXX-XXXX-XXXX form.</summary>
    public static string NewLobbyCode()
    {
        var chars = new char[LobbyCodeLength];
        for (int i = 0; i < chars.Length; i++) chars[i] = LobbyAlphabet[RandomNumberGenerator.GetInt32(LobbyAlphabet.Length)];
        return FormatLobbyCode(new string(chars));
    }

    public static string FormatLobbyCode(string compact) =>
        compact.Length == LobbyCodeLength ? $"{compact[..4]}-{compact[4..8]}-{compact[8..12]}-{compact[12..16]}" : compact;

    /// <summary>Accepts the formatted or plain form of a manual lobby code and returns the 16-character relay key.</summary>
    public static string? NormalizeLobbyCode(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var compact = new StringBuilder(LobbyCodeLength);
        foreach (char raw in input.Trim())
        {
            char ch = char.ToUpperInvariant(raw);
            if (ch is '-' or ' ') continue;
            if (!LobbyAlphabet.Contains(ch)) return null;
            compact.Append(ch);
            if (compact.Length > LobbyCodeLength) return null;
        }
        if (compact.Length != LobbyCodeLength) return null;
        // A manual key must never collide with the base64url hash form used for Discord lobbies:
        // both are case-sensitive ASCII keys, so keep the uppercase canonical form.
        return compact.ToString();
    }

    /// <summary>Maps a KeyboardEvent.code style setting to a Windows virtual-key code for GetAsyncKeyState.</summary>
    public static int VirtualKey(string? code)
    {
        if (code?.StartsWith("VK:") == true && int.TryParse(code.AsSpan(3), out int vk) && vk is > 0 and < 255) return vk;
        switch (code)
        {
            case "ShiftLeft": return 0xA0;
            case "ShiftRight": return 0xA1;
            case "ControlLeft": return 0xA2;
            case "ControlRight": return 0xA3;
            case "AltLeft": return 0xA4;
            case "AltRight": return 0xA5;
            case "Backquote": return 0xC0;
            case "Space": return 0x20;
            case "Tab": return 0x09;
            case "Enter": return 0x0D;
            case "Minus": return 0xBD;
            case "Equal": return 0xBB;
            case "BracketLeft": return 0xDB;
            case "BracketRight": return 0xDD;
            case "Backslash": return 0xDC;
            case "Semicolon": return 0xBA;
            case "Quote": return 0xDE;
            case "Comma": return 0xBC;
            case "Period": return 0xBE;
            case "Slash": return 0xBF;
        }
        if (code is { Length: 4 } && code.StartsWith("Key", StringComparison.Ordinal) && code[3] is >= 'A' and <= 'Z')
            return code[3];
        if (code is { Length: 6 } && code.StartsWith("Digit", StringComparison.Ordinal) && code[5] is >= '0' and <= '9')
            return code[5];
        if (code is { Length: 2 or 3 } && code[0] == 'F' && int.TryParse(code.AsSpan(1), out int fn) && fn is >= 1 and <= 12)
            return 0x6F + fn;
        return 0xA0; // Left Shift fallback
    }

    /// <summary>Readable key name for the configured pointing hotkey, used in settings and instructions.</summary>
    public static string DisplayHotkey(string? code)
    {
        if (string.IsNullOrEmpty(code)) return "Left Shift";
        if (code.StartsWith("VK:"))
        {
            int vk = VirtualKey(code);
            return vk switch {
                1 => "Left Mouse", 2 => "Right Mouse", 4 => "Middle Mouse", 5 => "Mouse 4", 6 => "Mouse 5",
                160 => "Left Shift", 161 => "Right Shift", 162 => "Left Ctrl", 163 => "Right Ctrl",
                164 => "Left Alt", 165 => "Right Alt", >= 48 and <= 57 => ((char)vk).ToString(),
                _ => ((System.Windows.Forms.Keys)vk).ToString()
            };
        }
        switch (code)
        {
            case "ShiftLeft": return "Left Shift";
            case "ShiftRight": return "Right Shift";
            case "ControlLeft": return "Left Ctrl";
            case "ControlRight": return "Right Ctrl";
            case "AltLeft": return "Left Alt";
            case "AltRight": return "Right Alt";
            case "Backquote": return "`";
            case "Space": return "Space";
            case "Tab": return "Tab";
            case "Enter": return "Enter";
            case "Minus": return "-";
            case "Equal": return "=";
            case "BracketLeft": return "[";
            case "BracketRight": return "]";
            case "Backslash": return "\\";
            case "Semicolon": return ";";
            case "Quote": return "'";
            case "Comma": return ",";
            case "Period": return ".";
            case "Slash": return "/";
        }
        if (code is { Length: 4 } && code.StartsWith("Key", StringComparison.Ordinal)) return code[3..];
        if (code is { Length: 6 } && code.StartsWith("Digit", StringComparison.Ordinal)) return code[5..];
        return code;
    }

    /// <summary>Instruction line under the Streams page. Reflects the hotkey and the drawing setting.</summary>
    public static string InstructionText(string? hotkeyCode, bool drawing, string ping = "VK:4", string draw = "VK:4", bool independent = false)
    {
        string action = VirtualKey(ping) == 4 ? "Middle Click" : DisplayHotkey(ping);
        string suffix = !drawing ? "" : VirtualKey(ping) == VirtualKey(draw)
            ? " Or Hold To Draw" : " · Hold " + DisplayHotkey(draw) + " To Draw";
        return "Hold " + DisplayHotkey(hotkeyCode) + " To Point · " + action + " To Ping" + suffix
            + (independent ? " (No Point Key Needed)" : "");
    }

    public static string NewPkceVerifier() => Base64Url(RandomNumberGenerator.GetBytes(64));
    public static string PkceChallenge(string verifier) => Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
    public static string NewOAuthState() => Base64Url(RandomNumberGenerator.GetBytes(16));

    public static string AuthorizeUrl(string clientId, string challenge, string state, string redirectUri = RedirectUri)
    {
        return AuthorizeEndpoint
            + "?client_id=" + Uri.EscapeDataString(clientId)
            + "&response_type=code&scope=identify&redirect_uri=" + Uri.EscapeDataString(redirectUri)
            + "&code_challenge=" + Uri.EscapeDataString(challenge)
            + "&code_challenge_method=S256&state=" + Uri.EscapeDataString(state);
    }

    public static string LobbyLabel(LobbyInfo lobby)
    {
        string guild = string.IsNullOrWhiteSpace(lobby.GuildName) ? "" : lobby.GuildName + " / ";
        return guild + (string.IsNullOrWhiteSpace(lobby.ChannelName) ? "Voice channel" : lobby.ChannelName);
    }

    public static bool IsStreaming(LobbyInfo lobby, string userId) => FindStream(lobby, userId) != null;

    private static LobbyStream? FindStream(LobbyInfo lobby, string? id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        for (int i = 0; i < lobby.Streams.Count; i++)
            if (lobby.Streams[i].UserId == id) return lobby.Streams[i];
        return null;
    }

    // A missing or expired choice must never transfer the cursor to another host.
    public static LobbyStream? PickStream(LobbyInfo lobby, string selfId, string? preferredUserId) =>
        preferredUserId == selfId ? null : FindStream(lobby, preferredUserId);

    /// <summary>
    /// Whether a video counts for the Monitor setting. 0 is automatic: every place counts, also across two monitors.
    /// So does a chosen monitor that is not connected at the moment.
    /// </summary>
    public static bool OnMonitor(Area video, int monitor, IReadOnlyList<Area> monitors)
    {
        if (monitor < 1 || monitor > monitors.Count) return true;
        var screen = monitors[monitor - 1];
        return video.X >= screen.X && video.Y >= screen.Y && video.Right <= screen.Right && video.Bottom <= screen.Bottom;
    }

}

internal sealed record FocusedTile(long Hwnd, string Name, Area Bounds)
{
    public static FocusedTile? Largest(IEnumerable<FocusedTile> tiles)
    {
        static long Size(FocusedTile tile) => (long)tile.Bounds.Width * tile.Bounds.Height;
        var sorted = tiles.OrderByDescending(Size).Take(2).ToArray();
        if (sorted.Length == 0 || sorted[0].Name.Length == 0 || sorted[0].Bounds.Width < 240
            || (sorted.Length > 1 && Size(sorted[0]) < 2 * Size(sorted[1]))) return null;
        return sorted[0];
    }

    public LobbyStream? Match(LobbyInfo lobby, string self)
    {
        LobbyStream? match = null;
        for (int i = 0; i < lobby.Streams.Count; i++)
        {
            var stream = lobby.Streams[i];
            if (!string.Equals(stream.Handle, Name, StringComparison.OrdinalIgnoreCase)) continue;
            if (match != null || stream.UserId == self) return null;
            match = stream;
        }
        return match;
    }
}
