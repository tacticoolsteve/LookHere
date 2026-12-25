using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;

namespace LookHere;

internal sealed class StandaloneSnapshot
{
    public bool SignedIn { get; init; }
    public string AccountName { get; init; } = "";
    public string? AccountAvatar { get; init; }
    public IReadOnlyList<ConnectedViewer> IncomingViewers { get; init; } = [];
    public bool Configured { get; init; }
    public string RelayStatus { get; init; } = "Checking relay";
    public bool BotReady { get; init; }
    public bool SigningIn { get; init; }
    public string LobbyText { get; init; } = "";
    public string LobbyHint { get; init; } = "";
    public bool InLobby { get; init; }
    public bool SelfStreaming { get; init; }
    public IReadOnlyList<LobbyStream> OtherStreams { get; init; } = [];
    public bool AutoLobby { get; init; }
    public bool PluginActive { get; init; }
    public bool CanAutoHost { get; init; }
    public bool AutoHostPaused { get; init; }
    public bool CanAutoWatch { get; init; }
    public bool AutoWatchPaused { get; init; }
    public string HostStatus { get; init; } = "idle";
    public string? HostError { get; init; }
    public bool HostActive { get; init; }
    public bool HostConnected { get; init; }
    public string HostMode { get; init; } = "";
    public string HostLobbyCode { get; init; } = "";
    public string HostLobbyName { get; init; } = "";
    public string InviteCode { get; init; } = "";
    public int ViewerCount => IncomingViewers.Count;
    public int PointingCount { get; init; }
    public bool InviteOnly { get; init; }
    public bool ViewerActive { get; init; }
    public bool ViewerWatching { get; init; }
    public string ViewerStatus { get; init; } = "idle";
    public string? ViewerError { get; init; }
    public string ViewerMode { get; init; } = "";
    public string WatchingName { get; init; } = "";
    public string[] SelectedOwners { get; init; } = [];
    /// <summary>The chosen friend, while their stream or the relay is away. Watching resumes by itself.</summary>
    public string? WaitingFor { get; init; }
    public string? WatchingOwnerId { get; init; }
    public bool CodeRequired { get; init; }
    public bool CanPoint { get; init; }
    public bool VerifyingCode { get; init; }
    public bool OverlayRunning { get; init; }
    public string? Message { get; init; }
    public string ShareMode { get; init; } = "monitor";
    public int ShareMonitor { get; init; } = 1;
    public string ShareTitle { get; init; } = "";
    public Area? ShareRegion { get; init; }
    public string WatchMode { get; init; } = "monitor";
    public int WatchMonitor { get; init; } = 1;
    public Area? WatchRegion { get; init; }
}

/// <summary>One active (or starting) hosted session: either matched from the Discord voice lobby or a manual lobby code.</summary>
internal sealed class HostSession
{
    public string Mode = "auto"; // "auto" (Discord lobby) or "manual" (lobby code)
    public string DiscoveryKey = "";
    public string? OwnerId;
    public string SessionId = "", HostToken = "", OverlayToken = "", JoinCode = "", WsUrl = "";
    public int Layer; // Names this session's overlay layer in status lines.
    public string State = "idle"; // starting, connecting, connected, reconnecting
    public string? Error;
    public bool InviteOnly;
    public int CreateAttempt;
    public DateTime NextCreateAt = DateTime.MinValue;
    public bool NeedsCreate;
    public bool ForceAspect = true;
    public double LastAspect = -1;
    public readonly Dictionary<string, ConnectedViewer> Viewers = new(StringComparer.Ordinal);
    public int PointingCount;
    public volatile bool Stopped;
    public volatile HostWire? Wire;
}

/// <summary>Serializes host socket writes (auth, config, meta, clear, end).</summary>
internal sealed class HostWire
{
    private readonly ClientWebSocket _socket;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public HostWire(ClientWebSocket socket) { _socket = socket; }

    public async Task<bool> SendAsync(string json, CancellationToken ct = default)
    {
        try { await _gate.WaitAsync(ct).ConfigureAwait(false); }
        catch { return false; }
        try
        {
            if (_socket.State != WebSocketState.Open) return false;
            await _socket.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, ct).ConfigureAwait(false);
            return true;
        }
        catch { return false; }
        finally { try { _gate.Release(); } catch (ObjectDisposedException) { } }
    }

    public void Abort()
    {
        try { _socket.Abort(); } catch { }
    }

    public void EndAndClose()
    {
        _ = Task.Run(async () =>
        {
            await SendAsync("{\"t\":\"end\"}").ConfigureAwait(false);
            await Task.Delay(120).ConfigureAwait(false);
            Abort();
        });
    }
}

/// <summary>One viewer session: a pending join or an active relay viewer connection.</summary>
internal sealed class ViewerSession
{
    public bool Auto;
    public string DiscoveryKey = "";
    public string? OwnerId;
    public string? StreamName;
    public string SessionId = "", ViewerToken = "", WsUrl = "";
    public int Layer;
    public bool CanPoint, CodeRequired;
    public string State = "joining"; // joining, connecting, watching
    public string? Error;
    public string? InviteCode;
    public volatile bool Stopped;
}

internal sealed class WatchIntent
{
    public string Key = "";
    public string Label = "";
    public DateTime NextJoinAt = DateTime.MinValue;
    public string? LastError;
    public string? FocusName;
    public int Attempt;
}

/// <summary>
/// Owns the standalone state machine: Discord sign-in, voice lobby polling, automatic or manual hosting,
/// automatic or manual watching, and the lifetime of the single overlay child process.
/// All state is changed on one background loop; UI commands and task results enter through Post().
/// </summary>
internal sealed partial class StandaloneManager : IDisposable
{
    private readonly JsonObject _prefs;
    private readonly Action _savePrefs;
    private readonly DiscordAuth _auth = new();
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly SemaphoreSlim _wake = new(0);
    private readonly CancellationTokenSource _lifetime = new();
    private int _wakePending;
    private Task? _loop;
    private volatile StandaloneSnapshot _snapshot = new();

    public StandaloneSnapshot Snapshot => _snapshot;
    public event Action? Changed;

    // Standalone preferences, copied from launcher.json and written back through the shared prefs object.
    private bool _autoLobby = true;
    private readonly HashSet<string> _selectedOwners = new(StringComparer.Ordinal);
    private string _preferredOwner = "";
    // A choice belongs to the channel it was made in and outlives short interruptions there. A fixed region
    // cannot tell whose video it shows, so it waits less for a friend to come back.
    private static readonly TimeSpan WatchMemory = TimeSpan.FromMinutes(30), RegionWatchMemory = TimeSpan.FromMinutes(2);
    private readonly Dictionary<string, string> _watchNames = new(StringComparer.Ordinal);
    /// <summary>Friends you removed. They are not watched again by themselves while you stay in this channel.</summary>
    private readonly HashSet<string> _removedOwners = new(StringComparer.Ordinal);
    private string _watchChannel = "", _watchSaved = "";
    private DateTime _watchSeenAt = DateTime.MinValue, _watchSavedAt = DateTime.MinValue;
    private bool _inviteOnly;
    private string _shareMode = "monitor";
    private int _shareMonitor = 1;
    private long _shareHwnd;
    private int _sharePid;
    private string _shareTitle = "";
    private Area? _shareRegion;
    private string _watchMode = "monitor";
    private FocusedTile? _focus;
    private static readonly TimeSpan FocusGrace = TimeSpan.FromSeconds(2);
    private DateTime _focusMissingSince = DateTime.MaxValue;
    private string _focusMissingWhy = "";

    /// <summary>Reports the enlarged Discord video, or why none was found. A missed reading does not interrupt watching.</summary>
    public void SetFocus(FocusedTile? tile, string why = "") => Post(() =>
    {
        if (tile == null && _focus != null)
        {
            // Supervise lets go of the video if it stays away.
            if (_focusMissingSince == DateTime.MaxValue) _focusMissingSince = DateTime.UtcNow;
            _focusMissingWhy = why;
            return;
        }
        _focusMissingSince = DateTime.MaxValue;
        if (_watchMode == "monitor" && tile != null)
        {
            var screen = MonitorArea(_watchMonitor);
            var b = tile.Bounds;
            if (b.X < screen.X || b.Y < screen.Y || b.Right > screen.Right || b.Bottom > screen.Bottom)
                tile = null;
            else if (_manualWatch == null)
            {
                var owner = _lobby != null && _userId != null ? tile.Match(_lobby, _userId)?.UserId : null;
                if (owner == null || !_selectedOwners.Contains(owner)) tile = null;
                else _preferredOwner = owner;
            }
        }
        if (_manualWatch != null && tile != null)
        {
            _manualWatch.FocusName ??= tile.Name;
            if (_manualWatch.FocusName != tile.Name) tile = null;
        }
        if (_focus == tile) return;
        _focus = tile;
        Publish();
    });
    private int _watchMonitor = 1;
    private Area? _watchRegion;

    // Discord state (loop thread).
    private DiscordConfigInfo _config = new(false, null, false);
    private bool _configured, _botReady, _configLoaded, _configFetching;
    private DateTime _nextConfigAt = DateTime.MinValue;
    private bool _signedIn, _signingIn;
    private int _authEpoch;
    private string? _userId, _userName, _userAvatar;
    private LobbyInfo? _lobby;
    private string _lobbySig = "";
    private string _lobbyStreamsSig = "";
    private string? _lobbyError;
    private string? _lobbyErrorShown;
    private bool _relayOffline;
    private bool _discordSilent;
    private bool _lobbyPolling, _lobbyMissing;
    private string? _hostGrant, _viewerGrant;
    private DateTime _nextLobbyAt = DateTime.MinValue;
    private DateTime _lastLobbyOkAt = DateTime.MinValue;
    private static readonly TimeSpan LobbyMemory = TimeSpan.FromSeconds(60);

    // Host state (loop thread).
    private HostSession? _host;
    private int _hostGen;
    private bool _manualHost;
    private string _manualHostCode = "";
    private string _manualHostKey = "";
    private DateTime _autoHostNextAt = DateTime.MinValue;
    private string _autoHostPausedFor = "";
    private string? _autoHostError;
    private string _autoHostErrorFor = "";
    // Friends keep the invite code they already have when sharing is interrupted for a moment.
    private (string Key, string Code, DateTime Until) _keptInvite;
    private bool _suspended;

    // Viewer state (loop thread).
    private ViewerSession? _viewer;
    private int _viewerGen;
    private WatchIntent? _manualWatch;
    private LobbyStream? _waitingFor;
    private DateTime _viewerDeadline = DateTime.MaxValue;
    private bool HasWatchArea => _watchMode == "region" ? _watchRegion != null : _focus != null;
    private DateTime _nextAutoViewerAt = DateTime.MinValue;
    private string _autoWatchPausedFor = "";
    private string? _viewerNotice;
    private bool _viewerNoticeRetrying;
    private string? _codeError;
    private bool _verifyBusy;
    // Invite codes that worked, by stream, so a reconnect does not ask for them again. Never written to disk.
    private readonly Dictionary<string, string> _viewerCodes = new(StringComparer.Ordinal);

    private string? _message;
    private bool _pluginActiveCached;
    private DateTime _pluginCheckedAt = DateTime.MinValue;

    // Overlay state (loop thread, Overlay file).
    private Process? _overlayProcess;
    private Process? _overlayStopping;
    private OverlayPlan _overlaySent = OverlayPlan.None;
    private OverlayPlan _overlayDesired = OverlayPlan.None;
    private Task _overlayWrite = Task.CompletedTask;
    private DateTime _overlayWriteAt;
    private int _layerSeq;
    private bool _overlayDirty = true;
    private DateTime _overlayNextStartAt = DateTime.MinValue;

    public StandaloneManager(JsonObject prefs, Action savePrefs)
    {
        _prefs = prefs;
        _savePrefs = savePrefs;
        lock (prefs)
        {
            _autoLobby = PrefBool(prefs, "autoLobby", true);

            _inviteOnly = PrefBool(prefs, "hostInviteOnly", false);
            _shareMode = PrefMode(prefs, "shareMode", "monitor");
            _shareMonitor = Math.Clamp(PrefInt(prefs, "shareMonitor", 1), 1, 16);
            _shareHwnd = PrefLong(prefs, "shareHwnd", 0);
            _sharePid = PrefInt(prefs, "sharePid", 0);
            _shareTitle = PrefString(prefs, "shareTitle", "");
            _shareRegion = Area.FromJson(prefs["shareRegion"]);
            _watchMode = PrefString(prefs, "watchMode", "monitor");
            _watchMonitor = Math.Clamp(PrefInt(prefs, "watchMonitor", 1), 1, 16);
            _watchRegion = Area.FromJson(prefs["watchRegion"]);
            RestoreWatch(prefs["watching"]);
        }
    }

    public void Start()
    {
        if (_loop != null) return;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        _signedIn = _auth.SignedIn;
        Publish();
        _loop = Task.Run(() => LoopAsync(_lifetime.Token));
    }

    // Shared monitors can change size or place while a stream runs, for example when a game starts.
    private void OnDisplayChanged(object? sender, EventArgs e) => Post(Publish);

    public void Dispose()
    {
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        try { _lifetime.Cancel(); } catch { }
        Post(() => { });
        try { _loop?.Wait(2500); } catch { }
        _lifetime.Dispose();
    }

    private static bool PrefBool(JsonObject prefs, string key, bool fallback)
    {
        try { return prefs[key]?.GetValue<bool>() ?? fallback; } catch { return fallback; }
    }

    private static int PrefInt(JsonObject prefs, string key, int fallback)
    {
        try { return prefs[key]?.GetValue<int>() ?? fallback; } catch { return fallback; }
    }

    private static long PrefLong(JsonObject prefs, string key, long fallback)
    {
        try { return prefs[key]?.GetValue<long>() ?? fallback; } catch { return fallback; }
    }

    private static string PrefString(JsonObject prefs, string key, string fallback)
    {
        try { return prefs[key]?.ToString() ?? fallback; } catch { return fallback; }
    }

    private static string PrefMode(JsonObject prefs, string key, string fallback)
    {
        string value = PrefString(prefs, key, fallback);
        return value is "monitor" or "window" or "region" ? value : fallback;
    }

    private void Post(Action action)
    {
        _queue.Enqueue(action);
        if (Interlocked.Exchange(ref _wakePending, 1) == 0)
        {
            try { _wake.Release(); } catch (ObjectDisposedException) { } catch (SemaphoreFullException) { }
        }
    }

    private void Publish()
    {
        _overlayDirty = true;
        var snapshot = BuildSnapshot();
        _snapshot = snapshot;
        try { Changed?.Invoke(); } catch (Exception ex) { Install.Log("Standalone listener failed: " + ex.Message); }
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Interlocked.Exchange(ref _wakePending, 0);
                while (_queue.TryDequeue(out var action))
                {
                    try { action(); } catch (Exception ex) { Install.Log("Standalone command failed: " + ex); }
                }
                try { Supervise(DateTime.UtcNow); } catch (Exception ex) { Install.Log("Standalone supervise failed: " + ex); }
                if (ct.IsCancellationRequested) break;
                try { await _wake.WaitAsync(250, ct).ConfigureAwait(false); } catch (OperationCanceledException) { break; }
            }
        }
        finally
        {
            await CleanupAsync().ConfigureAwait(false);
        }
    }

    // Only retain keys for the current lobby snapshot.
    private readonly Dictionary<string, string> _voiceKeys = new(StringComparer.Ordinal);
    private string VoiceKey(LobbyInfo lobby, string owner)
    {
        if (!_voiceKeys.TryGetValue(owner, out var key))
            _voiceKeys[owner] = key = "vc1_" + Standalone.DiscoveryKey(lobby.GuildId, lobby.ChannelId, owner);
        return key;
    }

    private void Supervise(DateTime now)
    {
        if (_suspended) return;
        bool dirty = false;

        // Pause markers only apply while the same lobby/stream situation continues. An outage does not end it.
        string hostSig = _autoHostPausedFor.Length > 0 || _autoHostError != null ? HostSignature() : "";
        if (_lobby != null && _autoHostPausedFor.Length > 0 && _autoHostPausedFor != hostSig) _autoHostPausedFor = "";

        if (_focus != null && now - _focusMissingSince > FocusGrace)
        {
            _focus = null;
            _focusMissingSince = DateTime.MaxValue;
            dirty = true;
            if (_viewer != null) Install.Log("Viewer paused. Discord video not found" + (_focusMissingWhy.Length > 0 ? " (" + _focusMissingWhy + ")." : "."));
        }

        dirty |= WatchNewStreams();
        if (_lobby != null && (_removedOwners.Count > 0 || _autoWatchPausedFor.Length > 0 || ChosenOwners().Any(id => Standalone.IsStreaming(_lobby, id))))
        {
            _watchSeenAt = now;
            SaveWatch();
        }
        if (!_autoLobby || _pluginActiveCached || now - _watchSeenAt > (_watchMode == "region" ? RegionWatchMemory : WatchMemory))
        {
            ForgetWatch();
            _autoWatchPausedFor = "";
        }
        else if (_lobby != null && _watchMode == "monitor" && _manualWatch == null)
        {
            if (!_selectedOwners.Contains(_preferredOwner) || !Standalone.IsStreaming(_lobby, _preferredOwner))
            {
                // Point at another chosen friend who is live. Otherwise keep waiting for this one.
                string next = _selectedOwners.Where(id => Standalone.IsStreaming(_lobby, id))
                        .OrderBy(id => Standalone.PickStream(_lobby, _userId ?? "", id)?.Ready == false).FirstOrDefault()
                    ?? (_selectedOwners.Contains(_preferredOwner) ? _preferredOwner : _selectedOwners.FirstOrDefault() ?? "");
                if (next != _preferredOwner)
                {
                    _preferredOwner = next;
                    _focus = null;
                    dirty = true;
                }
            }
            if (_focus != null && (_userId == null || _focus.Match(_lobby, _userId)?.UserId != _preferredOwner))
            {
                _focus = null;
                dirty = true;
            }
        }
        if (_autoHostError != null && _autoHostErrorFor != hostSig) { _autoHostError = null; _autoHostErrorFor = ""; }

        if ((now - _pluginCheckedAt).TotalMilliseconds > 3000)
        {
            _pluginCheckedAt = now;
            bool plugin = PluginActive();
            if (plugin != _pluginActiveCached) { _pluginActiveCached = plugin; dirty = true; }
        }
        bool pluginActive = _pluginActiveCached;

        // Drop a lobby that has not refreshed for a while so stale streams are not followed. A short outage resumes
        // the same sessions, and a live connection means the relay still vouches for this channel.
        bool vouched = _host is { Mode: "auto", State: "connected" } || _viewer is { Auto: true, State: "watching" };
        if (_lobby != null && !vouched && now - _lastLobbyOkAt > LobbyMemory)
        {
            _lobby = null;
            _lobbySig = "";
            dirty = true;
        }

        if (!_configFetching && now >= _nextConfigAt)
        {
            _nextConfigAt = DateTime.MaxValue;
            BeginConfigFetch();
        }
        if (_signedIn && _configured && !_lobbyPolling && now >= _nextLobbyAt)
        {
            _nextLobbyAt = DateTime.MaxValue;
            BeginLobbyPoll();
        }

        // ---- Automatic hosting from the Discord voice lobby ----
        if (!_manualHost)
        {
            string? desiredKey = null;
            string? ownerId = null;
            if (_autoLobby && !pluginActive && _lobby != null && _userId != null && _autoHostPausedFor.Length == 0)
            {
                if (Standalone.IsStreaming(_lobby, _userId))
                {
                    desiredKey = VoiceKey(_lobby, _userId);
                    ownerId = _userId;
                }
            }
            if (_host != null && _host.Mode == "auto" && (desiredKey == null || _host.DiscoveryKey != desiredKey))
            {
                RemoveHost(_host);
                dirty = true;
            }
            if (_host == null && desiredKey != null && now >= _autoHostNextAt)
            {
                _autoHostNextAt = DateTime.MinValue;
                StartHostInternal("auto", desiredKey, ownerId);
                dirty = true;
            }
        }
        // The relay accepts each voice check once, so an automatic host waits for a fresh one.
        if (_host != null && _host.NeedsCreate && now >= _host.NextCreateAt && (_host.Mode != "auto" || _hostGrant != null))
        {
            BeginHostCreate(_hostGen, _host);
            dirty = true;
        }

        // ---- Automatic or manual watching ----
        LobbyStream? pick = null;
        if (_autoLobby && !pluginActive && _lobby != null && _userId != null && _autoWatchPausedFor.Length == 0)
            pick = _watchMode == "focus" ? _focus?.Match(_lobby, _userId) : Standalone.PickStream(_lobby, _userId, _preferredOwner);

        if (_manualWatch != null) pick = null;
        if (_waitingFor != pick)
        {
            if (pick?.Ready == false && (_waitingFor?.Ready != false || _waitingFor.UserId != pick.UserId))
                Install.Log("Selected stream has no connected LookHere host on the relay.");
            _waitingFor = pick;
            _nextAutoViewerAt = now;
            dirty = true;
        }
        if (_viewer != null && now >= _viewerDeadline)
            HandleViewerLost(_viewer);
        if (_manualWatch == null)
        {
            if (_viewer != null && _viewer.Auto)
            {
                string? pickKey = pick != null ? VoiceKey(_lobby!, pick.UserId) : null;
                if (pick == null || _viewer.DiscoveryKey != pickKey)
                {
                    StopViewerSession(_viewer);
                    dirty = true;
                }
            }
            if (_viewer == null && pick != null && pick.Ready != false && _viewerGrant != null && HasWatchArea && now >= _nextAutoViewerAt)
            {
                string key = VoiceKey(_lobby!, pick.UserId);
                BeginViewerJoin(true, key, pick.UserId, pick.Name, _viewerCodes.GetValueOrDefault(key));
                dirty = true;
            }
        }
        else
        {
            if (_viewer != null && _viewer.Auto)
            {
                StopViewerSession(_viewer);
                dirty = true;
            }
            if (_viewer == null && HasWatchArea && now >= _manualWatch.NextJoinAt)
            {
                BeginViewerJoin(false, _manualWatch.Key, null, _manualWatch.Label, _viewerCodes.GetValueOrDefault(_manualWatch.Key));
                dirty = true;
            }
        }

        // ---- Stream aspect for viewers and overlays ----
        if (_host != null && _host.State == "connected" && _host.Wire != null)
        {
            double? aspect = ShareAspect();
            if (aspect is double a)
            {
                double rounded = Math.Round(a * 10000) / 10000;
                if (rounded >= 0.05 && rounded <= 20 && (_host.ForceAspect || Math.Abs(_host.LastAspect - rounded) > 0.00005))
                {
                    _host.LastAspect = rounded;
                    _host.ForceAspect = false;
                    HostSend(new JsonObject { ["t"] = "meta", ["aspect"] = rounded }.ToJsonString());
                }
            }
        }

        if (SyncOverlay(now)) dirty = true;
        if (dirty) Publish();
    }

    // ---------------------------------------------------------------------------------------------
    // UI commands
    // ---------------------------------------------------------------------------------------------

    /// <summary>Stores one standalone preference in launcher.json and applies it to running sessions.</summary>
    public void SetPref(string key, JsonNode? value)
    {
        var clone = value?.DeepClone();
        Post(() =>
        {
            switch (key)
            {
                case "autoLobby": _autoLobby = clone is JsonValue v && v.TryGetValue(out bool b) && b; break;
                case "hostInviteOnly":
                    _inviteOnly = clone is JsonValue iv && iv.TryGetValue(out bool io) && io;
                    if (_host != null)
                    {
                        _host.InviteOnly = _inviteOnly;
                        if (_host.State == "connected" && _host.Wire != null)
                            HostSend(new JsonObject { ["t"] = "config", ["access"] = _inviteOnly ? "code" : "open" }.ToJsonString());
                    }
                    break;
                case "shareMode": _shareMode = clone?.ToString() is "window" or "region" ? clone!.ToString() : "monitor"; break;
                case "shareMonitor": _shareMonitor = Math.Clamp(IntOf(clone, 1), 1, 16); break;
                case "shareHwnd": _shareHwnd = LongOf(clone, 0); break;
                case "sharePid": _sharePid = IntOf(clone, 0); break;
                case "shareTitle": _shareTitle = clone?.ToString() ?? ""; break;
                case "shareRegion": _shareRegion = Area.FromJson(clone); break;
                case "watchMode": ForgetWatch(); _autoWatchPausedFor = ""; _watchMode = clone?.ToString() switch { "region" => "region", "monitor" => "monitor", _ => "focus" }; _focus = null; break;
                case "watchMonitor": _focus = null; _watchMonitor = Math.Clamp(IntOf(clone, 1), 1, 16); break;
                case "watchRegion": _watchRegion = Area.FromJson(clone); break;
                default: return;
            }
            SavePref(key, clone);
            if (key == "autoLobby")
            {
                _nextLobbyAt = DateTime.MinValue;
                _autoHostNextAt = DateTime.MinValue;
                _nextAutoViewerAt = DateTime.MinValue;
            }
            Publish();
        });
    }

    private void SavePref(string key, JsonNode? value)
    {
        lock (_prefs) _prefs[key] = value?.DeepClone();
        try { _savePrefs(); } catch (Exception ex) { Install.Log("Saving preferences failed: " + ex.Message); }
    }

    private static int IntOf(JsonNode? node, int fallback)
    {
        try { return node is JsonValue v && v.TryGetValue(out int value) ? value : fallback; } catch { return fallback; }
    }

    private static long LongOf(JsonNode? node, long fallback)
    {
        try
        {
            if (node is not JsonValue v) return fallback;
            if (v.TryGetValue(out long l)) return l;
            if (v.TryGetValue(out int i)) return i;
            return fallback;
        }
        catch { return fallback; }
    }

    /// <summary>Re-reads display options for the overlay payload (hotkey, scale, dots, names).</summary>
    public void Refresh() => Post(() => Publish());

    public void SignIn() => Post(CommandSignIn);

    public void SignOut() => Post(() => SignOutInternal(null));

    public void RefreshLobby() => Post(() =>
    {
        if (!_configured || !_botReady) _nextConfigAt = DateTime.MinValue;
        if (_signedIn) _nextLobbyAt = DateTime.MinValue;
        Publish();
    });

    public void StartHostManual() => Post(() =>
    {
        if (_host != null) RemoveHost(_host);
        _manualHost = true;
        _manualHostCode = Standalone.NewLobbyCode();
        _manualHostKey = Standalone.NormalizeLobbyCode(_manualHostCode)!;
        _autoHostError = null;
        _message = null;
        StartHostInternal("manual", _manualHostKey, null);
        Publish();
    });

    public void StopHost() => Post(() =>
    {
        string sig = HostSignature();
        if (_host != null)
        {
            RemoveHost(_host);
            // A manual host stopped in a live voice lobby also pauses the automatic host for that stream.
            if (sig.Length > 0) _autoHostPausedFor = sig;
            _keptInvite = default;
        }
        if (_manualHost)
        {
            _manualHost = false;
            _manualHostCode = "";
            _manualHostKey = "";
        }
        _autoHostError = null;
        Publish();
    });

    /// <summary>Allows the automatic Discord lobby host to start again after the user stopped it.</summary>
    public void ResumeAutoHost() => Post(() =>
    {
        _autoHostPausedFor = "";
        _autoHostError = null;
        _autoHostNextAt = DateTime.MinValue;
        _message = null;
        Publish();
    });

    public void ClearPointers() => Post(() =>
    {
        if (_host == null || _host.State != "connected" || _host.Wire == null) return;
        HostSend("{\"t\":\"clear\"}");
        if (_host.PointingCount != 0) { _host.PointingCount = 0; Publish(); }
    });

    public void StartViewerManual(string code) => Post(() =>
    {
        string? key = Standalone.NormalizeLobbyCode(code);
        if (key == null)
        {
            _viewerNotice = "Enter a 16-character lobby code, like ABCD-EFGH-JKLM-NPQR.";
            _viewerNoticeRetrying = false;
            Publish();
            return;
        }
        if (_viewer != null) StopViewerSession(_viewer);
        _autoWatchPausedFor = "";
        _codeError = null;
        _viewerNotice = null;
        _message = null;
        _focus = null;
        ForgetWatch();
        _manualWatch = new WatchIntent { Key = key, Label = Standalone.FormatLobbyCode(key), NextJoinAt = DateTime.UtcNow };
        Publish();
    });

    public void StopViewer() => Post(() =>
    {
        string sig = AutoStreamSignature();
        var stopped = ChosenOwners().Concat(_lobby?.Streams.Select(s => s.UserId) ?? []).Concat(_removedOwners).ToArray();
        if (_viewer != null) StopViewerSession(_viewer);
        _manualWatch = null;
        _viewerNotice = null;
        _viewerNoticeRetrying = false;
        _codeError = null;
        _verifyBusy = false;
        ForgetWatch();
        // Nothing is watched by itself until the next Watch click or another channel.
        _autoWatchPausedFor = sig.Length > 0 ? sig : _watchMode == "focus" ? "" : _watchChannel;
        if (_watchMode != "focus" && _watchChannel.Length > 0)
        {
            _removedOwners.UnionWith(stopped);
            _watchSeenAt = DateTime.UtcNow;
            SaveWatch();
        }
        _focus = null;
        Publish();
    });

    /// <summary>Cycles to the next live stream in the voice lobby and remembers that choice.</summary>
    public void NextStream() => Post(() =>
    {
        if (_lobby == null || _userId == null)
        {
            _viewerNotice = "Join a Discord voice channel to switch streams.";
            _viewerNoticeRetrying = false;
            Publish();
            return;
        }
        var next = Standalone.NextStream(_lobby, _userId, _viewer?.OwnerId ?? _preferredOwner);
        if (next == null)
        {
            _viewerNotice = "No other live streams in this voice channel.";
            _viewerNoticeRetrying = false;
            Publish();
            return;
        }
        if (_watchMode == "monitor") _selectedOwners.Add(next.UserId);
        _removedOwners.Remove(next.UserId);
        _preferredOwner = next.UserId;
        RememberWatch(next);
        _focus = null;
        _autoWatchPausedFor = "";
        _viewerNotice = null;
        if (_viewer != null && _viewer.Auto) StopViewerSession(_viewer);
        _nextAutoViewerAt = DateTime.MinValue;
        Publish();
    });

    /// <summary>Clears paused or failed watching so automatic or manual watching starts again now.</summary>
    public void RetryViewer() => Post(() =>
    {
        if (_viewer != null) StopViewerSession(_viewer);
        _viewerGrant = null;
        _nextLobbyAt = DateTime.MinValue;
        if (_autoWatchPausedFor.Length > 0) _removedOwners.Clear();
        _autoWatchPausedFor = "";
        _viewerNotice = null;
        _viewerNoticeRetrying = false;
        _codeError = null;
        _nextAutoViewerAt = DateTime.MinValue;
        if (_manualWatch != null)
        {
            _manualWatch.NextJoinAt = DateTime.MinValue;
            _manualWatch.LastError = null;
        }
        Publish();
    });

    // ---------------------------------------------------------------------------------------------
    // Watch choice
    // ---------------------------------------------------------------------------------------------

    private IEnumerable<string> ChosenOwners() =>
        _watchMode == "monitor" ? _selectedOwners : _preferredOwner.Length > 0 ? [_preferredOwner] : [];

    /// <summary>
    /// Watches everyone who streams in your voice channel, except friends you removed. A fixed region shows only one
    /// video, so there it has to be clear whose it is.
    /// </summary>
    private bool WatchNewStreams()
    {
        if (!_autoLobby || _pluginActiveCached || _lobby == null || _userId == null || _manualWatch != null
            || _autoWatchPausedFor.Length > 0 || _watchMode == "focus") return false;
        var live = _lobby.Streams.Where(s => s.UserId != _userId && Standalone.IsStreaming(_lobby, s.UserId)).ToArray();
        if (_watchMode == "region")
        {
            if (_preferredOwner.Length > 0 || live.Length != 1 || _removedOwners.Contains(live[0].UserId)) return false;
            _preferredOwner = live[0].UserId;
            RememberWatch(live[0]);
            return true;
        }
        bool added = false;
        foreach (var stream in live)
        {
            if (_removedOwners.Contains(stream.UserId) || !_selectedOwners.Add(stream.UserId)) continue;
            RememberWatch(stream);
            added = true;
        }
        return added;
    }

    private void RememberWatch(LobbyStream stream)
    {
        _watchNames[stream.UserId] = stream.Name;
        _watchSeenAt = DateTime.UtcNow;
        SaveWatch();
    }

    private void ForgetWatch()
    {
        _selectedOwners.Clear();
        _removedOwners.Clear();
        _preferredOwner = "";
        _watchNames.Clear();
        SaveWatch();
    }

    /// <summary>
    /// Keeps the choice when LookHere restarts or updates. Stores account ids and the channel, no names.
    /// The saved time is renewed every minute while a chosen friend streams, so that a crash keeps the choice too.
    /// </summary>
    private void SaveWatch(bool closing = false)
    {
        var chosen = ChosenOwners().ToArray();
        bool nothing = chosen.Length == 0 && _removedOwners.Count == 0;
        string key = nothing ? "" : _watchChannel + "|" + string.Join(",", chosen) + "|" + string.Join(",", _removedOwners);
        bool renew = !nothing && (closing || _watchSeenAt - _watchSavedAt > TimeSpan.FromMinutes(1));
        if (key == _watchSaved && !renew) return;
        _watchSaved = key;
        _watchSavedAt = _watchSeenAt;
        JsonArray List(IEnumerable<string> ids) => new(ids.Select(id => (JsonNode)JsonValue.Create(id)!).ToArray());
        SavePref("watching", nothing ? null : new JsonObject
        {
            ["channel"] = _watchChannel,
            ["owners"] = List(chosen),
            ["removed"] = List(_removedOwners),
            ["at"] = new DateTimeOffset(_watchSeenAt, TimeSpan.Zero).ToUnixTimeMilliseconds()
        });
    }

    private void RestoreWatch(JsonNode? saved)
    {
        if (saved is not JsonObject || _watchMode == "focus"
            || saved["at"] is not JsonValue time || !time.TryGetValue(out long at)
            || saved["channel"] is not JsonValue place || !place.TryGetValue(out string? channel) || channel.Length == 0
            || saved["owners"] is not JsonArray list) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (at > now + 60000 || at < now - WatchMemory.TotalMilliseconds) return;
        static string[] Ids(JsonArray? ids) =>
            ids?.OfType<JsonValue>().Select(v => v.TryGetValue(out string? id) ? id : "").Where(id => id.Length > 0).ToArray() ?? [];
        var owners = Ids(list);
        _removedOwners.UnionWith(Ids(saved["removed"] as JsonArray));
        if (owners.Length == 0 && _removedOwners.Count == 0) return;
        // Only used if you are still in the same channel. OnLobby checks that before anything is watched.
        _watchChannel = channel;
        _watchSeenAt = _watchSavedAt = DateTimeOffset.FromUnixTimeMilliseconds(at).UtcDateTime;
        _preferredOwner = owners.FirstOrDefault() ?? "";
        if (_watchMode == "monitor") _selectedOwners.UnionWith(owners);
        _watchSaved = channel + "|" + string.Join(",", ChosenOwners()) + "|" + string.Join(",", _removedOwners);
    }

    // ---------------------------------------------------------------------------------------------
    // Snapshot
    // ---------------------------------------------------------------------------------------------

    private string DisplayName() => string.IsNullOrWhiteSpace(_userName) ? "Viewer" : _userName!.Trim();

    private bool SelfStreaming() => _lobby != null && _userId != null && Standalone.IsStreaming(_lobby, _userId);

    private string HostSignature()
    {
        if (_lobby == null || _userId == null) return "";
        return _lobby.GuildId + ":" + _lobby.ChannelId + ":" + _userId + ":" + (SelfStreaming() ? "1" : "0");
    }

    private string AutoStreamSignature()
    {
        if (_lobby == null || _userId == null) return "";
        return _lobby.GuildId + ":" + _lobby.ChannelId + "|" + string.Join(",", _lobby.Streams.Where(s => s.UserId != _userId).Select(s => s.UserId));
    }

    private static string LobbySignature(LobbyInfo? lobby)
    {
        if (lobby == null) return "";
        return lobby.GuildId + ":" + lobby.ChannelId
            + ":" + string.Join(",", lobby.Members.Select(m => m.Id + (m.Streaming ? "*" : "") + "=" + m.Name))
            + ":" + string.Join(",", lobby.Streams.Select(s => s.UserId + "=" + s.Name + "=" + s.Handle + "=" + s.Ready + "=" + s.AvatarUrl));
    }

    private static bool PluginActive()
    {
        try
        {
            if (!File.Exists(Install.Patcher)) return false;
            var discord = Discord.Detect();
            if (discord?.Managed != true) return false;
            string? installed = Install.VersionOf("plugin");
            if (installed == null || !Version.TryParse(installed, out var version) || version < new Version(0, 2, 0)) return false;
            return Install.LegacyOptions()["enabled"]?.GetValue<bool>() ?? false;
        }
        catch { return false; }
    }

    private StandaloneSnapshot BuildSnapshot()
    {
        var lobby = _lobby;
        bool selfStreaming = lobby != null && _userId != null && Standalone.IsStreaming(lobby, _userId);
        var otherStreams = lobby != null && _userId != null
            ? lobby.Streams.Where(s => s.UserId != _userId).ToList()
            : new List<LobbyStream>();

        string lobbyText, lobbyHint;
        if (!_configured)
        {
            lobbyText = _configLoaded ? "Discord lobbies are not set up on the relay" : "Checking the relay…";
            lobbyHint = _configLoaded ? "The relay has no Discord bot configured yet. Manual lobby codes below work without it." : "";
        }
        else if (!_signedIn)
        {
            lobbyText = _signingIn ? "Waiting for Discord sign-in in your browser…" : "Not signed in";
            lobbyHint = _signingIn ? "Finish signing in, then return to LookHere." : "Sign in with Discord to find your voice channel and match streams automatically.";
        }
        else if (lobby == null && _lobbyError != null)
        {
            lobbyText = _discordSilent ? "Waiting for Discord…" : "Connecting to the relay…";
            lobbyHint = _lobbyError;
        }
        else if (!_botReady && lobby == null)
        {
            lobbyText = "Discord bot is connecting…";
            lobbyHint = "The LookHere bot is not ready on the relay yet.";
        }
        else if (lobby == null)
        {
            lobbyText = "No voice channel detected";
            lobbyHint = "Join a voice channel in Discord and start a stream (Go Live).";
        }
        else if (!selfStreaming)
        {
            lobbyText = "Voice: " + Standalone.LobbyLabel(lobby);
            lobbyHint = otherStreams.Count > 0
                ? "Live now: " + string.Join(", ", otherStreams.Select(s => s.Name)) + ". Select a stream to point."
                : "Start a stream (Go Live) to share your screen with shared pointers.";
        }
        else
        {
            lobbyText = "Streaming in " + Standalone.LobbyLabel(lobby);
            lobbyHint = otherStreams.Count > 0
                ? "Also live here: " + string.Join(", ", otherStreams.Select(s => s.Name)) + "."
                : "Friends in this voice channel can watch and point when they open LookHere.";
        }
        if (lobby != null && !_botReady) lobbyHint = "The LookHere bot is reconnecting to Discord. Streams stay connected.";
        else if (lobby != null && _lobbyError != null) lobbyHint = _lobbyError;

        bool plugin = _pluginActiveCached;
        bool canAutoHost = _autoLobby && !plugin && selfStreaming;
        bool canAutoWatch = _autoLobby && !plugin && otherStreams.Count > 0;
        bool hostPaused = _autoHostPausedFor.Length > 0 && _autoHostPausedFor == HostSignature();
        bool watchPaused = _autoWatchPausedFor.Length > 0;

        var host = _host;
        var viewer = _viewer;
        string viewerStatus = "idle";
        bool viewerWatching = false;
        if (viewer != null)
        {
            viewerStatus = viewer.State;
            viewerWatching = viewer.SessionId.Length > 0 && viewer.ViewerToken.Length > 0;
        }
        else if (_manualWatch != null) viewerStatus = "reconnecting";
        else if (_viewerNotice != null) viewerStatus = _viewerNoticeRetrying ? "reconnecting" : "error";

        string? viewerError = viewer?.Error
            ?? (viewer != null ? _codeError : null)
            ?? _manualWatch?.LastError
            ?? _viewerNotice;

        // Outside a voice channel there is nothing to wait for, unless the relay or its bot is what went missing.
        bool chosenAway = _watchMode != "focus" && viewer == null && _waitingFor == null && _manualWatch == null && _signedIn
            && ChosenOwners().Any() && (lobby != null || _lobbyError != null || !_botReady);

        return new StandaloneSnapshot
        {
            SignedIn = _signedIn,
            AccountName = _signedIn ? DisplayName() : "",
            AccountAvatar = _signedIn ? _userAvatar : null,
            IncomingViewers = host?.State == "connected"
                ? host.Viewers.Values.DistinctBy(v => v.PresenceId ?? v.Id).ToArray() : [],
            Configured = _configured,
            RelayStatus = _relayOffline ? "Reconnecting" : _configLoaded ? "Relay online" : "Checking relay",
            BotReady = _botReady,
            SigningIn = _signingIn,
            LobbyText = lobbyText,
            LobbyHint = lobbyHint,
            InLobby = lobby != null,
            SelfStreaming = selfStreaming,
            OtherStreams = otherStreams,
            AutoLobby = _autoLobby,
            PluginActive = plugin,
            CanAutoHost = canAutoHost,
            AutoHostPaused = hostPaused,
            CanAutoWatch = canAutoWatch,
            AutoWatchPaused = watchPaused,
            HostStatus = host?.State == "connected" && !_hostOverlayReady ? "reconnecting" : host?.State ?? (_autoHostError != null && !_manualHost ? "error" : "idle"),
            HostError = host?.Error ?? (_manualHost ? null : _autoHostError),
            HostActive = host != null || _manualHost,
            HostConnected = host?.State == "connected",
            HostMode = host?.Mode ?? (_manualHost ? "manual" : ""),
            HostLobbyCode = _manualHost ? _manualHostCode : "",
            HostLobbyName = host != null && host.Mode == "auto" && lobby != null ? Standalone.LobbyLabel(lobby) : (_manualHost ? "Manual lobby code" : ""),
            InviteCode = host?.JoinCode ?? "",
            PointingCount = host?.PointingCount ?? 0,
            InviteOnly = _inviteOnly,
            ViewerActive = viewer != null || _manualWatch != null || _waitingFor != null,
            ViewerWatching = viewerWatching,
            ViewerStatus = (viewer != null || _waitingFor != null || _manualWatch != null) && !HasWatchArea ? "focus" : viewer == null && _waitingFor != null && _viewerNotice == null ? (_waitingFor.Ready == false ? "waiting" : "refreshing") : viewerStatus,
            ViewerError = viewerError,
            ViewerMode = _manualWatch != null ? "manual" : (viewer?.Auto == true || _waitingFor != null ? "auto" : ""),
            WatchingName = _waitingFor?.Name ?? viewer?.StreamName ?? _manualWatch?.Label ?? "",
            SelectedOwners = _selectedOwners.ToArray(),
            WaitingFor = chosenAway ? _watchNames.GetValueOrDefault(_preferredOwner, "your friend") : null,
            WatchingOwnerId = viewer?.OwnerId ?? _waitingFor?.UserId,
            CodeRequired = viewer?.CodeRequired ?? false,
            CanPoint = viewer?.CanPoint ?? false,
            VerifyingCode = _verifyBusy,
            OverlayRunning = OverlayRunningNow(),
            Message = _message ?? _codeError,
            ShareMode = _shareMode,
            ShareMonitor = _shareMonitor,
            ShareTitle = _shareMode == "window" && _shareHwnd != 0 ? _shareTitle : "",
            ShareRegion = _shareRegion,
            WatchMode = _watchMode,
            WatchMonitor = _watchMonitor,
            WatchRegion = _watchRegion
        };
    }

    private bool OverlayRunningNow()
    {
        var process = _overlayProcess;
        if (process == null) return false;
        try { return !process.HasExited; } catch { return false; }
    }
}
