using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace LookHereOverlay;

// Draw directly into a top-down DIB. GetHbitmap otherwise copies the entire
// transparent rectangle on every frame, including during the fade.
internal sealed class LayerBitmap : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Size, Width, Height;
        public ushort Planes, Bits;
        public int Compression, Bytes, XResolution, YResolution, Used, Important;
    }

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern nint CreateDIBSection(nint dc, ref Header info, uint usage, out nint bits, nint section, uint offset);

    private readonly nint _bits;
    // The span is valid only while the UI thread owns this DIB.
    public unsafe Span<uint> Pixels => Handle == 0 ? throw new ObjectDisposedException(nameof(LayerBitmap))
        : new Span<uint>((void*)_bits, checked(Width * Height));

    public Bitmap Image { get; }
    public nint Handle { get; private set; }
    public int Width => Image.Width;
    public int Height => Image.Height;

    // Keep the window stationary while a trail grows inside the current tile.
    // Release the extra space as soon as the last trail expires.
    internal static Rectangle Fit(Rectangle previous, Rectangle area, Size bounds, bool drawing)
    {
        var screen = new Rectangle(Point.Empty, bounds);
        var visible = Rectangle.Intersect(screen, area);
        if (visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0) return new Rectangle(0, 0, 1, 1);
        if (!drawing)
        {
            int w = Math.Min(area.Width, bounds.Width), h = Math.Min(area.Height, bounds.Height);
            return new Rectangle(Math.Clamp(area.X, 0, bounds.Width - w), Math.Clamp(area.Y, 0, bounds.Height - h), w, h);
        }
        if (previous.Width > 1 && screen.Contains(previous))
        {
            if (previous.Contains(visible)) return previous;
            if (previous.IntersectsWith(visible)) visible = Rectangle.Union(previous, visible);
        }
        const int tile = 128;
        return Rectangle.FromLTRB(visible.Left / tile * tile, visible.Top / tile * tile,
            Math.Min(bounds.Width, (visible.Right + tile - 1) / tile * tile),
            Math.Min(bounds.Height, (visible.Bottom + tile - 1) / tile * tile));
    }

    public LayerBitmap(int width, int height)
    {
        var header = new Header { Size = Marshal.SizeOf<Header>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
        Handle = CreateDIBSection(0, ref header, 0, out var bits, 0, 0);
        if (Handle == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        _bits = bits;
        try { Image = new Bitmap(width, height, checked(width * 4), PixelFormat.Format32bppPArgb, bits); }
        catch { NativeMethods.DeleteObject(Handle); throw; }
    }

    public void Dispose()
    {
        if (Handle == 0) return;
        Image.Dispose();
        NativeMethods.DeleteObject(Handle);
        Handle = 0;
    }
}
