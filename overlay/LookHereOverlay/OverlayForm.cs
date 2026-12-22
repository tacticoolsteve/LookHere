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
/// A transparent, click-through, no-activate layered window that draws remote LookHere pointers.
/// It never captures input: mouse and keyboard events pass through to whatever is underneath.
/// </summary>
internal sealed class OverlayForm : Form
{
    private const double PointerInterpolationMs = 25.0;
    private const double MotionEpsilon = 0.0004;

    /// <summary>Reads stdin to detect a closed parent. The multi-layer launcher disables this and watches once itself.</summary>
    internal bool WatchStdin = true;

    private StartupPayload _payload;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, ViewerInfo> _viewers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PointerState> _pointers = new(StringComparer.Ordinal);
    private readonly List<PingState> _pings = new();
    private readonly DrawingState _drawing = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly System.Windows.Forms.Timer _geometryTimer;

    private Rectangle _surface;
    private nint _window;
    private Rectangle _bounds;
    private LayerBitmap? _bitmap;
    private Graphics? _canvas;
    private long _lastAnimMs;
    private bool _started;
    private volatile bool _exitRequested;
    private int _layerFailures;
    private bool _idle = true;
    internal int Layer => _payload.Layer;
    private void HostStatus(string status) => StatusPipe.Write(Layer, status);

    /// <summary>Takes a new share area or new options without dropping the relay connection.</summary>
    internal void Apply(StartupPayload next)
    {
        _payload = next;
        _window = (nint)next.Hwnd;
        _geometryTimer.Stop();
        _bounds = ComputeTargetBounds();
        if (!next.Drawing) _drawing.Clear();
        Draw();
    }

    public OverlayForm(StartupPayload payload)
    {
        _payload = payload;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;
        Text = "LookHere Overlay";

        _window = (nint)payload.Hwnd;
        _bounds = ComputeTargetBounds();

        _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
        _animTimer.Tick += (_, _) => OnAnimationTick();

        _geometryTimer = new System.Windows.Forms.Timer { Interval = 80 };
        _geometryTimer.Tick += (_, _) => OnGeometryTick();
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
        _bounds = ComputeTargetBounds();
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && !CaptureArea.SetWindowDisplayAffinity(Handle, 0x11))
            Log("Windows capture exclusion unavailable.");
        Draw();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (_started) return;
        _started = true;

        Draw();
        if (WatchStdin) StartStdinWatcher();
        if (_payload.HasHost)
        {
            _ = Task.Run(() => RunSocketLoopAsync(_cts.Token));
            Log($"Overlay started (monitor {_payload.Monitor}, pid {( _payload.Pid?.ToString() ?? "none")}).");
        }
    }

    /// <summary>The hosted session ended on the relay. Keep running only if a viewer layer is also active.</summary>
    private bool _hostEnded;
    private void OnHostSessionEnded()
    {
        if (_hostEnded) return;
        _hostEnded = true;
        _pointers.Clear();
        _pings.Clear();
        _drawing.Clear();
        _animTimer.Stop();
        RedrawStatic();
        HostStatus("host-ended");
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _exitRequested = true;
        try { _cts.Cancel(); } catch { /* ignore */ }
        _animTimer.Stop();
        _geometryTimer.Stop();
        _animTimer.Dispose();
        _geometryTimer.Dispose();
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

    private void StartStdinWatcher()
    {
        var thread = new Thread(() =>
        {
            try
            {
                // The parent keeps stdin open while the overlay should live; EOF means shutdown.
                while (Console.In.ReadLine() != null) { }
            }
            catch
            {
                // Treat a broken pipe as EOF.
            }
            PostToUi(RequestExit);
        })
        {
            IsBackground = true,
            Name = "LookHereOverlayStdin"
        };
        thread.Start();
    }

    private Screen ResolveFallbackScreen()
    {
        var ordered = Screen.AllScreens
            .OrderByDescending(screen => screen.Primary)
            .ThenBy(screen => screen.Bounds.X)
            .ThenBy(screen => screen.Bounds.Y)
            .ToArray();
        if (ordered.Length == 0) return Screen.PrimaryScreen!;
        var index = Math.Clamp(_payload.Monitor - 1, 0, ordered.Length - 1);
        return ordered[index];
    }

    private Rectangle ComputeTargetBounds()
    {
        if (_payload.Region is Rectangle region) return region;
        // Frame validates the process, so a reused handle or a closed window falls through to a new lookup.
        if (_window != 0 && CaptureArea.Frame(_window, _payload.Pid) is Rectangle cached) return cached;
        if (_payload.Pid is int pid)
        {
            _window = CaptureArea.WindowForProcess(pid, _payload.WindowTitle);
            return CaptureArea.Frame(_window, pid) ?? Rectangle.Empty;
        }
        return _payload.Hwnd != 0 ? Rectangle.Empty : ResolveFallbackScreen().Bounds;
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

    private void OnGeometryTick()
    {
        if (_exitRequested || !IsHandleCreated) return;
        var bounds = ComputeTargetBounds();
        if (bounds == _bounds) return;
        _bounds = bounds;
        Draw();
    }

    private void EnsureAnimation()
    {
        if (_animTimer.Enabled) return;
        _lastAnimMs = _clock.ElapsedMilliseconds;
        _animTimer.Start();
    }

    private void StopAnimationIfIdle()
    {
        if (_pointers.Count == 0 && _pings.Count == 0 && !_drawing.Any) _animTimer.Stop();
    }

    private void OnAnimationTick()
    {
        long now = _clock.ElapsedMilliseconds;
        double dt = Math.Clamp(now - _lastAnimMs, 4, 50);
        _lastAnimMs = now;

        bool active = false;
        foreach (var pair in _pointers)
        {
            var pointer = pair.Value;
            if (_viewers.TryGetValue(pair.Key, out var info) && Rainbow.Is(info.Color)) active = true;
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
            else active = true;
        }

        if (_drawing.Prune(now)) active = true;
        Draw();
        if (!active) _animTimer.Stop();
    }

    private void RedrawStatic()
    {
        Draw();
        StopAnimationIfIdle();
        if (_pointers.Count > 0) EnsureAnimation();
    }

    private async Task RunSocketLoopAsync(CancellationToken ct)
    {
        if (!_payload.HasHost) return;
        var uri = new Uri(_payload.WsUrl);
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
                patience.CancelAfter(8000);

                await ws.ConnectAsync(uri, patience.Token).ConfigureAwait(false);
                var auth = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["t"] = "auth",
                    ["role"] = "overlay",
                    ["sessionId"] = _payload.SessionId,
                    ["token"] = _payload.OverlayToken,
                    ["alive"] = true
                });
                await ws.SendAsync(Encoding.UTF8.GetBytes(auth), WebSocketMessageType.Text, true, patience.Token).ConfigureAwait(false);

                // Bad or replaced overlay token, or an ended session: the host will launch a fresh overlay.
                void Closing(int code)
                {
                    if (code is not (4001 or 4004)) return;
                    exitAfterClose = true;
                    PostToUi(OnHostSessionEnded);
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
                        Log(gotReady ? "Relay went silent." : "Relay did not answer in time.");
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
                        // Never expected for this protocol; drop oversized frames defensively.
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
                        await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, patience.Token).ConfigureAwait(false);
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
                Log($"Relay connection error: {ex.GetType().Name}");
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

    private void OnSocketDisconnected()
    {
        if (_exitRequested) return;
        HostStatus("host-offline");
        _pointers.Clear();
        _pings.Clear();
        _drawing.Clear();
        _animTimer.Stop();
        Draw();
    }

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

    private void HandleMessage(string json)
    {
        if (_exitRequested) return;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return;
            string? type = root.TryGetProperty("t", out var typeEl) && typeEl.ValueKind == JsonValueKind.String ? typeEl.GetString() : null;

            switch (type)
            {
                case "ready":
                    HandleReady(root);
                    HostStatus("host-ready");
                    break;
                case "join":
                    if (root.TryGetProperty("viewer", out var viewerEl))
                    {
                        var viewer = ReadViewer(viewerEl);
                        if (viewer != null) _viewers[viewer.Id] = viewer;
                    }
                    break;
                case "leave":
                    if (root.TryGetProperty("id", out var leaveIdEl) && leaveIdEl.ValueKind == JsonValueKind.String)
                    {
                        string? id = leaveIdEl.GetString();
                        if (!string.IsNullOrEmpty(id))
                        {
                            _viewers.Remove(id);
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
                    RedrawStatic();
                    break;
                case "state":
                case "count":
                case "meta":
                default:
                    break;
            }
        }
        catch (JsonException)
        {
            // Ignore malformed frames from the network.
        }
    }

    private void HandleReady(JsonElement root)
    {
        _pointers.Clear();
        _pings.Clear();
        _drawing.Clear();
        _viewers.Clear();

        if (root.TryGetProperty("viewers", out var viewersEl) && viewersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var viewerEl in viewersEl.EnumerateArray())
            {
                var viewer = ReadViewer(viewerEl);
                if (viewer != null) _viewers[viewer.Id] = viewer;
            }
        }

        if (root.TryGetProperty("pointers", out var pointersEl) && pointersEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var pointerEl in pointersEl.EnumerateArray())
            {
                if (pointerEl.ValueKind != JsonValueKind.Object) continue;
                string? id = pointerEl.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
                if (string.IsNullOrEmpty(id)) continue;
                if (!ReadNormalized(pointerEl, "x", out double x) || !ReadNormalized(pointerEl, "y", out double y)) continue;
                if (!_viewers.ContainsKey(id)) _viewers[id] = new ViewerInfo { Id = id };
                _pointers[id] = new PointerState { X = x, Y = y, TargetX = x, TargetY = y, ViewerLayer = false };
            }
        }

        // The relay hides timed-out pointers and sends "h"; no local timeout timer is needed.
        RedrawStatic();
    }

    private void HandlePointer(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id)) return;
        if (!ReadNormalized(root, "x", out double x) || !ReadNormalized(root, "y", out double y)) return;

        if (_pointers.TryGetValue(id, out var pointer))
        {
            pointer.TargetX = x;
            pointer.TargetY = y;
        }
        else
        {
                            pointer = new PointerState { X = x, Y = y, TargetX = x, TargetY = y, ViewerLayer = false };
                _pointers[id] = pointer;
                if (!_viewers.ContainsKey(id)) _viewers[id] = new ViewerInfo { Id = id };
            }
            EnsureAnimation();
    }

    private void HandleDraw(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id)) return;
        if (!root.TryGetProperty("s", out var sEl) || sEl.ValueKind != JsonValueKind.Number || !sEl.TryGetInt64(out long strokeId) || strokeId < 0) return;
        if (!ReadNormalized(root, "x", out double x) || !ReadNormalized(root, "y", out double y)) return;
        var color = _viewers.TryGetValue(id, out var viewer) ? viewer.Color : ColorUtil.Blurple;
        if (root.TryGetProperty("c", out var colorEl) && colorEl.ValueKind == JsonValueKind.String)
            color = ColorUtil.ParseHex(colorEl.GetString());
        if (viewer == null) _viewers[id] = new ViewerInfo { Id = id, Color = color };
        else viewer.Color = color;
        if (_pointers.TryGetValue(id, out var pointer))
        {
            pointer.X = pointer.TargetX = x;
            pointer.Y = pointer.TargetY = y;
        }
        else
        {
            _pointers[id] = new PointerState { X = x, Y = y, TargetX = x, TargetY = y, ViewerLayer = false };
        }
        // Even with drawing off locally, the frame still moves the viewer's pointer.
        if (_payload.Drawing) _drawing.Add(id + ":" + strokeId, id, color, x, y, _clock.ElapsedMilliseconds);
        EnsureAnimation();
    }

    private void HandlePing(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id)) return;
        if (!ReadNormalized(root, "x", out double x) || !ReadNormalized(root, "y", out double y)) return;

        var color = _viewers.TryGetValue(id, out var viewer) ? viewer.Color : ColorUtil.Blurple;
        if (_pings.Count >= 48) _pings.RemoveAt(0);
        _pings.Add(new PingState { X = x, Y = y, Color = Rainbow.Resolve(color), StartMs = _clock.ElapsedMilliseconds, ViewerLayer = false });
        EnsureAnimation();
    }

    private void Draw()
    {
        if (!IsHandleCreated) return;
        _drawing.Prune(_clock.ElapsedMilliseconds);
        bool idle = _pointers.Count == 0 && _pings.Count == 0 && !_drawing.Any;
        // Another always-on-top window can have covered this one since somebody last pointed.
        if (_idle && !idle) NativeMethods.RaiseTopmost(Handle);
        _idle = idle;
        if (idle) _geometryTimer.Stop();
        else if (!_geometryTimer.Enabled)
        {
            _bounds = ComputeTargetBounds();
            if (!_payload.Region.HasValue) _geometryTimer.Start();
        }

        // Keep one layered window. Translate desktop-local drawing into a small reusable
        // surface enclosing the active glyphs. Even at 4K, one cursor costs only a tile.
        if (idle || _bounds.IsEmpty) _surface = new Rectangle(0, 0, 1, 1);
        if (!idle && !_bounds.IsEmpty)
        {
            float s = ScaleForHeight(_bounds.Height);
            Rectangle area = Rectangle.Empty;
            void Include(double x, double y, int radius)
            {
                int rx = (int)Math.Ceiling(radius * s);
                int ry = (int)Math.Ceiling(48 * s);
                var box = new Rectangle((int)CaptureArea.Pixel(x, _bounds.Width) - rx,
                    (int)CaptureArea.Pixel(y, _bounds.Height) - ry, rx * 2, ry * 2);
                area = area.IsEmpty ? box : Rectangle.Union(area, box);
            }
            foreach (var p in _pointers.Values) Include(p.X, p.Y, _payload.ShowNames ? 250 : 48);
            foreach (var p in _pings) Include(p.X, p.Y, 48);
            _drawing.CollectBounds((x, y) => Include(x, y, 24));
            _surface = LayerBitmap.Fit(_surface, area, _bounds.Size, _drawing.Any);
        }
        EnsureSurface(_surface.Width, _surface.Height);
        if (_canvas == null) return;
        _canvas.ResetTransform();
        _bitmap!.Pixels.Clear();
        if (idle || _bounds.IsEmpty) { PresentLayeredSurface(); return; }
        _canvas.TranslateTransform(-_surface.X, -_surface.Y);
        if (_drawing.Any) _drawing.Draw(_bitmap, _surface, _clock.ElapsedMilliseconds, ScaleForHeight(_bounds.Height), _bounds.Width, _bounds.Height);
        DrawPings(_canvas, _clock.ElapsedMilliseconds);
        DrawPointers(_canvas);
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
            if (ok) _layerFailures = 0;
            else if (++_layerFailures == 3)
            {
                HostStatus("host-render-failed");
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

    private float ScaleForHeight(int height) => Glyphs.ScaleFor(_payload.Scale, height);

    private void DrawPings(Graphics graphics, long now)
    {
        if (_pings.Count == 0) return;
        float scale = ScaleForHeight(_bounds.Height);
        foreach (var ping in _pings)
        {
            if (ping.ViewerLayer) continue;
            long age = now - ping.StartMs;
            if (age < 0 || age >= Glyphs.PingDurationMs) continue;
            float cx = CaptureArea.Pixel(ping.X, _bounds.Width);
            float cy = CaptureArea.Pixel(ping.Y, _bounds.Height);
            Glyphs.DrawPing(graphics, cx, cy, age, ping.Color, scale);
        }
    }

    private void DrawPointers(Graphics graphics)
    {
        if (_pointers.Count == 0) return;
        float width = _bounds.Width;
        float height = _bounds.Height;
        float scale = ScaleForHeight(_bounds.Height);
        foreach (var pair in _pointers)
        {
            var pointer = pair.Value;
            if (pointer.ViewerLayer) continue;
            _viewers.TryGetValue(pair.Key, out var viewer);
            var color = Rainbow.Resolve(viewer?.Color ?? ColorUtil.Blurple);
            string name = viewer?.Name ?? "Viewer";
            float px = CaptureArea.Pixel(pointer.X, _bounds.Width);
            float py = CaptureArea.Pixel(pointer.Y, _bounds.Height);
            Glyphs.DrawPointer(graphics, px, py, color, name, _payload.ShowNames, _payload.Dot, scale, width, height);
        }
    }
}
