using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LookHere;

static class Program
{
    [STAThread]
    static int Main(string[] args)
    {
        try
        {
            if (args is ["--overlay"]) return LookHereOverlay.Program.Main();
            if (args is ["--swap", var pid, var hash]) { Updates.Swap(int.Parse(pid), hash); return 0; }
            if (args is ["--remove"]) { Install.Uninstall(true); return 0; }
            using var mutex = new Mutex(true, @"Local\LookHereLauncher", out var owner);
            using var show = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\LookHereShow");
            if (!owner) { show.Set(); return 0; }
            Directory.CreateDirectory(Install.Root);
            System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
            var app = new Application();
            var window = new MainWindow();
#if DEBUG
            if (args is ["--screens"])
            {
                window.ShowActivated = false;
                window.Left = -2000;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Preview(0);
                window.Show();
                foreach (var (page, file) in new[] { (0, "streams"), (1, "settings"), (2, "updates") })
                {
                    window.Preview(page);
                    window.UpdateLayout();
                    var target = new RenderTargetBitmap(940, 660, 96, 96, PixelFormats.Pbgra32);
                    target.Render(window);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(target));
                    using var output = File.Create("assets/" + file + ".png");
                    encoder.Save(output);
                }
                return 0;
            }
#endif
            ThreadPool.RegisterWaitForSingleObject(show, (_, _) => window.Dispatcher.InvokeAsync(window.Restore), null, -1, false);
            if (window.StartsInTray(args))
            {
                // Windows may start LookHere behind the lock screen, where a window is not drawn. Nothing waits for that.
                new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                window.Dispatcher.InvokeAsync(() => window.Begin(args));
                return app.Run();
            }
            window.ContentRendered += Ready;
            void Ready(object? sender, EventArgs e)
            {
                window.ContentRendered -= Ready;
                if (args is ["--updated", var name]) EventWaitHandle.OpenExisting(name).Set();
                window.Begin(args);
            }
            return app.Run(window);
        }
        catch (Exception ex)
        {
            Install.Log(ex.ToString());
            if (!args.Contains("--updated") && !args.Contains("--remove"))
                MessageBox.Show(ex.Message, "LookHere", MessageBoxButton.OK, MessageBoxImage.Error);
            return 1;
        }
    }
}
