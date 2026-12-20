using System.Drawing;
using System.Runtime.InteropServices;

namespace LookHereOverlay;

internal static class CaptureArea
{
    [DllImport("user32.dll")]
    private static extern bool GetClientRect(nint hwnd, out NativeMethods.RECT rect);
    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(nint hwnd, ref NativeMethods.POINT point);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")]
    internal static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    public static Rectangle? Client(nint hwnd, int? expectedPid)
    {
        if (hwnd == 0 || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return null;
        if (GetWindowThreadProcessId(hwnd, out var pid) == 0 || (expectedPid.HasValue && expectedPid != pid)) return null;
        var pt = new NativeMethods.POINT();
        if (!GetClientRect(hwnd, out var rect) || !ClientToScreen(hwnd, ref pt)) return null;
        return Valid(new Rectangle(pt.X, pt.Y, rect.Right, rect.Bottom));
    }

    public static Rectangle? Valid(Rectangle rect) =>
        rect is { Width: > 0 and <= 20000, Height: > 0 and <= 20000, X: >= -100000 and <= 100000, Y: >= -100000 and <= 100000 }
        && (long)rect.Width * rect.Height <= 36_000_000 ? rect : null;

    public static float Pixel(double n, int length) => (float)Math.Clamp(n * length, 0, length - 1);
}
