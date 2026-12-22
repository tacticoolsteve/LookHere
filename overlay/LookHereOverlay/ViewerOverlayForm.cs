using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows.Forms;

namespace LookHereOverlay;

/// <summary>
/// Standalone viewer window. It draws other viewers' pointers over the watched stream picture and
/// turns the local mouse plus the hold-to-point key into normalized pointer frames for the relay.
/// The window is click-through, never takes focus and is excluded from screen capture, so sharing
/// your own screen at the same time never shows a friend's pointers to your viewers.
/// </summary>
internal sealed class ViewerOverlayForm : Form
{
    private const double PointerInterpolationMs = 25.0;
    private const double MotionEpsilon = 0.0004;
    private const int SendIntervalMs = 38;
    private const int DrawIntervalMs = 32;

    private const int RingTailMs = 250;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativeMethods.POINT point);
    [DllImport("user32.dll")]
    private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(NativeMethods.POINT point);
    [DllImport("user32.dll")]
    private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);

    private StartupPayload _payload;
    private ViewerLayer _viewer;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, ViewerInfo> _peers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PointerState> _pointers = new(StringComparer.Ordinal);
    private readonly List<PingState> _pings = new();
    private readonly DrawingState _drawing = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private bool _animating;
    private readonly System.Windows.Forms.Timer _inputTimer;
    private readonly SemaphoreSlim _sendGate = new(1, 1);

    private Rectangle _area;
    private Rectangle _bounds;
    private double? _aspect;
    private Rectangle _surface;
    private LayerBitmap? _bitmap;
    private Graphics? _canvas;
    private long _lastAnimMs;
    private bool _layerErrorLogged;
    private volatile bool _exitRequested;
    private volatile ClientWebSocket? _socket;
    private volatile bool _ready;
    private volatile bool _canPoint;
    private bool _codeRequired;
    private string _selfId = "";
    private System.Drawing.Color _selfColor = ColorUtil.Blurple;
    private double _cursorTimeoutMs = 2500;

    // Local pointing state (the relay never echoes our own pointer back to us).
    private readonly DrawPress _press = new();
    private bool _shown;
    private bool _paused;
    private bool _idle = true;
    private bool _suspended;
    private bool _relayDrawing;
    private long _drawSeq;
    private double _lastDrawX = -1;
    private double _lastDrawY = -1;
    private string _localStrokeKey = "";
    private bool _ringVisible;
    private bool _hasPending;
    private long _lastSendMs;
    private long _nextDrawMs;
    private long _ringExpiresAt;
    private long _pingSeq;
    private double _lastSentX = -1;
    private double _lastSentY = -1;
    private double _pendingX;
    private double _pendingY;
    private double _selfX;
    private double _selfY;

    // Foreground process cache for the Discord focus gate.
    private uint _focusPid;
    private bool _focusIsDiscord;
    private long _focusCheckedAt;

    public ViewerOverlayForm(StartupPayload payload)
    {
        _payload = payload;
        _viewer = payload.Viewer ?? throw new InvalidOperationException("Viewer payload is required.");
        _area = _viewer.Area;
        _aspect = _viewer.Aspect;
        _paused = _viewer.Paused;
        _bounds = CaptureArea.FitContent(_area, _aspect);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        Text = "LookHere Viewer Overlay";

        _inputTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _inputTimer.Tick += (_, _) =>
        {
            // Render the freshly sampled cursor and ink in the same frame.
            OnInputTick();
            if (_animating && !_exitRequested && IsHandleCreated) OnAnimationTick();
        };
    }

    internal int Layer => _viewer.Layer;
    internal string? CursorColor => _viewer.CursorColor;

    /// <summary>Follows the video to a new place, pauses with it or takes new options, on the same relay connection.</summary>
    internal void Apply(StartupPayload next)
    {
        _payload = next;
        _viewer = next.Viewer!;
        _area = _viewer.Area;
        _paused = _viewer.Paused;
        _bounds = CaptureArea.FitContent(_area, _aspect);
        if (!next.Drawing)
        {
            _drawing.Clear();
            StopLocalDrawing();
        }
        Draw();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= NativeMethods.WS_EX_LAYERED
                | NativeMethods.WS_EX_TRANSPARENT
                | NativeMethods.WS_EX_TOOLWINDOW
                | NativeMethods.WS_EX_NOACTIVATE;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation => true;

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        // The layered surface is drawn with UpdateLayeredWindow.
    }

    protected override void OnPaint(PaintEventArgs e)
    {
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        NativeMethods.RaiseTopmost(Handle);
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && !CaptureArea.SetWindowDisplayAffinity(Handle, 0x11))
            Log("Windows capture exclusion unavailable for the viewer overlay.");
        Draw();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        _inputTimer.Start();
        _ = Task.Run(() => RunSocketLoopAsync(_cts.Token));
        Log($"Viewer overlay started (area {_area}, watched session).");
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _exitRequested = true;
        RelayConnection.Leave(_socket);
        try { _cts.Cancel(); } catch { /* ignore */ }
        _animating = false;
        _inputTimer.Stop();
        _inputTimer.Dispose();
        _canvas?.Dispose();
        _bitmap?.Dispose();
        _canvas = null;
        _bitmap = null;
        base.OnFormClosed(e);
    }

    private static void Log(string message)
    {
        try
        {
            Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] [LookHereOverlay] {message}");
        }
        catch
        {
            // stderr can be unavailable when started without redirection.
        }
    }

    private void PostToUi(Action action)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            if (InvokeRequired) BeginInvoke(action);
            else action();
        }
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }
    }

    private void RequestExit()
    {
        _exitRequested = true;
        if (!IsDisposed) Close();
    }

    // ---------------------------------------------------------------------------------------------
    // Relay connection (role "viewer")
    // ---------------------------------------------------------------------------------------------

    private async Task RunSocketLoopAsync(CancellationToken ct)
    {
        var uri = new Uri(_viewer.WsUrl);
        int attempt = 0;

        while (!ct.IsCancellationRequested && !_exitRequested)
        {
            bool exitAfterClose = false;
            try
            {
                using var ws = new ClientWebSocket();
                ws.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
                ws.Options.KeepAliveTimeout = TimeSpan.FromSeconds(10);

                using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
                patience.CancelAfter(10000);

                await ws.ConnectAsync(uri, patience.Token).ConfigureAwait(false);
                var auth = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["t"] = "auth",
                    ["role"] = "viewer",
                    ["sessionId"] = _viewer.SessionId,
                    ["cursorColor"] = _viewer.CursorColor,
                    ["token"] = _viewer.ViewerToken,
                    ["alive"] = true
                });
                await ws.SendAsync(Encoding.UTF8.GetBytes(auth), WebSocketMessageType.Text, true, patience.Token).ConfigureAwait(false);
                _socket = ws;

                // The session ended or this viewer token was replaced. The launcher decides what next.
                void Closing(int code)
                {
                    if (code is not (4001 or 4004)) return;
                    exitAfterClose = true;
                    PostToUi(() =>
                    {
                        if (_exitRequested) return;
                        ReportStatus(JsonSerializer.Serialize(new { t = "end", canPoint = false, codeRequired = false }));
                        RequestExit();
                    });
                }

                bool gotReady = false;
                var buffer = new byte[16 * 1024];
                using var messageBuffer = new MemoryStream();

                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    WebSocketReceiveResult result;
                    try
                    {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), patience.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        Log(gotReady ? "Viewer relay went silent." : "Viewer relay did not answer in time.");
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        Closing(ws.CloseStatus.HasValue ? (int)ws.CloseStatus.Value : 0);
                        break;
                    }

                    messageBuffer.Write(buffer, 0, result.Count);
                    if (messageBuffer.Length > 64 * 1024)
                    {
                        messageBuffer.SetLength(0);
                        break;
                    }
                    if (!result.EndOfMessage) continue;

                    string json = Encoding.UTF8.GetString(messageBuffer.GetBuffer(), 0, (int)messageBuffer.Length);
                    messageBuffer.SetLength(0);

                    if (RelayConnection.IsClosing(json, out int closeCode, out _))
                    {
                        Closing(closeCode);
                        break;
                    }
                    if (json == RelayConnection.Alive)
                    {
                        patience.CancelAfter(RelayConnection.Silence);
                        await SendSerializedAsync(ws, Encoding.UTF8.GetBytes(json)).ConfigureAwait(false);
                        continue;
                    }

                    if (!gotReady)
                    {
                        bool isReady = false;
                        try
                        {
                            using var doc = JsonDocument.Parse(json);
                            isReady = doc.RootElement.TryGetProperty("t", out var tEl) && tEl.GetString() == "ready";
                        }
                        catch (JsonException) { }
                        if (isReady)
                        {
                            gotReady = true;
                            attempt = 0;
                            patience.CancelAfter(Timeout.InfiniteTimeSpan);
                        }
                    }

                    PostToUi(() => HandleMessage(json));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"Viewer relay connection error: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                _socket = null;
            }

            PostToUi(OnSocketDisconnected);
            if (exitAfterClose || _exitRequested || ct.IsCancellationRequested) break;

            attempt++;
            int delayMs = Math.Min(5000, 500 * (1 << Math.Min(attempt - 1, 4)));
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void ReportStatus(string line) => StatusPipe.Write(Layer, line);

    private void OnSocketDisconnected()
    {
        if (_exitRequested) return;
        ReportStatus("disconnected");
        _ready = false;
        _canPoint = false;
        _shown = false;
        _hasPending = false;
        _ringVisible = false;
        _lastSentX = -1;
        _lastSentY = -1;
        StopLocalDrawing();
        _drawing.Clear();
        _pointers.Clear();
        _pings.Clear();
        _animating = false;
        Draw();
    }

    private bool SendViewer(Dictionary<string, object?> message)
    {
        var socket = _socket;
        if (socket == null || socket.State != WebSocketState.Open) return false;
        var bytes = JsonSerializer.SerializeToUtf8Bytes(message);
        _ = SendSerializedAsync(socket, bytes);
        return true;
    }

    private async Task SendSerializedAsync(ClientWebSocket socket, byte[] bytes)
    {
        try
        {
            await _sendGate.WaitAsync(_cts.Token).ConfigureAwait(false);
            try
            {
                if (socket.State == WebSocketState.Open)
                    await socket.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true, _cts.Token).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }
        }
        catch
        {
            // The receive loop notices the broken socket and reconnects.
        }
    }

    // ---------------------------------------------------------------------------------------------
    // Relay messages
    // ---------------------------------------------------------------------------------------------

    private static ViewerInfo? ReadViewer(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object) return null;
        string? id = element.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id)) return null;
        string name = element.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String
            ? nameEl.GetString() ?? "Viewer"
            : "Viewer";
        name = SanitizeName(name);
        string? color = element.TryGetProperty("color", out var colorEl) && colorEl.ValueKind == JsonValueKind.String
            ? colorEl.GetString()
            : null;
        return new ViewerInfo { Id = id, Name = name, Color = ColorUtil.ParseHex(color) };
    }

    private static string SanitizeName(string name)
    {
        var builder = new StringBuilder(Math.Min(name.Length, 32));
        foreach (char ch in name)
        {
            if (char.IsControl(ch)) continue;
            builder.Append(ch);
            if (builder.Length >= 32) break;
        }
        var cleaned = builder.ToString().Trim();
        return cleaned.Length == 0 ? "Viewer" : cleaned;
    }

    private static bool ReadNormalized(JsonElement element, string name, out double value)
    {
        value = 0;
        if (!element.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number) return false;
        if (!el.TryGetDouble(out value)) return false;
        return double.IsFinite(value) && value >= 0 && value <= 1;
    }

    private static double? ReadAspect(JsonElement root)
    {
        if (!root.TryGetProperty("aspect", out var el) || el.ValueKind != JsonValueKind.Number) return null;
        if (!el.TryGetDouble(out double aspect)) return null;
        return aspect >= 0.05 && aspect <= 20 ? aspect : null;
    }

    private void HandleMessage(string json)
    {
        if (_exitRequested) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            string? type = root.TryGetProperty("t", out var typeEl) && typeEl.ValueKind == JsonValueKind.String ? typeEl.GetString() : null;

            if (type is "ready" or "state")
            {
                ReportStatus(JsonSerializer.Serialize(new {
                    t = type,
                    canPoint = root.TryGetProperty("canPoint", out var cp) && cp.ValueKind == JsonValueKind.True,
                    codeRequired = root.TryGetProperty("codeRequired", out var cr) && cr.ValueKind == JsonValueKind.True
                }));
            }
            switch (type)
            {
                case "ready":
                    HandleReady(root);
                    break;
                case "state":
                    bool couldPoint = _canPoint;
                    _canPoint = root.TryGetProperty("canPoint", out var canEl) && canEl.ValueKind == JsonValueKind.True;
                    // Permission is back, so a key that is still held may point again.
                    if (_canPoint && !couldPoint) _suspended = false;
                    _codeRequired = root.TryGetProperty("codeRequired", out var codeEl) && codeEl.ValueKind == JsonValueKind.True;
                    ReadConfig(root);
                    break;
                case "join":
                    if (root.TryGetProperty("viewer", out var viewerEl))
                    {
                        var viewer = ReadViewer(viewerEl);
                        if (viewer != null && viewer.Id != _selfId) _peers[viewer.Id] = viewer;
                    }
                    break;
                case "leave":
                    if (root.TryGetProperty("id", out var leaveIdEl) && leaveIdEl.ValueKind == JsonValueKind.String)
                    {
                        string? id = leaveIdEl.GetString();
                        if (!string.IsNullOrEmpty(id))
                        {
                            _peers.Remove(id);
                            _pointers.Remove(id);
                            _drawing.RemoveOwner(id);
                            RedrawStatic();
                        }
                    }
                    break;
                case "p":
                    HandlePointer(root);
                    break;
                case "d":
                    HandleDraw(root);
                    break;
                case "h":
                    if (root.TryGetProperty("id", out var hideIdEl) && hideIdEl.ValueKind == JsonValueKind.String)
                    {
                        string? id = hideIdEl.GetString();
                        if (!string.IsNullOrEmpty(id) && _pointers.Remove(id)) RedrawStatic();
                    }
                    break;
                case "ping":
                    HandlePing(root);
                    break;
                case "clear":
                    _pointers.Clear();
                    _pings.Clear();
                    _drawing.Clear();
                    StopLocalDrawing();
                    RedrawStatic();
                    break;
                case "meta":
                    SetAspect(ReadAspect(root));
                    break;
                case "deny":
                    // The relay refused the last frame (for example the pointer limit). Stop until the key is released.
                    _suspended = true;
                    _shown = false;
                    _hasPending = false;
                    _ringVisible = false;
                    _lastSentX = -1;
                    _lastSentY = -1;
                    StopLocalDrawing();
                    Draw();
                    break;
                default:
                    break;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed frames from the network.
        }
    }

    private void ReadConfig(JsonElement root)
    {
        if (root.TryGetProperty("cursorTimeoutMs", out var timeoutEl) && timeoutEl.ValueKind == JsonValueKind.Number
            && timeoutEl.TryGetDouble(out double timeout) && double.IsFinite(timeout))
        {
            _cursorTimeoutMs = Math.Clamp(timeout, 1000, 10000);
        }
    }

    private void HandleReady(JsonElement root)
    {
        _peers.Clear();
        _pointers.Clear();
        _pings.Clear();
        _drawing.Clear();
        StopLocalDrawing();

        if (root.TryGetProperty("self", out var selfEl))
        {
            var self = ReadViewer(selfEl);
            if (self != null)
            {
                _selfId = self.Id;
                _selfColor = self.Color;
            }
        }
        if (root.TryGetProperty("viewers", out var viewersEl) && viewersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var viewerEl in viewersEl.EnumerateArray())
            {
                var viewer = ReadViewer(viewerEl);
                if (viewer != null && viewer.Id != _selfId) _peers[viewer.Id] = viewer;
            }
        }
        if (root.TryGetProperty("pointers", out var pointersEl) && pointersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var pointerEl in pointersEl.EnumerateArray())
            {
                if (pointerEl.ValueKind != JsonValueKind.Object) continue;
                string? id = pointerEl.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
                if (string.IsNullOrEmpty(id) || id == _selfId) continue;
                if (!ReadNormalized(pointerEl, "x", out double x) || !ReadNormalized(pointerEl, "y", out double y)) continue;
                if (!_peers.ContainsKey(id)) _peers[id] = new ViewerInfo { Id = id };
                _pointers[id] = new PointerState { X = x, Y = y, TargetX = x, TargetY = y };
            }
        }

        _canPoint = root.TryGetProperty("canPoint", out var canEl) && canEl.ValueKind == JsonValueKind.True;
        _codeRequired = root.TryGetProperty("codeRequired", out var codeEl) && codeEl.ValueKind == JsonValueKind.True;
        // Older relays do not announce drawing and drop drawing frames, so keep plain pointing there.
        _relayDrawing = root.TryGetProperty("drawing", out var drawEl) && drawEl.ValueKind == JsonValueKind.True;
        ReadConfig(root);

        double? aspect = ReadAspect(root);
        if (aspect is double a) ApplyAspect(a);
        _suspended = false;
        _ready = true;
        RedrawStatic();
    }

    private void HandlePointer(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id) || id == _selfId) return;
        if (!ReadNormalized(root, "x", out double x) || !ReadNormalized(root, "y", out double y)) return;

        if (_pointers.TryGetValue(id, out var pointer))
        {
            pointer.TargetX = x;
            pointer.TargetY = y;
        }
        else
        {
            pointer = new PointerState { X = x, Y = y, TargetX = x, TargetY = y };
            _pointers[id] = pointer;
            if (!_peers.ContainsKey(id)) _peers[id] = new ViewerInfo { Id = id };
        }
        EnsureAnimation();
    }

    private void HandleDraw(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id) || id == _selfId) return;
        if (!root.TryGetProperty("s", out var sEl) || sEl.ValueKind != JsonValueKind.Number || !sEl.TryGetInt64(out long strokeId) || strokeId < 0) return;
        if (!ReadNormalized(root, "x", out double x) || !ReadNormalized(root, "y", out double y)) return;
        var color = _peers.TryGetValue(id, out var peer) ? peer.Color : ColorUtil.Blurple;
        if (root.TryGetProperty("c", out var colorEl) && colorEl.ValueKind == JsonValueKind.String)
            color = ColorUtil.ParseHex(colorEl.GetString());
        if (peer == null) _peers[id] = new ViewerInfo { Id = id, Color = color };
        else peer.Color = color;
        if (_pointers.TryGetValue(id, out var pointer))
        {
            pointer.X = pointer.TargetX = x;
            pointer.Y = pointer.TargetY = y;
        }
        else
        {
            _pointers[id] = new PointerState { X = x, Y = y, TargetX = x, TargetY = y, ViewerLayer = true };
        }
        // Even with drawing off locally, the frame still moves the other viewer's pointer.
        if (_payload.Drawing) _drawing.Add(id + ":" + strokeId, id, color, x, y, _clock.ElapsedMilliseconds);
        EnsureAnimation();
    }

    private void HandlePing(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (!ReadNormalized(root, "x", out double x) || !ReadNormalized(root, "y", out double y)) return;
        var color = id != null && _peers.TryGetValue(id, out var peer) ? peer.Color : ColorUtil.Blurple;
        if (id == _selfId) return;
        ShowPing(x, y, color);
    }

    private void ShowPing(double x, double y, System.Drawing.Color color)
    {
        if (_pings.Count >= 48) _pings.RemoveAt(0);
        _pings.Add(new PingState { X = x, Y = y, Color = Rainbow.Resolve(color), StartMs = _clock.ElapsedMilliseconds, ViewerLayer = true });
        EnsureAnimation();
    }

    private void SetAspect(double? aspect)
    {
        if (!(aspect is double a) || !(a >= 0.05 && a <= 20)) return;
        ApplyAspect(a);
    }

    private void ApplyAspect(double aspect)
    {
        if (_aspect is double existing && Math.Abs(existing - aspect) < 0.0001) return;
        _aspect = aspect;
        _bounds = CaptureArea.FitContent(_area, _aspect);
        // The picture rectangle moved: old pointer positions are in a different space.
        if (_shown) SendViewer(new Dictionary<string, object?> { ["t"] = "h" });
        _shown = false;
        _hasPending = false;
        _ringVisible = false;
        _lastSentX = -1;
        _lastSentY = -1;
        _pointers.Clear();
        _pings.Clear();
        _drawing.Clear();
        StopLocalDrawing();
        _animating = false;
        Draw();
    }

    // ---------------------------------------------------------------------------------------------
    // Local mouse and hotkey tracking
    // ---------------------------------------------------------------------------------------------

    private bool DiscordInForeground(NativeMethods.POINT point)
    {
        if (!_viewer.RequireDiscordFocus) return true;
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == 0 || (_viewer.FocusWindow != 0 && hwnd != _viewer.FocusWindow) || GetAncestor(WindowFromPoint(point), 2) != hwnd) return false;
            GetWindowThreadProcessId(hwnd, out uint pid);
            if (pid == 0) return false;
            long now = _clock.ElapsedMilliseconds;
            if (pid == _focusPid && now - _focusCheckedAt < 500) return _focusIsDiscord;
            bool discord = false;
            try
            {
                using var process = Process.GetProcessById((int)pid);
                string name = process.ProcessName;
                discord = name.Equals("Discord", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("DiscordPTB", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("DiscordCanary", StringComparison.OrdinalIgnoreCase);
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            _focusPid = pid;
            _focusIsDiscord = discord;
            _focusCheckedAt = now;
            return discord;
        }
        catch
        {
            return false;
        }
    }

    private void ClearLocalStroke()
    {
        _localStrokeKey = "";
        _lastDrawX = -1;
        _lastDrawY = -1;
    }

    private void StopLocalDrawing()
    {
        _press.Reset();
        ClearLocalStroke();
    }

    private void SendPing(double x, double y, double nx, double ny)
    {
        _pingSeq = (_pingSeq + 1) % 1_000_000;
        if (SendViewer(new Dictionary<string, object?> { ["t"] = "ping", ["x"] = x, ["y"] = y, ["n"] = _pingSeq }))
            ShowPing(nx, ny, _selfColor);
    }

    private void OnInputTick()
    {
        if (_exitRequested || !IsHandleCreated) return;
        bool keyDown = (GetAsyncKeyState(_viewer.HotkeyVk) & 0x8000) != 0;
        double nx = 0, ny = 0;
        bool inside = GetCursorPos(out var pt) && CaptureArea.TryNormalize(_bounds, pt.X, pt.Y, out nx, out ny);

        bool shared = _viewer.PingVk == _viewer.DrawVk;
        bool ping = (GetAsyncKeyState(_viewer.PingVk) & 0x8000) != 0;
        bool draw = shared ? ping : (GetAsyncKeyState(_viewer.DrawVk) & 0x8000) != 0;
        if (!keyDown && !ping && !draw) _suspended = false;
        bool allowed = inside && _ready && _canPoint && !_suspended && !_paused &&
            (keyDown || (_viewer.IndependentActions && (ping || draw || _shown))) && DiscordInForeground(pt);
        long now = Environment.TickCount64;
        bool changed = false;
        var (active, pingPending, gesture) = _press.Bindings(allowed, keyDown, _viewer.IndependentActions,
            shared, _payload.Drawing && _relayDrawing, ping, draw, now);

        if (active)
        {
            double x = Math.Round(nx * 10000) / 10000;
            double y = Math.Round(ny * 10000) / 10000;

            if (gesture == DrawPressResult.StartStroke)
            {
                _drawSeq = (_drawSeq + 1) % 1_000_000_000;
                _localStrokeKey = "local:" + _drawSeq;
                _lastDrawX = -1;
                _lastDrawY = -1;
            }
            else if (gesture == DrawPressResult.StopStroke)
            {
                ClearLocalStroke();
            }

            bool moved = !_shown || now - _lastSendMs >= _cursorTimeoutMs / 2 || x != _lastSentX || y != _lastSentY;
            if (moved)
            {
                _pendingX = x;
                _pendingY = y;
                _hasPending = true;
            }

            if (_press.Holding)
            {
                // One drawing frame per tick also moves the pointer, so it stays inside the relay rate limit.
                bool first = _lastDrawX < 0;
                bool drawMoved = first || x != _lastDrawX || y != _lastDrawY;
                // Account for timer jitter without sending catch-up bursts.
                bool due = first || now >= _nextDrawMs;
                if (!first && (!due || !drawMoved))
                {
                    _drawing.Add(_localStrokeKey, "local", _selfColor, x, y, _clock.ElapsedMilliseconds);
                    EnsureAnimation();
                }
                if (drawMoved && due)
                {
                    if (SendViewer(new Dictionary<string, object?> { ["t"] = "d", ["s"] = _drawSeq, ["x"] = x, ["y"] = y }))
                    {
                        _hasPending = false;
                        _shown = true;
                        _lastSentX = x;
                        _lastSentY = y;
                        _nextDrawMs = first ? now + DrawIntervalMs :
                            Math.Max(now + 16, _nextDrawMs + DrawIntervalMs);
                        _lastDrawX = x;
                        _lastDrawY = y;
                        _lastSendMs = now;
                        _ringExpiresAt = now + (long)_cursorTimeoutMs + RingTailMs;
                        _drawing.Add(_localStrokeKey, "local", _selfColor, x, y, _clock.ElapsedMilliseconds);
                        EnsureAnimation();
                    }
                }
                else if (!drawMoved && now - _lastSendMs >= (long)_cursorTimeoutMs / 2)
                {
                    // Keep the pointer alive while the button is held still mid-stroke.
                    if (SendViewer(new Dictionary<string, object?> { ["t"] = "p", ["x"] = x, ["y"] = y }))
                    {
                        _hasPending = false;
                        _shown = true;
                        _lastSentX = x;
                        _lastSentY = y;
                        _lastSendMs = now;
                        _ringExpiresAt = now + (long)_cursorTimeoutMs + RingTailMs;
                    }
                }
            }
            else if (_hasPending && (!_shown ? now - _lastSendMs >= 0 : now - _lastSendMs >= SendIntervalMs))
            {
                double px = _pendingX, py = _pendingY;
                if (SendViewer(new Dictionary<string, object?> { ["t"] = "p", ["x"] = px, ["y"] = py }))
                {
                    _hasPending = false;
                    _shown = true;
                    _lastSentX = px;
                    _lastSentY = py;
                    _lastSendMs = now;
                    _ringExpiresAt = now + (long)_cursorTimeoutMs + RingTailMs;
                }
            }

            if (pingPending && _shown) SendPing(x, y, nx, ny);

            if (_shown && now < _ringExpiresAt)
            {
                if (!_ringVisible || _selfX != nx || _selfY != ny)
                {
                    _selfX = nx;
                    _selfY = ny;
                    _ringVisible = true;
                    changed = true;
                }
            }
            else if (_ringVisible && now >= _ringExpiresAt)
            {
                // The relay hides a pointer that stops moving after the configured timeout.
                _ringVisible = false;
                changed = true;
            }
        }
        else
        {
            if (_shown || _hasPending)
            {
                SendViewer(new Dictionary<string, object?> { ["t"] = "h" });
            }
            _shown = false;
            _hasPending = false;
            _lastSentX = -1;
            _lastSentY = -1;
            StopLocalDrawing();
            if (_ringVisible)
            {
                _ringVisible = false;
                changed = true;
            }
        }
        if (_ringVisible && Rainbow.Is(_selfColor)) EnsureAnimation();
        if (changed && !_animating) Draw();
    }

    // ---------------------------------------------------------------------------------------------
    // Drawing
    // ---------------------------------------------------------------------------------------------

    private float ScaleForHeight(int height) => Glyphs.ScaleFor(_payload.Scale, height);

    private void EnsureAnimation()
    {
        if (_animating) return;
        _lastAnimMs = _clock.ElapsedMilliseconds;
        _animating = true;
    }

    private void RedrawStatic()
    {
        if (_exitRequested) return;
        bool moving = (_ringVisible && Rainbow.Is(_selfColor)) || _drawing.Any || _pings.Count > 0;
        if (!moving)
        {
            foreach (var pointer in _pointers.Values)
            {
                if (Math.Abs(pointer.TargetX - pointer.X) > MotionEpsilon || Math.Abs(pointer.TargetY - pointer.Y) > MotionEpsilon)
                {
                    moving = true;
                    break;
                }
            }
        }
        if (moving) EnsureAnimation();
        else _animating = false;
        Draw();
    }

    private void OnAnimationTick()
    {
        long now = _clock.ElapsedMilliseconds;
        double dt = Math.Clamp(now - _lastAnimMs, 4, 50);
        _lastAnimMs = now;

        bool active = _ringVisible && Rainbow.Is(_selfColor);
        foreach (var pair in _pointers)
        {
            var pointer = pair.Value;
            if (_peers.TryGetValue(pair.Key, out var info) && Rainbow.Is(info.Color)) active = true;
            double dx = pointer.TargetX - pointer.X;
            double dy = pointer.TargetY - pointer.Y;
            if (Math.Abs(dx) > MotionEpsilon || Math.Abs(dy) > MotionEpsilon)
            {
                double k = 1.0 - Math.Exp(-dt / PointerInterpolationMs);
                pointer.X += dx * k;
                pointer.Y += dy * k;
                active = true;
            }
            else
            {
                pointer.X = pointer.TargetX;
                pointer.Y = pointer.TargetY;
            }
        }
        for (int i = _pings.Count - 1; i >= 0; i--)
        {
            if (now - _pings[i].StartMs >= Glyphs.PingDurationMs) _pings.RemoveAt(i);
        }
        if (_drawing.Prune(now)) active = true;
        Draw();
        if (!active && _pings.Count == 0 && !_drawing.Any) _animating = false;
    }

    private void EnsureSurface(int width, int height)
    {
        if (width <= 0 || height <= 0) return;
        if (_bitmap != null && _bitmap.Width == width && _bitmap.Height == height) return;

        _canvas?.Dispose();
        _bitmap?.Dispose();
        _canvas = null;
        _bitmap = null;

        _bitmap = new LayerBitmap(width, height);
        _canvas = Graphics.FromImage(_bitmap.Image);
        _canvas.SmoothingMode = SmoothingMode.AntiAlias;
        _canvas.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        _canvas.PixelOffsetMode = PixelOffsetMode.HighQuality;
        _canvas.CompositingQuality = CompositingQuality.HighQuality;
    }

    private void Draw()
    {
        if (!IsHandleCreated) return;
        _drawing.Prune(_clock.ElapsedMilliseconds);
        bool idle = _paused || (_pointers.Count == 0 && _pings.Count == 0 && !_ringVisible && !_drawing.Any);
        // Another always-on-top window can have covered this one since somebody last pointed.
        if (_idle && !idle) NativeMethods.RaiseTopmost(Handle);
        _idle = idle;
        if (idle || _bounds.IsEmpty) _surface = new Rectangle(0, 0, 1, 1);
        if (!idle && !_bounds.IsEmpty)
        {
            float s = ScaleForHeight(_bounds.Height);
            Rectangle area = Rectangle.Empty;
            void Include(float x, float y, int radius)
            {
                int rx = (int)Math.Ceiling(radius * s);
                int ry = (int)Math.Ceiling(48 * s);
                var box = new Rectangle((int)x - rx, (int)y - ry, rx * 2, ry * 2);
                area = area.IsEmpty ? box : Rectangle.Union(area, box);
            }
            foreach (var p in _pointers.Values) Include(CaptureArea.Pixel(p.X, _bounds.Width), CaptureArea.Pixel(p.Y, _bounds.Height), _payload.ShowNames ? 250 : 48);
            foreach (var p in _pings) Include(CaptureArea.Pixel(p.X, _bounds.Width), CaptureArea.Pixel(p.Y, _bounds.Height), 48);
            if (_ringVisible) Include(CaptureArea.Pixel(_selfX, _bounds.Width), CaptureArea.Pixel(_selfY, _bounds.Height), 40);
            _drawing.CollectBounds((x, y) => Include(CaptureArea.Pixel(x, _bounds.Width), CaptureArea.Pixel(y, _bounds.Height), 24));
            _surface = LayerBitmap.Fit(_surface, area, _bounds.Size, _drawing.Any);
        }
        EnsureSurface(_surface.Width, _surface.Height);
        if (_canvas == null) return;
        _canvas.ResetTransform();
        _bitmap!.Pixels.Clear();
        if (idle || _bounds.IsEmpty) { PresentLayeredSurface(); return; }
        _canvas.TranslateTransform(-_surface.X, -_surface.Y);
        float scale = ScaleForHeight(_bounds.Height);
        long now = _clock.ElapsedMilliseconds;
        if (_drawing.Any) _drawing.Draw(_bitmap, _surface, now, scale, _bounds.Width, _bounds.Height);
        foreach (var ping in _pings)
        {
            long age = now - ping.StartMs;
            if (age < 0 || age >= Glyphs.PingDurationMs) continue;
            Glyphs.DrawPing(_canvas, CaptureArea.Pixel(ping.X, _bounds.Width), CaptureArea.Pixel(ping.Y, _bounds.Height), age, ping.Color, scale);
        }
        foreach (var pair in _pointers)
        {
            var pointer = pair.Value;
            _peers.TryGetValue(pair.Key, out var peer);
            var color = Rainbow.Resolve(peer?.Color ?? ColorUtil.Blurple);
            string name = peer?.Name ?? "Viewer";
            Glyphs.DrawPointer(_canvas, CaptureArea.Pixel(pointer.X, _bounds.Width), CaptureArea.Pixel(pointer.Y, _bounds.Height),
                color, name, _payload.ShowNames, _payload.Dot, scale, _bounds.Width, _bounds.Height);
        }
        if (_ringVisible)
        {
            Glyphs.DrawSelfRing(_canvas, CaptureArea.Pixel(_selfX, _bounds.Width), CaptureArea.Pixel(_selfY, _bounds.Height), Rainbow.Resolve(_selfColor), scale);
        }
        PresentLayeredSurface();
    }

    private void PresentLayeredSurface()
    {
        if (_bitmap == null) return;
        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memoryDc = NativeMethods.CreateCompatibleDC(screenDc);
        _canvas!.Flush(FlushIntention.Sync);
        IntPtr hBitmap = _bitmap.Handle;
        IntPtr oldObject = NativeMethods.SelectObject(memoryDc, hBitmap);
        try
        {
            var destination = new NativeMethods.POINT { X = _bounds.X + _surface.X, Y = _bounds.Y + _surface.Y };
            var size = new NativeMethods.SIZE { cx = _surface.Width, cy = _surface.Height };
            var source = new NativeMethods.POINT { X = 0, Y = 0 };
            var blend = new NativeMethods.BLENDFUNCTION
            {
                BlendOp = NativeMethods.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = NativeMethods.AC_SRC_ALPHA
            };
            bool ok = NativeMethods.UpdateLayeredWindow(
                Handle,
                screenDc,
                ref destination,
                ref size,
                memoryDc,
                ref source,
                0,
                ref blend,
                NativeMethods.ULW_ALPHA
            );
            if (!ok && !_layerErrorLogged)
            {
                _layerErrorLogged = true;
                Log($"UpdateLayeredWindow failed (error {Marshal.GetLastWin32Error()}).");
            }
        }
        finally
        {
            NativeMethods.SelectObject(memoryDc, oldObject);
            NativeMethods.DeleteDC(memoryDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }
}
