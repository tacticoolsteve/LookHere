using System.Windows.Forms;

namespace LookHereOverlay;

internal sealed class OverlayContext : ApplicationContext
{
    private readonly Form[] _forms;
    private int _closed;

    public OverlayContext(Form[] forms)
    {
        _forms = forms;
        foreach (var form in forms)
        {
            form.FormClosed += (_, _) =>
            {
                if (Interlocked.Increment(ref _closed) >= _forms.Length)
                {
                    ExitThread();
                    return;
                }
                foreach (var other in _forms)
                {
                    if (other == form || other.IsDisposed) continue;
                    try { other.Close(); } catch { /* already gone */ }
                }
            };
        }
    }

    public void Start()
    {
        foreach (var form in _forms) form.Show();
        StartStdinWatcher();
    }

    private void StartStdinWatcher()
    {
        var thread = new Thread(() =>
        {
            try
            {
                // The parent keeps stdin open while the overlay should live; EOF means shutdown.
                while (Console.In.ReadLine() != null) { }
            }
            catch
            {
                // Treat a broken pipe as EOF.
            }
            foreach (var form in _forms)
            {
                try
                {
                    if (form.IsHandleCreated)
                        form.BeginInvoke(new Action(() => { if (!form.IsDisposed) form.Close(); }));
                }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
        })
        {
            IsBackground = true,
            Name = "LookHereOverlayStdin"
        };
        thread.Start();
    }
}

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            // The launcher writes one JSON line with connection details, then keeps stdin open until shutdown.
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

            var forms = new List<Form>();
            if (payload.HasHost)
            {
                // The launcher watches stdin once for every layer.
                forms.Add(new OverlayForm(payload) { WatchStdin = false });
            }
            if (payload.Viewer != null)
            {
                forms.Add(new ViewerOverlayForm(payload));
            }
            if (forms.Count == 0)
            {
                Log("Startup payload has no overlay layer.");
                return 2;
            }

            using var context = new OverlayContext(forms.ToArray());
            context.Start();
            Application.Run(context);
            return 0;
        }
        catch (Exception ex)
        {
            Log($"Startup failed: {ex.Message}");
            return 1;
        }
    }

    private static void Log(string message)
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
