namespace LookHere;

internal sealed partial class StandaloneManager
{
    private int _lobbyPollGen;
    private int _codeSubmit;

    // ---------------------------------------------------------------------------------------------
    // Discord sign-in and voice lobby
    // ---------------------------------------------------------------------------------------------

    private void CommandSignIn()
    {
        if (_signingIn) return;
        if (!_configured || _config.ClientId == null)
        {
            _message = "Discord sign-in is not set up on this relay yet. Use manual lobby codes below.";
            Publish();
            return;
        }
        _signingIn = true;
        _message = null;
        int epoch = ++_authEpoch;
        string clientId = _config.ClientId;
        Publish();
        var ct = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await _auth.SignInAsync(clientId, ct).ConfigureAwait(false);
                Post(() => OnSignInDone(epoch));
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Post(() => OnSignInFailed(epoch, ex.GetBaseException().Message)); }
        });
    }

    private void OnSignInDone(int epoch)
    {
        if (epoch != _authEpoch)
        {
            _auth.SignOut();
            return;
        }
        _signingIn = false;
        _signedIn = _auth.SignedIn;
        if (_signedIn)
        {
            _message = null;
            _nextLobbyAt = DateTime.MinValue;
        }
        Publish();
    }

    private void OnSignInFailed(int epoch, string message)
    {
        if (epoch != _authEpoch) return;
        _signingIn = false;
        _message = message;
        Publish();
    }

    private void SignOutInternal(string? message)
    {
        _authEpoch++;
        _signingIn = false;
        _lobbyPollGen++;
        _lobbyPolling = false;
        if (_host != null && _host.Mode == "auto") RemoveHost(_host);
        if (_viewer != null && _viewer.Auto) StopViewerSession(_viewer);
        _signedIn = false;
        ForgetWatch();
        _viewerCodes.Clear();
        _autoHostPausedFor = "";
        _lobbyMissing = false;
        _hostGrant = _viewerGrant = null;
        _lobby = null;
        _lobbySig = "";
        _lobbyStreamsSig = "";
        _lobbyError = null;
        _lobbyErrorShown = null;
        _discordSilent = false;
        _userId = null;
        _userName = null;
        _userAvatar = null;
        _autoHostNextAt = DateTime.MinValue;
        _nextLobbyAt = DateTime.MinValue;
        _auth.SignOut();
        if (message != null) _message = message;
        Publish();
    }

    private void BeginConfigFetch()
    {
        _configFetching = true;
        var ct = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var info = await RelayApi.DiscordConfig(ct).ConfigureAwait(false);
                Post(() => OnConfig(info));
            }
            catch (OperationCanceledException) { Post(() => { _configFetching = false; }); }
            catch (Exception ex) { Post(() => OnConfigFailed(ex)); }
        });
    }

    private void OnConfig(DiscordConfigInfo info)
    {
        _configFetching = false;
        bool wasConfigured = _configured;
        string? oldClient = _config.ClientId;
        _configLoaded = true;
        _relayOffline = false;
        _configured = info.Configured;
        _config = info;
        _botReady = info.Configured && info.BotReady;
        var now = DateTime.UtcNow;
        if (!info.Configured)
        {
            _nextConfigAt = now.AddSeconds(30);
            _lobby = null;
            _lobbySig = "";
            _lobbyStreamsSig = "";
            _botReady = false;
            Publish();
            return;
        }
        if (oldClient != null && oldClient != info.ClientId)
        {
            SignOutInternal("The relay's Discord application changed. Sign in again.");
            _config = info;
            _configured = true;
            _nextConfigAt = info.BotReady ? DateTime.UtcNow.AddSeconds(60) : DateTime.UtcNow.AddSeconds(15);
            Publish();
            return;
        }
        if (!_signedIn && _auth.SignedIn)
        {
            _signedIn = true;
            _nextLobbyAt = DateTime.MinValue;
        }
        _nextConfigAt = info.BotReady ? DateTime.UtcNow.AddSeconds(60) : now.AddSeconds(15);
        if ((!wasConfigured || oldClient != info.ClientId) && _signedIn) _nextLobbyAt = DateTime.MinValue;
        Publish();
    }

    private void OnConfigFailed(Exception ex)
    {
        _configFetching = false;
        _nextConfigAt = DateTime.UtcNow.AddSeconds(_configured ? 30 : 15);
        _relayOffline = true;
        Publish();
    }

    private void BeginLobbyPoll()
    {
        string? clientId = _config.ClientId;
        if (clientId == null || !_signedIn)
        {
            _nextLobbyAt = DateTime.UtcNow.AddSeconds(2);
            return;
        }
        _lobbyPolling = true;
        int gen = ++_lobbyPollGen;
        var ct = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                string? token = await _auth.ValidAccessTokenAsync(clientId, ct).ConfigureAwait(false);
                if (token == null)
                {
                    Post(() => OnTokenMissing(gen));
                    return;
                }
                LobbyResult result;
                try
                {
                    result = await RelayApi.Lobby(token, ct).ConfigureAwait(false);
                }
                catch (RelayException ex) when (ex.Status == 401)
                {
                    token = await _auth.RefreshAsync(clientId, ct).ConfigureAwait(false);
                    if (token == null)
                    {
                        Post(() => OnTokenMissing(gen));
                        return;
                    }
                    try
                    {
                        result = await RelayApi.Lobby(token, ct).ConfigureAwait(false);
                    }
                    catch (RelayException retry) when (retry.Status == 401)
                    {
                        // The refreshed token was rejected too: require a fresh sign-in.
                        Post(() => OnTokenMissing(gen));
                        return;
                    }
                }
                Post(() => OnLobby(gen, result));
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                Post(() => OnLobbyFailed(gen, new RelayException(0, "timeout", "Voice refresh timed out.")));
            }
            catch (OperationCanceledException) { }
            catch (RelayException ex) { Post(() => OnLobbyFailed(gen, ex)); }
            catch (Exception ex) { Post(() => OnLobbyFailed(gen, new RelayException(0, "error", ex.Message))); }
        });
    }

    private void OnTokenMissing(int gen)
    {
        if (gen != _lobbyPollGen) return;
        _lobbyPolling = false;
        SignOutInternal("Discord sign-in expired. Sign in again.");
    }

    private void OnLobby(int gen, LobbyResult result)
    {
        if (gen != _lobbyPollGen) return;
        _lobbyPolling = false;
        if (!_signedIn) return;
        var now = DateTime.UtcNow;
        if (!result.Configured)
        {
            _configured = false;
            _botReady = false;
            _lobby = null;
            _lobbySig = "";
            _lobbyStreamsSig = "";
            _nextConfigAt = now.AddSeconds(30);
            _nextLobbyAt = now.AddSeconds(30);
            Publish();
            return;
        }
        bool recovering = _lobbyError != null;
        if (recovering) Install.Log("Voice channel check works again.");
        _relayOffline = _discordSilent = false;
        _lobbyError = null;
        _lobbyErrorShown = null;
        bool dirty = recovering || _botReady != result.BotReady || _userId != result.UserId || _userName != result.UserName || _userAvatar != result.AvatarUrl;
        _userAvatar = result.AvatarUrl;
        _botReady = result.BotReady;
        _hostGrant = result.HostGrant;
        _viewerGrant = result.ViewerGrant;
        if (!string.IsNullOrEmpty(result.UserId) && _userId != null && result.UserId != _userId)
        {
            ForgetWatch();
            _lobby = null;
            _lobbySig = "";
            _lobbyStreamsSig = "";
            dirty = true;
        }
        if (!string.IsNullOrEmpty(result.UserId)) _userId = result.UserId;
        if (!string.IsNullOrEmpty(result.UserName)) _userName = result.UserName;
        var lobby = result.BotReady && _viewerGrant != null ? result.Lobby : null;
        if (result.Lobby != null && _viewerGrant == null)
        {
            _lobbyError = "The relay needs the secure lobby update. Use a manual lobby code.";
            dirty = true;
        }
        if (lobby != null)
        {
            // Older relays include every Discord stream, including anonymous placeholders.
            lobby = lobby with { Streams = lobby.Streams.Where(s =>
                s.UserId == _userId || !string.IsNullOrWhiteSpace(s.Handle)).ToList() };
        }
        // Discord rotates the bot's connection now and then, and for a moment the relay cannot see who is in voice.
        // One empty answer does not mean you left. Ask again before letting go of the channel.
        if (lobby == null && _lobby != null && (!result.BotReady || !_lobbyMissing))
        {
            _lobbyMissing = result.BotReady;
            _nextLobbyAt = now.AddSeconds(result.BotReady ? 1 : 2);
            if (dirty) Publish();
            return;
        }
        _lobbyMissing = false;
        _lastLobbyOkAt = now;
        // Leaving voice ends the stream that automatic sharing was stopped for.
        if (lobby == null && result.BotReady) _autoHostPausedFor = "";
        string? channel = lobby == null ? null : lobby.GuildId + "/" + lobby.ChannelId;
        if (channel != null && channel != _watchChannel)
        {
            // A choice never carries over to people in another channel.
            ForgetWatch();
            _autoWatchPausedFor = "";
            _watchChannel = channel;
            if (_manualWatch == null) _focus = null;
        }
        string sig = LobbySignature(lobby);
        if (sig != _lobbySig)
        {
            _voiceKeys.Clear();
            _lobbySig = sig;
            _lobby = lobby;
            dirty = true;
        }
        foreach (string id in ChosenOwners())
            if (lobby?.Streams.FirstOrDefault(s => s.UserId == id) is LobbyStream chosen) _watchNames[id] = chosen.Name;
        string streamsSig = AutoStreamSignature();
        if (streamsSig != _lobbyStreamsSig)
        {
            _lobbyStreamsSig = streamsSig;
            if (_viewer == null && _manualWatch == null && _viewerNotice != null && _autoWatchPausedFor.Length == 0)
            {
                _viewerNotice = null;
                _viewerNoticeRetrying = false;
                dirty = true;
            }
        }
        _nextLobbyAt = now.AddSeconds(_waitingFor?.Ready == false ? 3 : 5);
        if (dirty) Publish();
    }

    private void OnLobbyFailed(int gen, RelayException ex)
    {
        if (gen != _lobbyPollGen) return;
        _lobbyPolling = false;
        if (!_signedIn) return;
        var now = DateTime.UtcNow;
        // The relay did answer. It only cannot find out from Discord who this is.
        _discordSilent = ex.Code == "discord_unavailable";
        _relayOffline = !_discordSilent && (ex.Status == 0 || ex.Status >= 500);
        string error = _relayOffline ? "Reconnecting to the LookHere relay…" : ex.Message;
        if (_lobbyError != error) Install.Log("Voice channel check failed: " + ex.Status + " " + ex.Code);
        _lobbyError = error;
        _nextLobbyAt = now.AddMilliseconds(ex.Code == "rate_limited" ? 6000 : 2500);
        if (_lobbyErrorShown != _lobbyError || _lobby == null) { _lobbyErrorShown = _lobbyError; Publish(); }
    }

    // ---------------------------------------------------------------------------------------------
    // Viewer sessions
    // ---------------------------------------------------------------------------------------------

    private void BeginViewerJoin(bool auto, string key, string? ownerId, string? streamName, string? code)
    {
        int gen = ++_viewerGen;
        var session = new ViewerSession
        {
            Auto = auto,
            DiscoveryKey = key,
            OwnerId = ownerId,
            StreamName = streamName,
            InviteCode = code,
            State = "joining"
        };
        _viewerDeadline = DateTime.MaxValue;
        _viewer = session;
        _codeError = null;
        _verifyBusy = false;
        if (!auto && _manualWatch != null) _manualWatch.LastError = null;
        Publish();
        string name = DisplayName();
        string? grant = auto ? _viewerGrant : null;
        // The relay accepts each grant once. A switch can preempt the join response.
        if (auto)
        {
            _viewerGrant = null;
            _nextLobbyAt = DateTime.MinValue;
        }
        Install.Log(auto ? "Viewer joining selected voice stream." : "Viewer joining manual lobby.");
        var ct = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var joined = await RelayApi.JoinSession(key, name, code, ct, grant).ConfigureAwait(false);
                Post(() => OnViewerJoined(gen, session, joined));
            }
            catch (OperationCanceledException) { }
            catch (RelayException ex) { Post(() => OnViewerJoinFailed(gen, session, ex)); }
            catch (Exception ex) { Post(() => OnViewerJoinFailed(gen, session, new RelayException(0, "error", ex.Message))); }
        });
    }

    private void OnViewerJoined(int gen, ViewerSession session, SessionJoined joined)
    {
        if (_viewer != session || _viewerGen != gen || session.Stopped) return;
        session.SessionId = joined.SessionId;
        session.ViewerToken = joined.ViewerToken;
        session.WsUrl = joined.WsUrl;
        session.Layer = ++_layerSeq;
        session.CanPoint = joined.CanPoint;
        session.CodeRequired = joined.CodeRequired;
        Install.Log("Viewer joined. Attaching overlay.");
        session.State = "connecting";
        session.Error = null;
        _codeError = null;
        if (!session.Auto && _manualWatch != null)
        {
            _manualWatch.Attempt = 0;
            _manualWatch.LastError = null;
        }
        if (session.Auto)
        {
            _viewerNotice = null;
            _viewerNoticeRetrying = false;
        }
        Publish();
    }

    private void OnViewerJoinFailed(int gen, ViewerSession session, RelayException ex)
    {
        if (_viewer != session || _viewerGen != gen) return;
        Install.Log($"Viewer join failed (HTTP {ex.Status}).");
        _viewer = null;
        session.Stopped = true;
        var now = DateTime.UtcNow;

        // The host has a new invite code. Go on watching without the remembered one, then ask for it.
        if (session.InviteCode != null && ex.Code is "invalid_code" or "too_many_attempts" && _viewerCodes.Remove(session.DiscoveryKey))
        {
            if (session.Auto) _nextLobbyAt = _nextAutoViewerAt = now;
            else if (_manualWatch != null) _manualWatch.NextJoinAt = now;
            Publish();
            return;
        }
        if (!session.Auto && _manualWatch != null)
        {
            _manualWatch.Attempt++;
            bool retry = ex.Status == 0 || ex.Status >= 500 || ex.Code is "session_not_found" or "rate_limited" or "server_busy";
            if (retry)
            {
                _manualWatch.LastError = ex.Code == "session_not_found" ? "Waiting for the stream to start…"
                    : ex.Code is "rate_limited" or "server_busy" ? "The relay is busy. Retrying…"
                    : "Cannot reach the LookHere relay. Retrying…";
                var delay = ex.Code == "rate_limited"
                    ? TimeSpan.FromSeconds(5)
                    : TimeSpan.FromMilliseconds(Math.Min(4000, 1200 * Math.Pow(2, Math.Min(_manualWatch.Attempt - 1, 3))));
                _manualWatch.NextJoinAt = now + delay;
            }
            else
            {
                _manualWatch = null;
                _viewerNotice = ex.Message;
                _viewerNoticeRetrying = false;
            }
            Publish();
            return;
        }

        if (ex.Code == "membership_required")
        {
            _nextLobbyAt = now;
            _viewerGrant = null;
            _nextAutoViewerAt = now.AddMilliseconds(750);
        }
        else if (ex.Code == "session_not_found")
        {
            _nextAutoViewerAt = now.AddMilliseconds(1500);
            // Keep the normal poll interval while waiting for the host.
        }
        else if (ex.Code is "rate_limited" or "server_busy" or "session_full")
        {
            _nextAutoViewerAt = now.AddSeconds(ex.Code == "session_full" ? 15 : 5);
            _viewerNotice = ex.Message;
            _viewerNoticeRetrying = ex.Code != "session_full";
        }
        else
        {
            bool transient = ex.Status == 0 || ex.Status >= 500;
            _nextAutoViewerAt = now.AddMilliseconds(transient ? 2500 : 5000);
            _viewerNotice = ex.Message;
            _viewerNoticeRetrying = transient;
        }
        Publish();
    }

    private static (bool Ready, bool Ended, bool? CanPoint, bool? CodeRequired) InspectViewerMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return default;
            string? type = root.TryGetProperty("t", out var tEl) && tEl.ValueKind == JsonValueKind.String ? tEl.GetString() : null;
            bool? canPoint = root.TryGetProperty("canPoint", out var cp) && (cp.ValueKind == JsonValueKind.True || cp.ValueKind == JsonValueKind.False) ? cp.GetBoolean() : null;
            bool? codeRequired = root.TryGetProperty("codeRequired", out var cr) && (cr.ValueKind == JsonValueKind.True || cr.ValueKind == JsonValueKind.False) ? cr.GetBoolean() : null;
            return (type == "ready", type == "end", canPoint, codeRequired);
        }
        catch (JsonException) { return default; }
    }

    private void OnViewerMessage(ViewerSession session, bool ready, bool ended, bool? canPoint, bool? codeRequired)
    {
        if (_viewer != session) return;
        if (ended) { HandleViewerLost(session); return; }
        bool changed = false;
        if (ready)
        {
            _viewerDeadline = DateTime.MaxValue;
            Install.Log(canPoint == true ? "Viewer ready for input." : "Viewer connected with view-only access.");
        }
        if (ready && session.State != "watching") { session.State = "watching"; session.Error = null; changed = true; }
        if (canPoint is bool cp && cp != session.CanPoint) { session.CanPoint = cp; changed = true; }
        if (codeRequired is bool cr && cr != session.CodeRequired)
        {
            session.CodeRequired = cr;
            if (!cr) _codeError = null;
            changed = true;
        }
        if (changed) Publish();
    }

    private void OnViewerSocketError(ViewerSession session)
    {
        if (_viewer != session) return;
        // The overlay reconnects by itself for as long as the relay keeps this viewer's place.
        if (session.State == "watching") { _viewerDeadline = DateTime.UtcNow.AddSeconds(15); session.State = "connecting"; Publish(); }
    }

    private void HandleViewerLost(ViewerSession session)
    {
        if (_viewer != session) return;
        Install.Log("Viewer connection lost. Scheduling rejoin.");
        _viewer = null;
        _viewerGen++;
        session.Stopped = true;
        _codeError = null;
        _verifyBusy = false;
        var now = DateTime.UtcNow;
        if (!session.Auto && _manualWatch != null)
        {
            _manualWatch.LastError = "Connection lost. Reconnecting…";
            _manualWatch.NextJoinAt = now.AddMilliseconds(900);
        }
        else if (session.Auto)
        {
            _nextLobbyAt = now;
            _nextAutoViewerAt = now.AddMilliseconds(700);
        }
        Publish();
    }

    private void StopViewerSession(ViewerSession session)
    {
        if (_viewer == session) _viewer = null;
        _viewerGen++;
        session.Stopped = true;
        _codeError = null;
        _verifyBusy = false;
    }

    public void UnwatchOwner(string userId) => Post(() =>
    {
        if (!_selectedOwners.Remove(userId)) return;
        _removedOwners.Add(userId);
        if (_preferredOwner == userId)
        {
            _focus = null;
            _preferredOwner = _selectedOwners.FirstOrDefault() ?? "";
            if (_viewer?.Auto == true) StopViewerSession(_viewer);
            _viewerNotice = null;
        }
        SaveWatch();
        Publish();
    });

    /// <summary>Watches a specific live stream from the voice lobby (or switches to it).</summary>
    public void WatchOwner(string userId) => Post(() =>
    {
        if (_lobby == null || _userId == null || Standalone.PickStream(_lobby, _userId, userId) is not LobbyStream stream) return;
        _nextLobbyAt = DateTime.MinValue;
        _removedOwners.Remove(userId);
        if (_watchMode == "monitor")
        {
            _selectedOwners.Add(userId);
            if (_preferredOwner.Length == 0 || _manualWatch != null)
            {
                _preferredOwner = userId;
                _focus = null;
            }
        }
        else
        {
            _preferredOwner = userId;
            _focus = null;
        }
        RememberWatch(stream);
        _autoWatchPausedFor = "";
        _viewerNotice = null;
        _viewerNoticeRetrying = false;
        _codeError = null;
        if (_manualWatch != null)
        {
            _manualWatch = null;
            if (_viewer != null && !_viewer.Auto) StopViewerSession(_viewer);
        }
        if (_viewer != null && _viewer.Auto && _viewer.OwnerId != _preferredOwner) StopViewerSession(_viewer);
        _nextAutoViewerAt = DateTime.MinValue;
        Publish();
    });

    /// <summary>Re-joins the watched stream with an invite code so the viewer can point.</summary>
    public void SubmitViewerCode(string code) => Post(() =>
    {
        string trimmed = (code ?? "").Trim();
        if (trimmed.Length == 0) return;
        var viewer = _viewer;
        if (viewer == null || viewer.SessionId.Length == 0)
        {
            _codeError = "Start watching first, then enter the invite code.";
            Publish();
            return;
        }
        if (viewer.Auto && _viewerGrant == null)
        {
            _codeError = "Refreshing voice access. Please try the code again.";
            _nextLobbyAt = DateTime.MinValue;
            Publish();
            return;
        }
        if (_verifyBusy) return;
        _verifyBusy = true;
        _codeError = null;
        int gen = _viewerGen;
        int submit = ++_codeSubmit;
        string key = viewer.DiscoveryKey;
        string? grant = viewer.Auto ? _viewerGrant : null;
        if (viewer.Auto) { _viewerGrant = null; _nextLobbyAt = DateTime.MinValue; }
        string name = DisplayName();
        var ct = _lifetime.Token;
        Publish();
        _ = Task.Run(async () =>
        {
            try
            {
                var joined = await RelayApi.JoinSession(key, name, trimmed, ct, grant).ConfigureAwait(false);
                Post(() => OnCodeVerified(gen, submit, viewer, trimmed, joined));
            }
            catch (OperationCanceledException) { }
            catch (RelayException ex) { Post(() => OnCodeFailed(gen, submit, ex)); }
            catch (Exception ex) { Post(() => OnCodeFailed(gen, submit, new RelayException(0, "error", ex.Message))); }
        });
    });

    private void OnCodeVerified(int gen, int submit, ViewerSession old, string code, SessionJoined joined)
    {
        if (submit != _codeSubmit) return;
        _verifyBusy = false;
        if (_viewer != old || _viewerGen != gen) { Publish(); return; }
        if (joined.CodeRequired)
        {
            _codeError = "Pointing is turned off for this stream.";
            Publish();
            return;
        }
        _viewerGen++;
        old.Stopped = true;
        _viewerCodes[old.DiscoveryKey] = code;
        var next = new ViewerSession
        {
            Auto = old.Auto,
            DiscoveryKey = old.DiscoveryKey,
            OwnerId = old.OwnerId,
            StreamName = old.StreamName,
            InviteCode = code,
            SessionId = joined.SessionId,
            ViewerToken = joined.ViewerToken,
            WsUrl = joined.WsUrl,
            Layer = ++_layerSeq,
            CanPoint = joined.CanPoint,
            CodeRequired = joined.CodeRequired,
            State = "connecting"
        };
        _viewer = next;
        _codeError = null;
        Publish();
    }

    private void OnCodeFailed(int gen, int submit, RelayException ex)
    {
        if (submit != _codeSubmit) return;
        _verifyBusy = false;
        var viewer = _viewer;
        if (viewer == null || _viewerGen != gen) { Publish(); return; }
        if (ex.Code == "session_not_found")
        {
            HandleViewerLost(viewer);
            return;
        }
        if (viewer.Auto) _nextLobbyAt = DateTime.MinValue;
        _codeError = ex.Code switch
        {
            "membership_required" => "Refreshing voice access. Please try the code again.",
            "invalid_code" => "Incorrect invite code.",
            "too_many_attempts" => "Too many incorrect codes. Wait a few minutes and try again.",
            _ => "Could not verify the code. Check the relay connection."
        };
        Publish();
    }
}
