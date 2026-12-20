using System.Reflection;
using System.Text.Json;

internal static class Relay
{
    public static readonly string Origin;
    public static readonly string WebSocketUrl;
    static Relay()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("production.json")!;
        using var doc = JsonDocument.Parse(stream);
        Origin = doc.RootElement.GetProperty("origin").GetString()!;
        WebSocketUrl = Origin.Replace("https:", "wss:") + doc.RootElement.GetProperty("route").GetString();
    }
}
