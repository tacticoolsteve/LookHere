using System.Drawing.Drawing2D;

namespace LookHereOverlay;

// Older overlays display the reserved lavender swatch as a solid color.
internal static class Rainbow
{
    private static readonly int[] Stops = [0xB49AFB, 0xFF98C8, 0xFF9393, 0xFFD37A, 0x65E5D1, 0x80C5FF];
    public static bool Is(Color c) => (c.ToArgb() & 0xffffff) == Stops[0];
    public static Color Resolve(Color c) => Is(c) ? At(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) : c;
    internal static Color At(long ms)
    {
        double phase = ms % 5000 * Stops.Length / 5000d;
        int i = (int)phase;
        int a = Stops[i], b = Stops[(i + 1) % Stops.Length];
        int Mix(int shift) => (int)Math.Round(((a >> shift) & 255) * (1 - (phase - i)) + ((b >> shift) & 255) * (phase - i));
        return Color.FromArgb(Mix(16), Mix(8), Mix(0));
    }
}

internal sealed class TrailPoint
{
    public double X;
    public double Y;
    public long AtMs;
    public Color Tint;
    public bool HasPrevious;
    public double PreviousX, PreviousY;
}

/// <summary>
/// Bounded store of temporary drawing strokes. Each point fades from its creation time over
/// Glyphs.TrailFadeMs; expired points are removed by Prune on the animation tick.
/// </summary>
internal sealed class DrawingState
{
    private const int MaxStrokes = 128;
    private const int MaxPointsPerStroke = 208; // Three seconds of local samples at the 16 ms input cadence.
    private const int MaxPoints = 2048;

    internal sealed class Stroke
    {
        public string Owner = "";
        public Color Color;
        public long LastAtMs;
        public readonly List<TrailPoint> Points = new();
    }

    private readonly Dictionary<string, Stroke> _strokes = new(StringComparer.Ordinal);
    private int _pointCount;

    public int PointCount => _pointCount;

    public bool Any
    {
        get
        {
            foreach (var stroke in _strokes.Values)
                if (stroke.Points.Count > 0) return true;
            return false;
        }
    }

    public void Add(string key, string owner, Color color, double x, double y, long nowMs)
    {
        if (!_strokes.TryGetValue(key, out var stroke))
        {
            if (_strokes.Count >= MaxStrokes) EvictOldest();
            stroke = new Stroke { Owner = owner, Color = color, LastAtMs = nowMs };
            _strokes[key] = stroke;
        }
        stroke.Color = color;
        var points = stroke.Points;
        if (points.Count > 0)
        {
            var last = points[^1];
            if (last.X == x && last.Y == y)
            {
                stroke.LastAtMs = nowMs;
                return;
            }
        }
        if (points.Count >= MaxPointsPerStroke)
        {
            points.RemoveAt(0);
            _pointCount--;
        }
        if (_pointCount >= MaxPoints) EvictOldest();
        points.Add(new TrailPoint { X = x, Y = y, AtMs = nowMs, Tint = Rainbow.Resolve(color),
            HasPrevious = points.Count > 0, PreviousX = points.Count > 0 ? points[^1].X : x,
            PreviousY = points.Count > 0 ? points[^1].Y : y });
        stroke.LastAtMs = nowMs;
        _pointCount++;
    }

    public void RemoveOwner(string owner)
    {
        List<string>? keys = null;
        foreach (var pair in _strokes)
        {
            if (!string.Equals(pair.Value.Owner, owner, StringComparison.Ordinal)) continue;
            keys ??= new List<string>();
            keys.Add(pair.Key);
        }
        if (keys == null) return;
        foreach (var key in keys)
        {
            _pointCount -= _strokes[key].Points.Count;
            _strokes.Remove(key);
        }
    }

    public void Clear()
    {
        _strokes.Clear();
        _pointCount = 0;
    }

    /// <summary>Removes expired points and empty strokes. Returns true while any point remains.</summary>
    public bool Prune(long nowMs)
    {
        long cutoff = nowMs - Glyphs.TrailFadeMs;
        List<string>? empty = null;
        foreach (var pair in _strokes)
        {
            var points = pair.Value.Points;
            int keep = 0;
            for (int i = 0; i < points.Count; i++)
            {
                if (points[i].AtMs > cutoff) points[keep++] = points[i];
            }
            if (keep != points.Count)
            {
                _pointCount -= points.Count - keep;
                points.RemoveRange(keep, points.Count - keep);
            }
            if (points.Count == 0)
            {
                empty ??= new List<string>();
                empty.Add(pair.Key);
            }
        }
        if (empty != null)
        {
            foreach (var key in empty) _strokes.Remove(key);
        }
        return _pointCount > 0;
    }

    public void Draw(LayerBitmap layer, Rectangle surface, long nowMs, float scale, int width, int height)
    {
        foreach (var stroke in _strokes.Values)
        {
            if (stroke.Points.Count == 0) continue;
            Glyphs.DrawTrail(layer, stroke.Points, stroke.Color, nowMs, scale, width, height, surface.X, surface.Y);
        }
    }

    public void CollectBounds(Action<double, double> include)
    {
        foreach (var stroke in _strokes.Values)
            foreach (var point in stroke.Points) include(point.X, point.Y);
    }

    private void EvictOldest()
    {
        string? oldestKey = null;
        long oldest = long.MaxValue;
        foreach (var pair in _strokes)
        {
            if (pair.Value.LastAtMs < oldest)
            {
                oldest = pair.Value.LastAtMs;
                oldestKey = pair.Key;
            }
        }
        if (oldestKey == null) return;
        _pointCount -= _strokes[oldestKey].Points.Count;
        _strokes.Remove(oldestKey);
    }
}

internal enum DrawPressResult { None, Ping, StartStroke, StopStroke }

/// <summary>
/// Pure tap-versus-hold state machine for the viewer's middle mouse button.
/// A release before HoldMs sends a ping; holding while the pointer is shown starts a stroke.
/// </summary>
internal sealed class DrawPress
{
    private bool _pingDown, _drawDown, _armed;

    public (bool Active, bool Ping, DrawPressResult Gesture) Bindings(bool allowed, bool point, bool independent,
        bool shared, bool drawing, bool ping, bool draw, long now)
    {
        bool pingEdge = ping && !_pingDown;
        bool drawEdge = draw && !_drawDown;
        _pingDown = ping;
        _drawDown = draw;
        bool eligible = allowed && (point || independent);
        if (!eligible || !drawing) _armed = false;
        else if (drawEdge) _armed = true;
        // Keep a shared tap active through its release tick so the ping is sent before hiding.
        bool active = eligible && (point || pingEdge || _armed);
        DrawPressResult gesture;
        if (shared)
            gesture = Update(drawing, drawing ? _armed && draw : pingEdge, true, active, now);
        else
        {
            bool held = active && _armed && draw;
            gesture = held == _holding ? DrawPressResult.None :
                held ? DrawPressResult.StartStroke : DrawPressResult.StopStroke;
            _holding = held;
        }
        if (!draw) _armed = false;
        return (active, active && (shared ? gesture == DrawPressResult.Ping : pingEdge), gesture);
    }

    public const int HoldMs = 180;
    private bool _down;
    private bool _pending;
    private bool _holding;
    private long _pressedAtMs;

    public bool Holding => _holding;

    public void Reset()
    {
        _down = false;
        _pending = false;
        _holding = false;
    }

    public DrawPressResult Update(bool drawingEnabled, bool mouseDown, bool shown, bool active, long now)
    {
        if (!active)
        {
            bool drawing = _pending || _holding;
            Reset();
            return drawing ? DrawPressResult.StopStroke : DrawPressResult.None;
        }

        DrawPressResult result = DrawPressResult.None;
        bool pressed = mouseDown && !_down;
        _down = mouseDown;

        if (!drawingEnabled)
        {
            if (_pending || _holding)
            {
                _pending = false;
                _holding = false;
                result = DrawPressResult.StopStroke;
            }
            else if (pressed && shown)
            {
                result = DrawPressResult.Ping;
            }
            return result;
        }

        if (pressed && !_holding && !_pending)
        {
            _pending = true;
            _pressedAtMs = now;
        }
        if (_pending)
        {
            if (!mouseDown)
            {
                _pending = false;
                if (now - _pressedAtMs < HoldMs) result = DrawPressResult.Ping;
            }
            else if (shown && now - _pressedAtMs >= HoldMs)
            {
                _pending = false;
                _holding = true;
                result = DrawPressResult.StartStroke;
            }
        }
        if (_holding && !mouseDown)
        {
            _holding = false;
            result = DrawPressResult.StopStroke;
        }
        return result;
    }
}
