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
    private const int PingDurationMs = 900;
    private const double PointerInterpolationMs = 25.0;
    private const double MotionEpsilon = 0.0004;

    private static readonly float[] CursorPath =
    {
        5.2f, 2.4f,
        19.1f, 12.7f,
        12.5f, 13.9f,
        15.8f, 20.4f,
        13.1f, 21.7f,
        9.9f, 15.2f,
        5.2f, 19.2f
    };

    private readonly StartupPayload _payload;
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, ViewerInfo> _viewers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PointerState> _pointers = new(StringComparer.Ordinal);
    private readonly List<PingState> _pings = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly System.Windows.Forms.Timer _animTimer;
    private readonly System.Windows.Forms.Timer _geometryTimer;

    private Rectangle _surface;
    private nint _window;
    private Rectangle _bounds;
    private Bitmap? _bitmap;
    private Graphics? _canvas;
    private long _lastAnimMs;
    private bool _started;
    private volatile bool _exitRequested;
    private bool _layerErrorLogged;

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
        // WinForms' TopMost setter can activate a newly created handle on the same UI thread.
        NativeMethods.SetWindowPos(Handle, NativeMethods.HWND_TOPMOST, 0, 0, 0, 0,
            NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOOWNERZORDER);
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
        StartStdinWatcher();
        _ = Task.Run(() => RunSocketLoopAsync(_cts.Token));
        Log($"Overlay started (monitor {_payload.Monitor}, pid {( _payload.Pid?.ToString() ?? "none")}).");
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
        if (_window != 0 && NativeMethods.IsWindow(_window))
            return CaptureArea.Client(_window, _payload.Pid) ?? Rectangle.Empty;
        if (_payload.Pid is int pid)
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                _window = process.MainWindowHandle;
                return CaptureArea.Client(_window, pid) ?? Rectangle.Empty;
            }
            catch (ArgumentException) { return Rectangle.Empty; }
            catch (InvalidOperationException) { return Rectangle.Empty; }
            catch (System.ComponentModel.Win32Exception) { return Rectangle.Empty; }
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

        _bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
        _canvas = Graphics.FromImage(_bitmap);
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
        if (_pointers.Count == 0 && _pings.Count == 0) _animTimer.Stop();
    }

    private void OnAnimationTick()
    {
        long now = _clock.ElapsedMilliseconds;
        double dt = Math.Clamp(now - _lastAnimMs, 4, 50);
        _lastAnimMs = now;

        bool active = false;
        foreach (var pointer in _pointers.Values)
        {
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
            if (now - _pings[i].StartMs >= PingDurationMs) _pings.RemoveAt(i);
            else active = true;
        }

        Draw();
        if (!active) _animTimer.Stop();
    }

    private void RedrawStatic()
    {
        Draw();
        StopAnimationIfIdle();
    }

    private async Task RunSocketLoopAsync(CancellationToken ct)
    {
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

                using var readyTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                readyTimeout.CancelAfter(8000);

                await ws.ConnectAsync(uri, readyTimeout.Token).ConfigureAwait(false);
                var auth = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["t"] = "auth",
                    ["role"] = "overlay",
                    ["sessionId"] = _payload.SessionId,
                    ["token"] = _payload.OverlayToken
                });
                await ws.SendAsync(Encoding.UTF8.GetBytes(auth), WebSocketMessageType.Text, true, readyTimeout.Token).ConfigureAwait(false);

                bool gotReady = false;
                var buffer = new byte[16 * 1024];
                using var messageBuffer = new MemoryStream();

                while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
                {
                    WebSocketReceiveResult result;
                    try
                    {
                        result = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), gotReady ? ct : readyTimeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        // The relay did not send "ready" in time; retry.
                        break;
                    }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        int code = ws.CloseStatus.HasValue ? (int)ws.CloseStatus.Value : 0;
                        if (code == 4001 || code == 4004)
                        {
                            // Bad/replaced overlay token or ended session: the host will launch a fresh overlay.
                            exitAfterClose = true;
                            PostToUi(RequestExit);
                        }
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
                Log($"Relay connection error: {ex.GetType().Name}: {ex.Message}");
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
        _pointers.Clear();
        _pings.Clear();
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
                            RedrawStatic();
                        }
                    }
                    break;
                case "p":
                    HandlePointer(root);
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
                    RedrawStatic();
                    break;
                case "end":
                    RequestExit();
                    break;
                case "state":
                case "count":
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
                _pointers[id] = new PointerState { X = x, Y = y, TargetX = x, TargetY = y };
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
            pointer = new PointerState { X = x, Y = y, TargetX = x, TargetY = y };
            _pointers[id] = pointer;
            if (!_viewers.ContainsKey(id)) _viewers[id] = new ViewerInfo { Id = id };
        }
        EnsureAnimation();
    }

    private void HandlePing(JsonElement root)
    {
        string? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind == JsonValueKind.String ? idEl.GetString() : null;
        if (string.IsNullOrEmpty(id)) return;
        if (!ReadNormalized(root, "x", out double x) || !ReadNormalized(root, "y", out double y)) return;

        var color = _viewers.TryGetValue(id, out var viewer) ? viewer.Color : ColorUtil.Blurple;
        if (_pings.Count >= 48) _pings.RemoveAt(0);
        _pings.Add(new PingState { X = x, Y = y, Color = color, StartMs = _clock.ElapsedMilliseconds });
        EnsureAnimation();
    }

    private void Draw()
    {
        if (!IsHandleCreated) return;
        bool idle = _pointers.Count == 0 && _pings.Count == 0;
        if (idle) _geometryTimer.Stop();
        else if (!_geometryTimer.Enabled)
        {
            _bounds = ComputeTargetBounds();
            if (!_payload.Region.HasValue) _geometryTimer.Start();
        }

        // Keep one layered window. Translate desktop-local drawing into a small reusable
        // surface enclosing the active glyphs. Even at 4K, one cursor costs only a tile.
        _surface = new Rectangle(0, 0, 1, 1);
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
            int w = Math.Min(area.Width, _bounds.Width), h = Math.Min(area.Height, _bounds.Height);
            _surface = new Rectangle(Math.Clamp(area.X, 0, _bounds.Width - w),
                Math.Clamp(area.Y, 0, _bounds.Height - h), w, h);
        }
        EnsureSurface(_surface.Width, _surface.Height);
        if (_canvas == null) return;
        _canvas.ResetTransform();
        _canvas.Clear(Color.Transparent);
        if (idle || _bounds.IsEmpty) { PresentLayeredSurface(); return; }
        _canvas.TranslateTransform(-_surface.X, -_surface.Y);
        DrawPings(_canvas, _clock.ElapsedMilliseconds);
        DrawPointers(_canvas);
        PresentLayeredSurface();
    }

    private void PresentLayeredSurface()
    {
        if (_bitmap == null) return;
        IntPtr screenDc = NativeMethods.GetDC(IntPtr.Zero);
        IntPtr memoryDc = NativeMethods.CreateCompatibleDC(screenDc);
        IntPtr hBitmap = _bitmap.GetHbitmap(Color.FromArgb(0));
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
            NativeMethods.DeleteObject(hBitmap);
            NativeMethods.DeleteDC(memoryDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    private float ScaleForHeight(int height)
    {
        return _payload.Scale * Math.Clamp(height / 1080f, 0.8f, 3f);
    }

    private void DrawPings(Graphics graphics, long now)
    {
        if (_pings.Count == 0) return;
        float width = _bounds.Width;
        float height = _bounds.Height;
        float scale = ScaleForHeight(_bounds.Height);

        foreach (var ping in _pings)
        {
            long age = now - ping.StartMs;
            if (age < 0 || age >= PingDurationMs) continue;
            double t = (double)age / PingDurationMs;
            float cx = CaptureArea.Pixel(ping.X, _bounds.Width);
            float cy = CaptureArea.Pixel(ping.Y, _bounds.Height);
            float startRadius = 6f * scale;
            float endRadius = 38f * scale;
            float radius = startRadius + (endRadius - startRadius) * (float)Math.Pow(t, 0.55);
            int alpha = (int)(235 * Math.Pow(1 - t, 1.2));
            if (alpha <= 0) continue;

            using var ringPen = new Pen(Color.FromArgb(Math.Min(255, alpha), ping.Color), Math.Max(1.5f, 2.6f * scale))
            {
                LineJoin = LineJoin.Round
            };
            graphics.DrawEllipse(ringPen, cx - radius, cy - radius, radius * 2f, radius * 2f);

            if (t < 0.35)
            {
                int dotAlpha = (int)(255 * (1 - t / 0.35));
                float dotRadius = 3.2f * scale;
                using var dotBrush = new SolidBrush(Color.FromArgb(Math.Clamp(dotAlpha, 0, 255), ping.Color));
                graphics.FillEllipse(dotBrush, cx - dotRadius, cy - dotRadius, dotRadius * 2f, dotRadius * 2f);
            }
        }
    }

    private void DrawPointers(Graphics graphics)
    {
        if (_pointers.Count == 0) return;
        float width = _bounds.Width;
        float height = _bounds.Height;
        float scale = ScaleForHeight(_bounds.Height);
        float unit = (22f * scale) / 24f;

        using var font = new Font("Segoe UI", 12f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var labelFormat = new StringFormat(StringFormatFlags.NoWrap)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center
        };

        foreach (var pair in _pointers)
        {
            var pointer = pair.Value;
            _viewers.TryGetValue(pair.Key, out var viewer);
            var color = viewer?.Color ?? ColorUtil.Blurple;
            string name = viewer?.Name ?? "Viewer";

            float px = CaptureArea.Pixel(pointer.X, _bounds.Width);
            float py = CaptureArea.Pixel(pointer.Y, _bounds.Height);

            var points = new PointF[CursorPath.Length / 2];
            for (int i = 0; i < points.Length; i++)
            {
                points[i] = new PointF(
                    (CursorPath[i * 2] - 5.2f) * unit,
                    (CursorPath[i * 2 + 1] - 2.4f) * unit
                );
            }

            using var cursorPath = new GraphicsPath();
            if (_payload.Dot) cursorPath.AddEllipse(-6 * unit, -6 * unit, 12 * unit, 12 * unit);
            else
            {
                // Flip inward at the edge without shifting the hotspot.
                for (int i = 0; i < points.Length; i++)
                {
                    if (px + 16 * unit >= width) points[i].X *= -1;
                    if (py + 23 * unit >= height) points[i].Y *= -1;
                }
                cursorPath.AddPolygon(points);
            }

            // Soft drop shadow.
            using (var shadowMatrix = new Matrix())
            {
                shadowMatrix.Translate(px + 1.3f * unit, py + 2.1f * unit);
                using var shadowPath = (GraphicsPath)cursorPath.Clone();
                shadowPath.Transform(shadowMatrix);
                using var shadowBrush = new SolidBrush(Color.FromArgb(95, 0, 0, 0));
                graphics.FillPath(shadowBrush, shadowPath);
            }

            using (var matrix = new Matrix())
            {
                matrix.Translate(px, py);
                using var placedPath = (GraphicsPath)cursorPath.Clone();
                placedPath.Transform(matrix);
                using var fillBrush = new SolidBrush(color);
                graphics.FillPath(fillBrush, placedPath);
                using var outlinePen = new Pen(Color.FromArgb(245, 255, 255, 255), Math.Max(1f, 1.35f * unit))
                {
                    LineJoin = LineJoin.Round
                };
                graphics.DrawPath(outlinePen, placedPath);
            }

            if (!_payload.ShowNames) continue;
            // Name pill next to the cursor, kept inside the overlay rectangle.
            float padX = 6f * scale;
            float padY = 2.5f * scale;
            float maxTextWidth = 210f * scale;
            var measured = graphics.MeasureString(name, font, (int)Math.Ceiling(maxTextWidth), labelFormat);
            float textWidth = Math.Min(measured.Width, maxTextWidth);
            float pillWidth = textWidth + padX * 2f;
            float pillHeight = measured.Height + padY * 2f;
            float labelX = px + 13f * scale;
            float labelY = py + 13f * scale;

            if (labelX + pillWidth > width) labelX = Math.Max(0, px - pillWidth - 4f * scale);
            if (labelY + pillHeight > height) labelY = Math.Max(0, py - pillHeight - 4f * scale);
            labelX = Math.Clamp(labelX, 0, Math.Max(0, width - pillWidth));
            labelY = Math.Clamp(labelY, 0, Math.Max(0, height - pillHeight));

            using var pill = RoundedRect(labelX, labelY, pillWidth, pillHeight, 7f * scale);
            using (var pillBrush = new SolidBrush(color))
            {
                graphics.FillPath(pillBrush, pill);
            }
            using (var textBrush = new SolidBrush(ColorUtil.ContrastText(color)))
            {
                var textRect = new RectangleF(labelX + padX, labelY + padY, pillWidth - padX * 2f, pillHeight - padY * 2f);
                graphics.DrawString(name, font, textBrush, textRect, labelFormat);
            }
        }
    }

    private static GraphicsPath RoundedRect(float x, float y, float width, float height, float radius)
    {
        var path = new GraphicsPath();
        float r = Math.Min(radius, Math.Min(width, height) / 2f);
        float d = r * 2f;
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + width - d, y, d, d, 270, 90);
        path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
        path.AddArc(x, y + height - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
