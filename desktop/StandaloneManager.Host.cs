using System.Net.WebSockets;
using System.Text;
using RelayConnection = LookHereOverlay.RelayConnection;

namespace LookHere;

internal sealed partial class StandaloneManager
{
    private void StartHostInternal(string mode, string discoveryKey, string? ownerId)
    {
        _autoHostError = null;
        _autoHostErrorFor = "";
        // Supervise creates the session as soon as it can.
        var host = new HostSession { Mode = mode, DiscoveryKey = discoveryKey, OwnerId = ownerId, InviteOnly = _inviteOnly, State = "starting", NeedsCreate = true };
        if (_keptInvite.Key == discoveryKey && DateTime.UtcNow < _keptInvite.Until) host.JoinCode = _keptInvite.Code;
        _host = host;
        _hostGen++;
        Publish();
    }

    private void BeginHostCreate(int gen, HostSession host)
    {
        host.NeedsCreate = false;
        if (host.State != "reconnecting") host.State = "starting";
        Publish();
        string key = host.DiscoveryKey;
        string? grant = host.Mode == "auto" ? _hostGrant : null;
        if (host.Mode == "auto") _hostGrant = null;
        string access = host.InviteOnly ? "code" : "open";
        string joinCode = host.JoinCode;
        var ct = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var created = await RelayApi.CreateSession(key, true, access, ct, grant, joinCode).ConfigureAwait(false);
                Post(() => OnHostCreated(gen, host, created));
            }
            catch (OperationCanceledException) { }
            catch (RelayException ex) { Post(() => OnHostCreateFailed(gen, host, ex)); }
            catch (Exception ex) { Post(() => OnHostCreateFailed(gen, host, new RelayException(0, "error", ex.Message))); }
        });
    }

    private void OnHostCreated(int gen, HostSession host, SessionCreated created)
    {
        if (_host != host || _hostGen != gen || host.Stopped)
        {
            RetireSession(created);
            return;
        }
        host.SessionId = created.SessionId;
        host.Layer = ++_layerSeq;
        host.HostToken = created.HostToken;
        host.OverlayToken = created.OverlayToken;
        host.JoinCode = created.JoinCode;
        host.WsUrl = created.WsUrl;
        host.State = "connecting";
        host.Error = null;
        host.NeedsCreate = false;
        var ct = _lifetime.Token;
        _ = Task.Run(() => HostSocketLoop(gen, host, ct));
        Publish();
    }

    private void OnHostCreateFailed(int gen, HostSession host, RelayException ex)
    {
        if (_host != host || _hostGen != gen || host.Stopped) return;
        host.CreateAttempt++;
        int attempt = host.CreateAttempt;
        if (ex.Status == 400)
        {
            bool auto = host.Mode == "auto";
            RemoveHost(host);
            string message = "The relay rejected the session request.";
            if (auto) { _autoHostError = message; _autoHostErrorFor = HostSignature(); _autoHostNextAt = DateTime.UtcNow.AddSeconds(20); }
            else { _manualHost = false; _manualHostCode = ""; _manualHostKey = ""; _message = message; }
            Publish();
            return;
        }
        if (host.Mode == "auto") _nextLobbyAt = DateTime.UtcNow; // The next attempt needs a fresh voice check.
        string? error = null;
        if (ex.Code == "session_exists") error = "This stream is still shared from an earlier or another LookHere session. Retrying…";
        else if (ex.Code == "rate_limited") error = "Relay is busy. Retrying…";
        else if (ex.Code == "server_busy") error = "Relay is full. Retrying…";
        else if (ex.Status == 0) error = ex.Code == "timeout" ? "Relay is waking up. Retrying…" : "Cannot reach the LookHere relay. Retrying…";
        host.State = "reconnecting";
        host.Error = error;
        host.NeedsCreate = true;
        int baseMs = ex.Code == "session_exists" ? 1600 : 900;
        int cap = ex.Code == "session_exists" ? 8000 : (attempt > 5 ? 15000 : 8000);
        int delay = (int)Math.Min(cap, baseMs * Math.Pow(2, Math.Min(attempt - 1, 4)));
        host.NextCreateAt = DateTime.UtcNow.AddMilliseconds(delay);
        Publish();
    }

    private async Task HostSocketLoop(int gen, HostSession host, CancellationToken ct)
    {
        var uri = new Uri(host.WsUrl);
        string sessionId = host.SessionId;
        string token = host.HostToken;
        int attempt = 0;
        var reported = new HashSet<string>();

        while (!ct.IsCancellationRequested && !host.Stopped && gen == Volatile.Read(ref _hostGen))
        {
            int closeCode = 0;
            string closeReason = "", failure = "";
            bool gotReady = false, unanswered = false;
            HostWire? wire = null;
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);
                using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
                patience.CancelAfter(12000);
                await ws.ConnectAsync(uri, patience.Token).ConfigureAwait(false);
                wire = new HostWire(ws);
                var localWire = wire;
                Post(() => OnHostWire(gen, host, localWire));
                string auth = new JsonObject { ["t"] = "auth", ["role"] = "host", ["sessionId"] = sessionId, ["token"] = token, ["alive"] = true }.ToJsonString();
                if (!await wire.SendAsync(auth, patience.Token).ConfigureAwait(false)) throw new IOException("Could not send authentication.");

                var buffer = new byte[16 * 1024];
                using var messageBuffer = new MemoryStream();
                while (!ct.IsCancellationRequested && !host.Stopped && gen == Volatile.Read(ref _hostGen) && ws.State == WebSocketState.Open)
                {
                    WebSocketReceiveResult result;
                    try { result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), patience.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested) { unanswered = true; break; }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        closeCode = ws.CloseStatus.HasValue ? (int)ws.CloseStatus.Value : 0;
                        closeReason = ws.CloseStatusDescription ?? "";
                        break;
                    }
                    messageBuffer.Write(buffer, 0, result.Count);
                    if (messageBuffer.Length > 128 * 1024) { messageBuffer.SetLength(0); break; }
                    if (!result.EndOfMessage) continue;

                    string json = Encoding.UTF8.GetString(messageBuffer.GetBuffer(), 0, (int)messageBuffer.Length);
                    messageBuffer.SetLength(0);
                    if (RelayConnection.IsClosing(json, out closeCode, out closeReason)) break;
                    if (json == RelayConnection.Alive)
                    {
                        patience.CancelAfter(RelayConnection.Silence);
                        await wire.SendAsync(json, patience.Token).ConfigureAwait(false);
                    }
                    else if (!gotReady && IsMessageType(json, "ready"))
                    {
                        gotReady = true;
                        attempt = 0;
                        patience.CancelAfter(Timeout.InfiniteTimeSpan);
                        Post(() => OnHostReady(gen, host, json));
                    }
                    else
                    {
                        Post(() => OnHostMessage(gen, host, json));
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                failure = ex is OperationCanceledException ? "no connection within 12 seconds" : ex.Message.TrimEnd('.');
                Post(() => OnHostSocketLost(gen, host, ex.Message));
            }
            finally
            {
                if (wire != null)
                {
                    var finished = wire;
                    Post(() => OnHostWireGone(gen, host, finished));
                }
            }

            if (ct.IsCancellationRequested || host.Stopped || gen != Volatile.Read(ref _hostGen)) break;
            // A relay that does not answer the sign-in no longer knows this session. Relays before 0.6.8 only say so
            // with a close code, which gets lost on the way. Asking again would never help, so start a new session.
            if (unanswered && !gotReady) (closeCode, closeReason) = (4004, "no answer to the sign-in");
            string why = closeCode != 0 ? closeReason + " (" + closeCode + ")" : unanswered ? "the relay went silent"
                : failure.Length > 0 ? failure : "the connection ended";
            if (gotReady) reported.Clear();
            if (reported.Add(why)) Install.Log((gotReady ? "Sharing was interrupted: " : "Sharing could not connect: ") + why + ".");
            if (closeCode == 4001 || closeCode == 4004)
            {
                Post(() => OnHostSocketClosed(gen, host, closeCode, closeReason));
                break;
            }
            attempt++;
            int delay = Math.Min(5000, 500 * (1 << Math.Min(attempt - 1, 4)));
            try { await Task.Delay(delay, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
        }
    }

    private void OnHostWire(int gen, HostSession host, HostWire wire)
    {
        if (_host != host || _hostGen != gen || host.Stopped)
        {
            wire.Abort();
            return;
        }
        host.Wire = wire;
    }

    private void OnHostWireGone(int gen, HostSession host, HostWire wire)
    {
        if (!ReferenceEquals(host.Wire, wire)) return;
        host.Wire = null;
        if (host.State == "connected") OnHostSocketLost(gen, host, "disconnected");
    }

    private static bool IsMessageType(string json, string type)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("t", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == type;
        }
        catch (JsonException) { return false; }
    }

    private static ConnectedViewer ReadViewer(JsonElement item, string id) =>
        new(id, item.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() ?? "Viewer" : "Viewer",
            item.TryGetProperty("avatarUrl", out var avatar) && avatar.ValueKind == JsonValueKind.String ? avatar.GetString() : null,
            item.TryGetProperty("presenceId", out var presence) && presence.ValueKind == JsonValueKind.String ? presence.GetString() : null);

    private void OnHostReady(int gen, HostSession host, string json)
    {
        if (_host != host || _hostGen != gen) return;
        host.Viewers.Clear();
        host.PointingCount = 0;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("joinCode", out var codeEl) && codeEl.ValueKind == JsonValueKind.String)
                host.JoinCode = codeEl.GetString() ?? host.JoinCode;
            if (root.TryGetProperty("viewers", out var viewersEl) && viewersEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in viewersEl.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) continue;
                    if (item.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String && idEl.GetString() is string id && id.Length > 0)
                        host.Viewers[id] = ReadViewer(item, id);
                }
            }
            if (root.TryGetProperty("pointingCount", out var countEl) && countEl.ValueKind == JsonValueKind.Number && countEl.TryGetInt32(out int pointing))
                host.PointingCount = Math.Max(0, pointing);
        }
        catch (JsonException) { }
        host.State = "connected";
        host.Error = null;
        host.NeedsCreate = false;
        host.CreateAttempt = 0;
        host.ForceAspect = true;
        host.LastAspect = -1;
        Publish();
    }

    private void OnHostMessage(int gen, HostSession host, string json)
    {
        if (_host != host || _hostGen != gen) return;
        string? type = null;
        string? viewerId = null;
        int? pointing = null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            if (root.TryGetProperty("t", out var tEl) && tEl.ValueKind == JsonValueKind.String) type = tEl.GetString();
            switch (type)
            {
                case "join":
                    if (root.TryGetProperty("viewer", out var viewerEl) && viewerEl.ValueKind == JsonValueKind.Object
                        && viewerEl.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String)
                        viewerId = idEl.GetString();
                    if (!string.IsNullOrEmpty(viewerId)) { host.Viewers[viewerId] = ReadViewer(viewerEl, viewerId); Publish(); }
                    break;
                case "leave":
                    if (root.TryGetProperty("id", out var leaveEl) && leaveEl.ValueKind == JsonValueKind.String)
                        viewerId = leaveEl.GetString();
                    if (!string.IsNullOrEmpty(viewerId) && host.Viewers.Remove(viewerId!)) Publish();
                    break;
                case "count":
                    if (root.TryGetProperty("pointing", out var countEl) && countEl.ValueKind == JsonValueKind.Number && countEl.TryGetInt32(out int value))
                        pointing = Math.Max(0, value);
                    if (pointing is int p && p != host.PointingCount) { host.PointingCount = p; Publish(); }
                    break;
                case "clear":
                    if (host.PointingCount != 0) { host.PointingCount = 0; Publish(); }
                    break;
            }
        }
        catch (JsonException) { }
    }

    private void OnHostSocketLost(int gen, HostSession host, string message)
    {
        if (_host != host || _hostGen != gen) return;
        if (host.State == "connected" || host.State == "connecting")
        {
            host.State = "reconnecting";
            host.Error = null;
            Publish();
        }
    }

    private void OnHostSocketClosed(int gen, HostSession host, int code, string reason)
    {
        if (_host != host || _hostGen != gen) return;
        host.Wire = null;
        if (code == 4001 && string.Equals(reason, "replaced", StringComparison.OrdinalIgnoreCase))
        {
            HostReplaced(host);
            return;
        }
        ScheduleHostRecreate(host, 800);
    }

    private void HostReplaced(HostSession host)
    {
        const string message = "LookHere is connected in another window.";
        bool auto = host.Mode == "auto";
        RemoveHost(host);
        if (auto)
        {
            _autoHostError = message;
            _autoHostErrorFor = HostSignature();
            _autoHostNextAt = DateTime.UtcNow.AddSeconds(60);
        }
        else
        {
            _manualHost = false;
            _manualHostCode = "";
            _manualHostKey = "";
        }
        _message = message;
        Publish();
    }

    private void ScheduleHostRecreate(HostSession host, int delayMs)
    {
        host.State = "reconnecting";
        host.Error = null;
        host.NeedsCreate = true;
        host.NextCreateAt = DateTime.UtcNow.AddMilliseconds(delayMs);
        host.CreateAttempt = 0;
        host.Layer = 0;
        host.SessionId = "";
        host.HostToken = "";
        host.OverlayToken = "";
        host.WsUrl = "";
        host.Viewers.Clear();
        host.PointingCount = 0;
        host.Wire = null;
        host.ForceAspect = true;
        host.LastAspect = -1;
        Publish();
    }

    private void RemoveHost(HostSession host)
    {
        if (_host == host) _host = null;
        _hostGen++;
        host.Stopped = true;
        if (host.JoinCode.Length > 0) _keptInvite = (host.DiscoveryKey, host.JoinCode, DateTime.UtcNow.AddMinutes(2));
        var wire = host.Wire;
        host.Wire = null;
        if (wire != null) wire.EndAndClose();
    }

    private void HostSend(string json)
    {
        var wire = _host?.Wire;
        if (wire == null) return;
        _ = wire.SendAsync(json);
    }

    /// <summary>Politely ends a session that finished creating after its stream or code was already abandoned.</summary>
    private static void RetireSession(SessionCreated created)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var ws = new ClientWebSocket();
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(7));
                await ws.ConnectAsync(new Uri(created.WsUrl), cts.Token).ConfigureAwait(false);
                string auth = new JsonObject { ["t"] = "auth", ["role"] = "host", ["sessionId"] = created.SessionId, ["token"] = created.HostToken }.ToJsonString();
                await ws.SendAsync(Encoding.UTF8.GetBytes(auth), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
                await Task.Delay(80, cts.Token).ConfigureAwait(false);
                await ws.SendAsync(Encoding.UTF8.GetBytes("{\"t\":\"end\"}"), WebSocketMessageType.Text, true, cts.Token).ConfigureAwait(false);
                await Task.Delay(150, cts.Token).ConfigureAwait(false);
                try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "end", cts.Token).ConfigureAwait(false); } catch { }
            }
            catch { /* best effort */ }
        });
    }
}
