using System.Runtime.InteropServices;
using System.Text;

namespace LookHere;

internal sealed record DesktopWindow(long Hwnd, int Pid, string Title, string Process, Area Frame);

/// <summary>Read-only window queries for the standalone share/window picker and aspect reporting.</summary>
internal static class Windows
{
    private delegate bool EnumWindowsProc(nint hwnd, nint state);

    private const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;
    private const int DWMWA_CLOAKED = 14;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, nint state);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(nint hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(nint hwnd, StringBuilder text, int maxCount);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out RECT rect);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out RECT rect, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, int attribute, out int value, int size);

    /// <summary>Visible window frame (title bar and borders included, as recorded in streams), or null.</summary>
    public static Area? Frame(long hwnd, int? expectedPid = null)
    {
        var handle = (nint)hwnd;
        if (handle == 0 || !IsWindowVisible(handle) || IsIconic(handle)) return null;
        if (GetWindowThreadProcessId(handle, out uint pid) == 0 || pid == 0) return null;
        if (expectedPid is int expected && expected != (int)pid) return null;
        if (DwmGetWindowAttribute(handle, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return null;
        RECT rect;
        if (DwmGetWindowAttribute(handle, DWMWA_EXTENDED_FRAME_BOUNDS, out rect, Marshal.SizeOf<RECT>()) != 0
            && !GetWindowRect(handle, out rect)) return null;
        return Check(new Area(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top));
    }

    public static Area? Check(Area area)
    {
        if (area.Width <= 0 || area.Height <= 0 || area.Width > 20000 || area.Height > 20000) return null;
        if (area.X is < -100000 or > 100000 || area.Y is < -100000 or > 100000) return null;
        if ((long)area.Width * area.Height > 36_000_000) return null;
        return area;
    }

    public static bool IsWindow(long hwnd) => NativeIsWindow((nint)hwnd);
    [DllImport("user32.dll", EntryPoint = "IsWindow")] private static extern bool NativeIsWindow(nint hwnd);

    private static string Title(nint hwnd)
    {
        int length = GetWindowTextLength(hwnd);
        if (length <= 0) return "";
        var buffer = new StringBuilder(Math.Min(length + 1, 512));
        GetWindowText(hwnd, buffer, buffer.Capacity);
        return buffer.ToString();
    }

    /// <summary>Listing for the window picker: visible top-level windows with a title and a usable frame.</summary>
    public static List<DesktopWindow> List()
    {
        var found = new List<DesktopWindow>();
        int self = Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) return true;
            if (GetWindowThreadProcessId(hwnd, out uint pid) == 0 || (int)pid == self) return true;
            var frame = Frame(hwnd, (int)pid);
            if (frame is not Area area || area.Width < 220 || area.Height < 140) return true;
            string title = Title(hwnd).Trim();
            if (title.Length == 0) return true;
            string process = "";
            try { using var p = Process.GetProcessById((int)pid); process = p.ProcessName; } catch { /* process ended */ }
            found.Add(new DesktopWindow((long)hwnd, (int)pid, title, process, area));
            return true;
        }, 0);
        return found.OrderBy(w => w.Process, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Title, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Re-finds a picked window after a restart: by handle and process, otherwise by title in the same process.</summary>
    public static DesktopWindow? Find(long hwnd, int pid, string title)
    {
        if (hwnd != 0 && pid > 0 && Frame(hwnd, pid) is Area current)
            return new DesktopWindow(hwnd, pid, title, "", current);
        if (pid <= 0) return null;
        foreach (var window in List())
        {
            if (window.Pid == pid && string.Equals(window.Title, title, StringComparison.OrdinalIgnoreCase)) return window;
        }
        return null;
    }
}
