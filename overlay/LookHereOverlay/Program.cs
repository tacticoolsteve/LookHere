using System.Text.Json;
using System.Windows.Forms;

namespace LookHereOverlay;

/// <summary>
/// Holds the host and viewer layers. Each keeps its own relay connection for as long as its session lasts.
/// Later payload lines move, restyle, add or remove layers without touching the other one.
/// </summary>
internal sealed class OverlayContext : ApplicationContext
{
    // Updates arrive through this window handle, also while no layer is open.
    private readonly Control _ui = new();
    private OverlayForm? _host;
    private ViewerOverlayForm? _viewer;
    private int _endedViewer;

    public void Start(StartupPayload payload)
    {
        _ = _ui.Handle;
        Show(payload);
        new Thread(ReadUpdates) { IsBackground = true, Name = "LookHereOverlayStdin" }.Start();
    }

    private void Show(StartupPayload next)
    {
        if (_host != null && (!next.HasHost || next.Layer != _host.Layer))
        {
            _host.Close();
            _host = null;
        }
        // The relay only learns a cursor color when a viewer connects.
        if (_viewer != null && (next.Viewer == null || next.Viewer.Layer != _viewer.Layer || next.Viewer.CursorColor != _viewer.CursorColor))
        {
            var old = _viewer;
            _viewer = null;
            old.Close();
        }
        if (next.HasHost)
        {
            if (_host != null) _host.Apply(next);
            else
            {
                // This context reads stdin once for every layer.
                _host = new OverlayForm(next) { WatchStdin = false };
                _host.Show();
            }
        }
        if (next.Viewer == null) return;
        if (_viewer != null) _viewer.Apply(next);
        else if (next.Viewer.Layer == 0 || next.Viewer.Layer != _endedViewer)
        {
            var viewer = new ViewerOverlayForm(next);
            viewer.FormClosed += (_, _) =>
            {
                // It ended by itself. The launcher was told and joins again with a new layer.
                if (_viewer != viewer) return;
                _viewer = null;
                _endedViewer = viewer.Layer;
            };
            _viewer = viewer;
            viewer.Show();
        }
    }

    private void ReadUpdates()
    {
        try
        {
            // The parent keeps stdin open while the overlay should live; EOF means shutdown.
            while (Console.In.ReadLine() is string line)
            {
                try
                {
                    var payload = StartupPayload.Parse(line);
                    OnUi(() => Show(payload));
                }
                catch (Exception ex) when (ex is FormatException or JsonException or InvalidOperationException or KeyNotFoundException)
                {
                    Program.Log("Ignored an overlay update: " + ex.Message);
                }
            }
        }
        catch
        {
            // Treat a broken pipe as EOF.
        }
        OnUi(() =>
        {
            _host?.Close();
            _viewer?.Close();
            ExitThread();
        });
    }

    private void OnUi(Action action)
    {
        try { _ui.BeginInvoke(action); }
        catch (InvalidOperationException) { /* Already shutting down. */ }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _ui.Dispose();
        base.Dispose(disposing);
    }
}

public static class Program
{
    [STAThread]
    public static int Main()
    {
        try
        {
            // The launcher writes JSON lines with connection details and keeps stdin open until shutdown.
            string? line = Console.In.ReadLine();
            if (string.IsNullOrWhiteSpace(line))
            {
                Log("No startup payload received on stdin.");
                return 2;
            }

            StartupPayload payload = StartupPayload.Parse(line);

            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            // No error dialogs from an invisible window. Exit, and the launcher starts a fresh overlay.
            Application.ThreadException += (_, e) =>
            {
                Log("Overlay failed: " + e.Exception);
                Environment.Exit(1);
            };

            using var context = new OverlayContext();
            context.Start(payload);
            Application.Run(context);
            return 0;
        }
        catch (Exception ex)
        {
            Log($"Startup failed: {ex.Message}");
            return 1;
        }
    }

    internal static void Log(string message)
    {
        try
        {
            Console.Error.WriteLine($"[{DateTime.Now:HH:mm:ss}] [LookHereOverlay] {message}");
        }
        catch
        {
            // No stderr available.
        }
    }
}
