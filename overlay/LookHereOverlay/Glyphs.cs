using System.Drawing.Drawing2D;

namespace LookHereOverlay;

/// <summary>Shared pointer, ping and self-ring drawing for the host and viewer overlay windows.</summary>
internal static class Glyphs
{
    public const int PingDurationMs = 900;
    public const int TrailFadeMs = 3000;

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

    public static float ScaleFor(float payloadScale, int height)
    {
        return payloadScale * Math.Clamp(height / 1080f, 0.8f, 3f);
    }

    public static void DrawPing(Graphics graphics, float cx, float cy, long age, Color color, float scale)
    {
        if (age < 0 || age >= PingDurationMs) return;
        double t = (double)age / PingDurationMs;
        float startRadius = 6f * scale;
        float endRadius = 38f * scale;
        float radius = startRadius + (endRadius - startRadius) * (float)Math.Pow(t, 0.55);
        int alpha = (int)(235 * Math.Pow(1 - t, 1.2));
        if (alpha <= 0) return;

        using var ringPen = new Pen(Color.FromArgb(Math.Min(255, alpha), color), Math.Max(1.5f, 2.6f * scale))
        {
            LineJoin = LineJoin.Round
        };
        graphics.DrawEllipse(ringPen, cx - radius, cy - radius, radius * 2f, radius * 2f);

        if (t < 0.35)
        {
            int dotAlpha = (int)(255 * (1 - t / 0.35));
            float dotRadius = 3.2f * scale;
            using var dotBrush = new SolidBrush(Color.FromArgb(Math.Clamp(dotAlpha, 0, 255), color));
            graphics.FillEllipse(dotBrush, cx - dotRadius, cy - dotRadius, dotRadius * 2f, dotRadius * 2f);
        }
    }

    /// <summary>Draws one cursor arrow (or dot) with optional name pill at bounds-local pixel (px, py).</summary>
    public static void DrawPointer(Graphics graphics, float px, float py, Color color, string name,
        bool showNames, bool dot, float scale, float width, float height)
    {
        float unit = (22f * scale) / 24f;
        var points = new PointF[CursorPath.Length / 2];
        for (int i = 0; i < points.Length; i++)
        {
            points[i] = new PointF(
                (CursorPath[i * 2] - 5.2f) * unit,
                (CursorPath[i * 2 + 1] - 2.4f) * unit
            );
        }

        using var cursorPath = new GraphicsPath();
        if (dot) cursorPath.AddEllipse(-6 * unit, -6 * unit, 12 * unit, 12 * unit);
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

        if (!showNames) return;
        // Name pill next to the cursor, kept inside the drawing rectangle.
        float padX = 6f * scale;
        float padY = 2.5f * scale;
        float maxTextWidth = 210f * scale;
        using var font = new Font("Segoe UI", 12f * scale, FontStyle.Bold, GraphicsUnit.Pixel);
        using var labelFormat = new StringFormat(StringFormatFlags.NoWrap)
        {
            Trimming = StringTrimming.EllipsisCharacter,
            Alignment = StringAlignment.Near,
            LineAlignment = StringAlignment.Center
        };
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

    /// <summary>One sampled point on the smoothed stroke curve with its remaining life (0..1).</summary>
    [ThreadStatic] private static List<TrailSample>? _scratch;
    private struct TrailSample
    {
        public float X;
        public float Y;
        public float Life;
        public Color Tint;
        public bool Fast;
    }

    private static float CatmullRom(float a0, float a1, float a2, float a3, float t0, float t1, float t2, float t3, float t)
    {
        float first = a0 + (a1 - a0) * ((t - t0) / (t1 - t0));
        float second = a1 + (a2 - a1) * ((t - t1) / (t2 - t1));
        float third = a2 + (a3 - a2) * ((t - t2) / (t3 - t2));
        float b1 = first + (second - first) * ((t - t0) / (t2 - t0));
        float b2 = second + (third - second) * ((t - t1) / (t3 - t1));
        return b1 + (b2 - b1) * ((t - t1) / (t2 - t1));
    }

    private static int TrailBand(float life, int bands) => Math.Clamp((int)(life * bands), 0, bands - 1);

    /// <summary>
    /// Draws one temporary drawing stroke as a smooth Catmull-Rom curve in the viewer's cursor color.
    /// Points fade over TrailFadeMs from creation time so older parts disappear first. Each fade band
    /// is a single continuous path with flat joins, so there are no overlapping caps or bead dots.
    /// </summary>
    public static void DrawTrail(Graphics graphics, IReadOnlyList<TrailPoint> points, Color color, long nowMs, float scale, int width, int height)
    {
        if (points.Count < 2) return;
        int first = 0;
        while (first < points.Count && nowMs - points[first].AtMs >= TrailFadeMs) first++;
        int lastPoint = points.Count - 1;
        if (lastPoint - first < 1) return;

        float unit = Math.Clamp(scale, 0.6f, 2.6f);
        float baseWidth = 7f * unit;
        var samples = _scratch ??= new List<TrailSample>(256);
        samples.Clear();
        for (int i = first; i < lastPoint; i++)
        {
            int i0 = Math.Max(first, i - 1);
            int i1 = i;
            int i2 = i + 1;
            int i3 = Math.Min(lastPoint, i + 2);
            float x0 = CaptureArea.Pixel(points[i0].X, width);
            float y0 = CaptureArea.Pixel(points[i0].Y, height);
            float x1 = CaptureArea.Pixel(points[i1].X, width);
            float y1 = CaptureArea.Pixel(points[i1].Y, height);
            float x2 = CaptureArea.Pixel(points[i2].X, width);
            float y2 = CaptureArea.Pixel(points[i2].Y, height);
            float x3 = CaptureArea.Pixel(points[i3].X, width);
            float y3 = CaptureArea.Pixel(points[i3].Y, height);
            float chord = MathF.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1));
            if (chord < 0.01f) continue;

            // Preserve sharp reversals. A long chord or hairpin must not bow
            // away from the input when the following sample arrives.
            float ax = x1 - x0, ay = y1 - y0, bx = x2 - x1, by = y2 - y1;
            bool direct = chord > 96 * unit || ax * bx + ay * by < 0 ||
                bx * (x3 - x2) + by * (y3 - y2) < 0;
            // Centripetal Catmull-Rom smoothly rounds corners and circles without overshoot loops.
            float k01 = MathF.Sqrt(MathF.Max(MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0)), 0.0001f));
            float k12 = MathF.Sqrt(chord);
            float k23 = MathF.Sqrt(MathF.Max(MathF.Sqrt((x3 - x2) * (x3 - x2) + (y3 - y2) * (y3 - y2)), 0.0001f));
            float t0 = 0f;
            float t1 = k01;
            float t2 = t1 + k12;
            float t3 = t2 + k23;
            int steps = direct ? Math.Clamp((int)((points[i2].AtMs - points[i1].AtMs) / 64), 1, 24) : Math.Clamp((int)MathF.Ceiling(chord / (5f * unit)), 2, 12);
            long at1 = points[i1].AtMs;
            long at2 = points[i2].AtMs;
            for (int s = 0; s < steps; s++)
            {
                float fraction = s / (float)steps;
                float t = t1 + k12 * fraction;
                long age = (nowMs - at1) - (long)((at2 - at1) * fraction);
                samples.Add(new TrailSample
                {
                    Tint = points[i1].Tint,
                    Fast = chord > 96 * unit,
                    X = direct ? x1 + bx * fraction : CatmullRom(x0, x1, x2, x3, t0, t1, t2, t3, t),
                    Y = direct ? y1 + by * fraction : CatmullRom(y0, y1, y2, y3, t0, t1, t2, t3, t),
                    Life = Math.Clamp(1f - age / (float)TrailFadeMs, 0f, 1f)
                });
            }
        }
        samples.Add(new TrailSample
        {
            Tint = points[lastPoint].Tint,
            Fast = samples.Count > 0 && samples[^1].Fast,
            X = CaptureArea.Pixel(points[lastPoint].X, width),
            Y = CaptureArea.Pixel(points[lastPoint].Y, height),
            Life = Math.Clamp(1f - (nowMs - points[lastPoint].AtMs) / (float)TrailFadeMs, 0f, 1f)
        });
        if (samples.Count < 2) return;

        const int Bands = 16;
        using var glowPen = new Pen(color, 1f)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Flat,
            EndCap = LineCap.Flat
        };
        using var corePen = new Pen(color, 1f)
        {
            LineJoin = LineJoin.Round,
            StartCap = LineCap.Flat,
            EndCap = LineCap.Flat
        };
        Span<PointF> buffer = stackalloc PointF[256];
        int index = 1;
        while (index < samples.Count)
        {
            int band = TrailBand(samples[index].Life, Bands);
            int start = index - 1;
            int end = index;
            while (end + 1 < samples.Count && TrailBand(samples[end + 1].Life, Bands) == band
                && samples[end].Fast == samples[index - 1].Fast && samples[end].Tint == samples[index - 1].Tint) end++;
            if (!samples[start].Tint.IsEmpty) color = samples[start].Tint;
            float life = (band + 0.5f) / Bands;
            // A round core covers the outside wedge between adjacent color bands.
            float w = Math.Max(1.2f, baseWidth * (0.4f + 0.6f * life));
            glowPen.StartCap = start == 0 ? LineCap.Round : LineCap.Flat;
            glowPen.EndCap = end == samples.Count - 1 ? LineCap.Round : LineCap.Flat;
            corePen.StartCap = corePen.EndCap = LineCap.Round;
            glowPen.Color = Color.FromArgb((int)(50f * life), color);
            glowPen.Width = w * 1.85f + 2f * unit;
            corePen.Color = Color.FromArgb((int)(240f * life), color);
            corePen.Width = w;
            int length = end - start + 1;
            Span<PointF> bandPoints = length <= buffer.Length ? buffer[..length] : new PointF[length];
            for (int k = start; k <= end; k++) bandPoints[k - start] = new PointF(samples[k].X, samples[k].Y);
            // Skip the wide halo on fast sweeps without changing already painted segments.
            if (!samples[start].Fast) graphics.DrawLines(glowPen, bandPoints);
            graphics.DrawLines(corePen, bandPoints);
            index = end + 1;
        }
    }

    /// <summary>Local-only ring around the standalone viewer's cursor while pointing. Never sent to anyone.</summary>
    public static void DrawSelfRing(Graphics graphics, float cx, float cy, Color color, float scale)
    {
        scale = Math.Clamp(scale, 1f, 1.8f);
        float radius = 14f * scale;
        var circle = new RectangleF(cx - radius, cy - radius, radius * 2, radius * 2);
        using var halo = new Pen(Color.FromArgb(190, Color.Black), 5f * scale);
        using var rim = new Pen(Color.White, 3.2f * scale);
        using var ring = new Pen(color, 2.2f * scale);
        graphics.DrawEllipse(halo, circle);
        graphics.DrawEllipse(rim, circle);
        graphics.DrawEllipse(ring, circle);
        float dot = 2f * scale;
        using var center = new SolidBrush(color);
        graphics.FillEllipse(center, cx - dot, cy - dot, dot * 2f, dot * 2f);
    }

    public static GraphicsPath RoundedRect(float x, float y, float width, float height, float radius)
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
