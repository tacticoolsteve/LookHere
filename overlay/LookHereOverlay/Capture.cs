using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;

namespace LookHereOverlay;

internal static class CaptureArea
{
    private delegate bool EnumWindowsProc(nint hwnd, nint state);

    private const int DWMWA_CLOAKED = 14;

    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
    private static extern int DwmCloaked(nint hwnd, out int cloaked, int size);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, nint state);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll")]
    private static extern int GetWindowTextLength(nint hwnd);
    [DllImport("user32.dll")]
    internal static extern bool SetWindowDisplayAffinity(nint hwnd, uint affinity);

    /// <summary>
    /// Visible window frame (title bar and borders included). Windows Graphics Capture, which
    /// Discord uses for window shares, records this frame, so the overlay must map onto it too.
    /// </summary>
    public static Rectangle? Frame(nint hwnd, int? expectedPid = null)
    {
        if (hwnd == 0 || !NativeMethods.IsWindowVisible(hwnd) || NativeMethods.IsIconic(hwnd)) return null;
        if (GetWindowThreadProcessId(hwnd, out var pid) == 0 || (expectedPid.HasValue && expectedPid != pid)) return null;
        // Cloaked windows (other virtual desktops, suspended UWP apps) are invisible but keep off-screen bounds.
        if (DwmCloaked(hwnd, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return null;
        NativeMethods.RECT rect;
        var hr = NativeMethods.DwmGetWindowAttribute(hwnd, NativeMethods.DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<NativeMethods.RECT>());
        if (hr != 0 && !NativeMethods.GetWindowRect(hwnd, out rect)) return null;
        return Valid(Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom));
    }

    /// <summary>Largest visible top-level window of a process, preferring the shared window title.</summary>
    public static nint WindowForProcess(int pid, string title)
    {
        nint best = 0;
        long bestArea = 0;
        int bestScore = -1;
        EnumWindows((hwnd, _) =>
        {
            if (GetWindowThreadProcessId(hwnd, out var owner) == 0 || owner != (uint)pid) return true;
            if (Frame(hwnd, pid) is not Rectangle rect) return true;
            int score = 0;
            if (!string.IsNullOrEmpty(title))
            {
                var text = Title(hwnd);
                if (text.Equals(title, StringComparison.OrdinalIgnoreCase)) score = 2;
                else if (text.Length > 0 && (text.Contains(title, StringComparison.OrdinalIgnoreCase)
                    || title.Contains(text, StringComparison.OrdinalIgnoreCase))) score = 1;
            }
            long area = (long)rect.Width * rect.Height;
            if (score > bestScore || (score == bestScore && area > bestArea))
            {
                best = hwnd;
                bestScore = score;
                bestArea = area;
            }
            return true;
        }, 0);
        return best;
    }

    private static string Title(nint hwnd)
    {
        int length = GetWindowTextLength(hwnd);
        if (length <= 0) return "";
        var buffer = new StringBuilder(length + 1);
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    public static Rectangle? Valid(Rectangle rect) =>
        rect is { Width: > 0 and <= 20000, Height: > 0 and <= 20000, X: >= -100000 and <= 100000, Y: >= -100000 and <= 100000 }
        && (long)rect.Width * rect.Height <= 36_000_000 ? rect : null;

    public static bool TryNormalize(Rectangle picture, int x, int y, out double nx, out double ny)
    {
        nx = ny = 0;
        if (!picture.Contains(x, y)) return false;
        nx = (x - picture.Left) / (double)picture.Width;
        ny = (y - picture.Top) / (double)picture.Height;
        return true;
    }

    public static float Pixel(double n, int length) => (float)Math.Clamp(n * length, 0, length - 1);

    /// <summary>
    /// Picture rectangle inside an area when a video of the given aspect ratio (width / height) is shown
    /// with centred "contain" fitting. Without an aspect ratio the whole area is the picture.
    /// </summary>
    public static Rectangle FitContent(Rectangle area, double? aspect)
    {
        if (area.Width <= 0 || area.Height <= 0) return Rectangle.Empty;
        if (aspect is not double a || !(a >= 0.05) || !(a <= 20)) return area;
        double areaAspect = (double)area.Width / area.Height;
        double width, height;
        if (a > areaAspect) { width = area.Width; height = width / a; }
        else { height = area.Height; width = height * a; }
        int w = Math.Max(1, Math.Min(area.Width, (int)Math.Round(width)));
        int h = Math.Max(1, Math.Min(area.Height, (int)Math.Round(height)));
        return new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }
}
