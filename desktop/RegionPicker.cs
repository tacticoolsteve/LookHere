using System.Drawing;
using System.Windows.Forms;

namespace LookHere;

static class RegionPicker
{
    public static string? Pick(Rectangle monitor)
    {
        using var form = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            StartPosition = FormStartPosition.Manual,
            AutoScaleMode = AutoScaleMode.None,
            Bounds = monitor,
            TopMost = true,
            ShowInTaskbar = false,
            Opacity = .45,
            BackColor = Color.Black,
            Cursor = Cursors.Cross,
            KeyPreview = true
        };
        Point? start = null;
        Rectangle selected = Rectangle.Empty;
        string? result = null;
        form.KeyDown += (_, e) => { if (e.KeyCode == Keys.Escape) form.Close(); };
        form.MouseDown += (_, e) => { start = e.Location; };
        form.MouseMove += (_, e) =>
        {
            if (start is not Point a) return;
            var b = e.Location;
            selected = Rectangle.Intersect(form.ClientRectangle, Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)));
            form.Invalidate();
        };
        form.Paint += (_, e) =>
        {
            e.Graphics.DrawString("Drag to select the shared area. Esc cancels.", SystemFonts.CaptionFont!, Brushes.White, 18, 18);
            e.Graphics.FillRectangle(Brushes.MediumPurple, selected);
            e.Graphics.DrawRectangle(Pens.White, selected);
        };
        form.MouseUp += (_, e) =>
        {
            if (selected.Width < 8 || selected.Height < 8) return;
            var r = form.RectangleToScreen(selected);
            result = JsonSerializer.Serialize(new { x = r.X, y = r.Y, width = r.Width, height = r.Height });
            form.Close();
        };
        form.ShowDialog();
        return result;
    }
}
