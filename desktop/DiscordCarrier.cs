using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

namespace LookHere;

/// <summary>
/// Discord sometimes refuses to answer the relay, because its hosting provider shares internet addresses between
/// customers. The relay then checks this person's sign-in over a connection that LookHere opens to Discord.
/// The relay encrypts its request itself and verifies Discord's certificate, so LookHere only passes bytes on,
/// for this one check and to Discord only.
/// </summary>
internal static class DiscordCarrier
{
    /// <summary>Test hook: the address of a simulated Discord.</summary>
    internal static (string Host, int Port) Discord = ("discord.com", 443);

    private const int MaxBytes = 262144;
    private static long _againAt;
    private static int _running;

    /// <summary>Returns when Discord has confirmed the sign-in to the relay. Otherwise it throws like a refused lobby request.</summary>
    public static async Task CarryAsync(string accessToken, CancellationToken ct)
    {
        if (Environment.TickCount64 < Volatile.Read(ref _againAt)) throw RelayApi.DiscordSilent();
        string result = "";
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            using var discord = new TcpClient { NoDelay = true };
            using var relay = new ClientWebSocket();
            relay.Options.SetRequestHeader("Authorization", "Bearer " + accessToken);
            await discord.ConnectAsync(Discord.Host, Discord.Port, limit.Token).ConfigureAwait(false);
            await relay.ConnectAsync(new UriBuilder(Relay.WebSocketUrl) { Path = "/discord" }.Uri, limit.Token).ConfigureAwait(false);
            using var stream = discord.GetStream();
            var answers = PassToRelay(stream, relay, limit.Token);
            result = await PassToDiscord(relay, stream, limit.Token).ConfigureAwait(false);
            limit.Cancel();
            await answers.ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is SocketException or WebSocketException or IOException or OperationCanceledException or JsonException)
        {
            Install.Log("Could not connect the relay to Discord: " + ex.GetType().Name + " " + ex.Message);
        }
        if (result == "ok") return;
        if (result == "invalid_token") throw new RelayException(401, "invalid_token", "Discord sign-in expired.");
        Volatile.Write(ref _againAt, Environment.TickCount64 + 10000);
        throw RelayApi.DiscordSilent();
    }

    /// <summary>Renews a check that is getting old. The lobby goes on working meanwhile, so nobody has to wait for this.</summary>
    public static void CarrySoon(string accessToken, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try { await CarryAsync(accessToken, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is RelayException or OperationCanceledException) { /* The next lobby request asks again. */ }
            finally { Volatile.Write(ref _running, 0); }
        }, CancellationToken.None);
    }

    private static async Task PassToRelay(NetworkStream discord, ClientWebSocket relay, CancellationToken ct)
    {
        var buffer = new byte[16384];
        try
        {
            int read;
            for (int total = 0; total < MaxBytes && (read = await discord.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0; total += read)
                await relay.SendAsync(buffer.AsMemory(0, read), WebSocketMessageType.Binary, true, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or WebSocketException or OperationCanceledException or ObjectDisposedException)
        {
            // The relay has its answer or gives up, and says which.
        }
    }

    /// <summary>Passes the relay's bytes on until it says, as text, how the check went.</summary>
    private static async Task<string> PassToDiscord(ClientWebSocket relay, NetworkStream discord, CancellationToken ct)
    {
        var buffer = new byte[16384];
        for (int total = 0; total < MaxBytes;)
        {
            var part = await relay.ReceiveAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (part.MessageType == WebSocketMessageType.Close) return "";
            if (part.MessageType == WebSocketMessageType.Text)
                return JsonNode.Parse(Encoding.UTF8.GetString(buffer, 0, part.Count))?["result"]?.ToString() ?? "";
            total += part.Count;
            await discord.WriteAsync(buffer.AsMemory(0, part.Count), ct).ConfigureAwait(false);
        }
        return "";
    }
}
