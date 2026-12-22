using System.Net.WebSockets;
using System.Text.Json;

namespace LookHereOverlay;

/// <summary>
/// Messages about the connection itself. Render, which sits between the apps and the relay, does not pass WebSocket
/// close codes on and answers pings by itself. Ordinary messages do arrive, so the relay uses those for both.
/// </summary>
public static class RelayConnection
{
    /// <summary>The relay sends this every 15 seconds to apps that signed in with "alive". They send it back.</summary>
    public const string Alive = "{\"t\":\"alive\"}";

    /// <summary>Once the relay has started to send those, this much silence means that it is gone.</summary>
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(75);

    /// <summary>
    /// Says goodbye before a connection is dropped, so that friends do not keep seeing you in their list. Behind Render,
    /// the relay notices that when it next sends something, after 15 seconds at most. Otherwise it takes 20 seconds.
    /// </summary>
    public static void Leave(WebSocket? socket)
    {
        if (socket?.State != WebSocketState.Open) return;
        try
        {
            using var limit = new CancellationTokenSource(200);
            socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, limit.Token).Wait(200);
        }
        catch { /* It is gone already. */ }
    }

    /// <summary>Whether the relay says with this message that the connection or its session is over, and why.</summary>
    public static bool IsClosing(string json, out int code, out string reason)
    {
        code = 0;
        reason = "";
        if (!json.Contains("\"closed\"", StringComparison.Ordinal) && !json.Contains("\"end\"", StringComparison.Ordinal)) return false;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("t", out var type) || type.ValueKind != JsonValueKind.String) return false;
            if (type.ValueEquals("end")) code = 4004;
            else if (!type.ValueEquals("closed")) return false;
            else if (root.TryGetProperty("code", out var codeEl) && codeEl.ValueKind == JsonValueKind.Number) codeEl.TryGetInt32(out code);
            if (root.TryGetProperty("reason", out var reasonEl) && reasonEl.ValueKind == JsonValueKind.String) reason = reasonEl.GetString() ?? "";
            return true;
        }
        catch (JsonException) { return false; }
    }
}
