using System.Drawing.Drawing2D;

namespace LookHereOverlay;

/// <summary>Shared pointer, ping and self-ring drawing for the host and viewer overlay windows.</summary>
internal static class Glyphs
{
    public const int PingDurationMs = 900;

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
