using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;

namespace LookHere;

internal sealed class RelayException : Exception
{
    public int Status { get; }
    public string Code { get; }
    public RelayException(int status, string code, string? message = null) : base(message ?? code)
    {
        Status = status;
        Code = code;
    }
}

/// <summary>HTTP client for the official LookHere relay. Session tokens are only sent to Relay.Origin.</summary>
internal static class RelayApi
{
    private static readonly HttpClient Client = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LookHere/" + Install.VersionOf("launcher"));
        return client;
    }

    // A sleeping relay can take a minute to wake up. One that answered just now is only this slow if the connection died.
    private static long _answeredAt = -60000;
    private static TimeSpan Patience => TimeSpan.FromSeconds(Environment.TickCount64 - Volatile.Read(ref _answeredAt) < 60000 ? 10 : 75);

    private static async Task<(int Status, JsonNode? Json)> Request(HttpMethod method, string path, JsonObject? body, string? bearer, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, Relay.Origin + path);
        if (path == "/api/discord/lobby") request.Headers.Add("X-LookHere-Lobby", "1");
        if (body != null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        if (bearer != null)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        try
        {
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseContentRead, limit.Token);
            string text = await response.Content.ReadAsStringAsync(limit.Token);
            if ((int)response.StatusCode < 500) Volatile.Write(ref _answeredAt, Environment.TickCount64);
            JsonNode? json = null;
            if (text.Length > 0 && text.Length <= 65536)
            {
                try { json = JsonNode.Parse(text); } catch (JsonException) { json = null; }
            }
            return ((int)response.StatusCode, json);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            throw new RelayException(0, "timeout", "The relay is waking up. Trying again…");
        }
        catch (HttpRequestException ex)
        {
            throw new RelayException(0, "network", "Cannot reach the LookHere relay. " + ex.Message);
        }
    }

    /// <summary>Discord did not say who this is, neither to the relay nor through this PC.</summary>
    public static RelayException DiscordSilent() => Failure(503, new JsonObject { ["error"] = "discord_unavailable" });

    private static RelayException Failure(int status, JsonNode? json)
    {
        string code = json?["error"]?.ToString() ?? "http_" + status;
        string message = code switch
        {
            "membership_required" => "Refreshing voice channel access…",
            "session_not_found" => "No live stream uses that lobby code yet.",
            "session_exists" => "This stream is already shared from another LookHere session.",
            "invalid_code" => "The invite code is not correct.",
            "too_many_attempts" => "Too many wrong invite codes. Wait a few minutes and try again.",
            "invalid_discovery_key" => "That lobby code is not valid.",
            "session_full" => "This stream has the maximum number of viewers.",
            "rate_limited" => "The relay is busy. Trying again shortly.",
            "server_busy" => "The relay is full. Trying again shortly.",
            "invalid_response" => "The relay sent an unexpected answer. Update LookHere.",
            "discord_unavailable" => "Discord is not confirming your sign-in right now. LookHere keeps trying. Lobby codes work meanwhile.",
            _ => status == 0 ? code : "The relay returned an error (" + status + ")."
        };
        return new RelayException(status, code, message);
    }

    public static async Task<bool> Healthy(CancellationToken ct)
    {
        try
        {
            var (status, json) = await Request(HttpMethod.Get, "/health", null, null, ct);
            return status == 200 && json?["status"]?.ToString() == "ok";
        }
        catch (RelayException)
        {
            return false;
        }
    }

    public static async Task<DiscordConfigInfo> DiscordConfig(CancellationToken ct)
    {
        var (status, json) = await Request(HttpMethod.Get, "/api/discord/config", null, null, ct);
        if (status == 404) return new DiscordConfigInfo(false, null, false); // relay older than 0.3.0
        if (status != 200) throw Failure(status, json);
        bool configured = json?["configured"]?.GetValue<bool>() == true;
        string? clientId = configured ? json?["clientId"]?.ToString() : null;
        if (string.IsNullOrEmpty(clientId) || !clientId.All(char.IsAsciiDigit)) configured = false;
        return new DiscordConfigInfo(configured, configured ? clientId : null, json?["botReady"]?.GetValue<bool>() == true);
    }

    public static async Task<SessionCreated> CreateSession(string discoveryKey, bool enabled, string access, CancellationToken ct, string? grant = null, string keepCode = "")
    {
        var body = new JsonObject
        {
            ["discoveryKey"] = discoveryKey,
            ["hostOnly"] = true,
            ["config"] = new JsonObject { ["enabled"] = enabled, ["access"] = access, ["maxPointers"] = 8, ["cursorTimeoutMs"] = 2500 }
        };
        // After an interruption the same invite code goes on working. Relays before 0.6.8 ignore this and pick a new one.
        if (keepCode.Length > 0) body["joinCode"] = keepCode;
        var (status, json) = await Request(HttpMethod.Post, "/api/sessions", body, grant, ct);
        if (status != 201) throw Failure(status, json);
        string sessionId = json?["sessionId"]?.ToString() ?? throw new RelayException(502, "invalid_response");
        string hostToken = json?["hostToken"]?.ToString() ?? throw new RelayException(502, "invalid_response");
        string overlayToken = json?["overlayToken"]?.ToString() ?? throw new RelayException(502, "invalid_response");
        string joinCode = json?["joinCode"]?.ToString() ?? "";
        if (sessionId.Length is < 8 or > 128 || hostToken.Length is < 20 or > 128 || overlayToken.Length is < 20 or > 128)
            throw new RelayException(502, "invalid_response");
        string accessMode = json?["config"]?["access"]?.ToString() ?? access;
        bool sessionEnabled = json?["config"]?["enabled"]?.GetValue<bool>() ?? enabled;
        // Never send session tokens to a server-selected origin.
        return new SessionCreated(sessionId, hostToken, overlayToken, joinCode, Relay.WebSocketUrl, sessionEnabled, accessMode);
    }

    public static async Task<SessionJoined> JoinSession(string discoveryKey, string name, string? code, CancellationToken ct, string? grant = null)
    {
        var body = new JsonObject { ["discoveryKey"] = discoveryKey, ["name"] = name };
        if (!string.IsNullOrWhiteSpace(code)) body["code"] = code.Trim();
        var (status, json) = await Request(HttpMethod.Post, "/api/sessions/join", body, grant, ct);
        if (status != 200) throw Failure(status, json);
        string sessionId = json?["sessionId"]?.ToString() ?? throw new RelayException(502, "invalid_response");
        string viewerToken = json?["viewerToken"]?.ToString() ?? throw new RelayException(502, "invalid_response");
        if (sessionId.Length is < 8 or > 128 || viewerToken.Length is < 20 or > 128)
            throw new RelayException(502, "invalid_response");
        double? aspect = null;
        if (json?["aspect"] is JsonValue aspectValue && aspectValue.TryGetValue(out double parsed) && parsed >= 0.05 && parsed <= 20)
            aspect = parsed;
        return new SessionJoined(sessionId, viewerToken, Relay.WebSocketUrl,
            json?["canPoint"]?.GetValue<bool>() == true,
            json?["codeRequired"]?.GetValue<bool>() == true,
            aspect);
    }

    public static async Task<LobbyResult> Lobby(string accessToken, CancellationToken ct)
    {
        var (status, json) = await Request(HttpMethod.Post, "/api/discord/lobby", new JsonObject(), accessToken, ct);
        bool carry = json?["carry"]?.GetValue<bool>() == true;
        if (status == 503 && carry)
        {
            await DiscordCarrier.CarryAsync(accessToken, ct);
            (status, json) = await Request(HttpMethod.Post, "/api/discord/lobby", new JsonObject(), accessToken, ct);
        }
        else if (carry) DiscordCarrier.CarrySoon(accessToken, ct);
        if (status == 401)
        {
            string error = json?["error"]?.ToString() ?? "unauthorized";
            throw new RelayException(401, error, error == "invalid_token" ? "Discord sign-in expired." : "Discord sign-in failed.");
        }
        if (status != 200) throw Failure(status, json);
        bool configured = json?["configured"]?.GetValue<bool>() == true;
        bool botReady = json?["botReady"]?.GetValue<bool>() == true;
        if (!configured) return new LobbyResult(false, false, null, null, null);
        string? userId = json?["user"]?["id"]?.ToString();
        string? userName = json?["user"]?["username"]?.ToString();
        return new LobbyResult(true, botReady, userId, userName, ParseLobby(json?["lobby"]),
            json?["hostGrant"]?.ToString(), json?["viewerGrant"]?.ToString(), json?["user"]?["avatarUrl"]?.ToString());
    }

    internal static LobbyInfo? ParseLobby(JsonNode? node)
    {
        if (node is not JsonObject obj) return null;
        string? guildId = obj["guildId"]?.ToString();
        string? channelId = obj["channelId"]?.ToString();
        if (string.IsNullOrEmpty(guildId) || string.IsNullOrEmpty(channelId)) return null;
        var members = new List<LobbyMember>();
        if (obj["members"] is JsonArray memberArray)
        {
            foreach (var item in memberArray)
            {
                string? id = item?["id"]?.ToString();
                if (string.IsNullOrEmpty(id)) continue;
                string name = item?["name"]?.ToString() ?? "Member";
                bool streaming = item?["streaming"]?.GetValue<bool>() == true;
                members.Add(new LobbyMember(id, name, streaming));
            }
        }
        var streams = new List<LobbyStream>();
        if (obj["streams"] is JsonArray streamArray)
        {
            foreach (var item in streamArray)
            {
                string? id = item?["userId"]?.ToString();
                if (string.IsNullOrEmpty(id)) continue;
                streams.Add(new LobbyStream(id, item?["name"]?.ToString() ?? "Member", item?["handle"]?.ToString(), item?["ready"]?.GetValue<bool>(), item?["avatarUrl"]?.ToString()));
            }
        }
        return new LobbyInfo(guildId, obj["guildName"]?.ToString(), channelId, obj["channelName"]?.ToString(), members, streams);
    }
}
