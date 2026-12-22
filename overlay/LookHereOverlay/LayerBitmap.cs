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

    public Bitmap Image { get; }
    public nint Handle { get; private set; }
    public int Width => Image.Width;
    public int Height => Image.Height;

    public LayerBitmap(int width, int height)
    {
        var header = new Header { Size = Marshal.SizeOf<Header>(), Width = width, Height = -height, Planes = 1, Bits = 32 };
        Handle = CreateDIBSection(0, ref header, 0, out var bits, 0, 0);
        if (Handle == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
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
