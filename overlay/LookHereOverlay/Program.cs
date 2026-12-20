using System.Windows.Forms;

namespace LookHereOverlay;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        try
        {
            // The host writes one JSON line with connection details, then keeps stdin open until shutdown.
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

            using var form = new OverlayForm(payload);
            Application.Run(form);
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
