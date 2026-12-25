global using System;
global using System.Collections.Generic;
global using System.Diagnostics;
global using System.IO;
global using System.Linq;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Threading;
global using System.Threading.Tasks;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace LookHere;

// Each file is staged on its destination volume before the atomic rename.
// Keep backups until all writes and the Vencord installer have succeeded.
sealed class FileBatch : IDisposable
{
    readonly Stack<Action> undo = new();
    readonly List<string> scratch = [];
    public void Remember(string path)
    {
        if (!File.Exists(path)) { undo.Push(() => File.Delete(path)); return; }
        var backup = path + "." + Guid.NewGuid().ToString("N") + ".bak";
        File.Copy(path, backup);
        scratch.Add(backup);
        undo.Push(() => File.Move(backup, path, true));
    }

    public void Write(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var next = path + "." + Guid.NewGuid().ToString("N") + ".part";
        scratch.Add(next);
        File.WriteAllBytes(next, bytes);
        if (File.Exists(path))
        {
            var backup = next + ".bak";
            File.Replace(next, path, backup);
            scratch.Add(backup);
            undo.Push(() => File.Move(backup, path, true));
        }
        else
        {
            File.Move(next, path);
            undo.Push(() => File.Delete(path));
        }
    }

    public void Text(string path, string text) => Write(path, Encoding.UTF8.GetBytes(text));
    public void Commit() => undo.Clear();

    public void Dispose()
    {
        List<Exception> errors = [];
        // Windows can hold a program's file for a moment after the program ended.
        var patience = Stopwatch.StartNew();
        while (undo.TryPop(out var restore))
        {
            while (true)
            {
                try { restore(); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && patience.ElapsedMilliseconds < 5000) { Thread.Sleep(100); }
                catch (Exception ex) { errors.Add(ex); break; }
            }
        }
        if (errors.Count != 0) throw new AggregateException("Rollback incomplete. Backups retained.", errors);
        foreach (var file in scratch) try { File.Delete(file); } catch (IOException) { }
    }
}

record Discord(string Root, string Version, string Asar)
{
    public string Name => Path.GetFileName(Root);
    public string Original => Path.Combine(Path.GetDirectoryName(Asar)!, "_app.asar");
    public string? Patcher
    {
        get
        {
            if (!File.Exists(Asar) || new FileInfo(Asar).Length > 65536) return null;
            var match = Regex.Match(File.ReadAllText(Asar), @"require\(""([^""]+patcher\.js)""\)");
            return match.Success ? match.Groups[1].Value.Replace(@"\\", @"\") : null;
        }
    }
    public bool Managed => Install.Same(Patcher, Install.Patcher);
    public void Launch()
    {
        var update = Path.Combine(Root, "Update.exe");
        if (!File.Exists(update)) throw new IOException("Discord updater is missing. Repair Discord first.");
        Process.Start(new ProcessStartInfo(update) { ArgumentList = { "--processStart", Name + ".exe" } });
    }

    public static Discord? Detect()
    {
        var options = new List<Discord>();
        foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
        {
            var root = Path.Combine(Install.Local, name);
            if (!Directory.Exists(root)) continue;
            var folder = Directory.GetDirectories(root, "app-*").OrderDescending(StringComparer.Ordinal)
                .FirstOrDefault(d => File.Exists(Path.Combine(d, "resources", "app.asar")));
            if (folder != null) options.Add(new(root, Path.GetFileName(folder)[4..], Path.Combine(folder, "resources", "app.asar")));
        }
        return options.FirstOrDefault(d => d.Managed) ?? options.FirstOrDefault();
    }
}

static class Install
{
    public static readonly string Local = Environment.GetEnvironmentVariable("LOCALAPPDATA")!;
    public static readonly string Root = Path.Combine(Local, "LookHere");
    public static readonly string VC = Path.Combine(Root, "Vencord");
    public static readonly string Patcher = Path.Combine(VC, "dist", "patcher.js");
    public static readonly string Overlay = Path.Combine(Root, "LookHereOverlay.exe");
    public static readonly string App = AppContext.BaseDirectory;
    public static readonly string Standard = Path.Combine(Environment.GetEnvironmentVariable("APPDATA")!, "Vencord");
    public static readonly string Config = Path.Combine(Environment.GetEnvironmentVariable("VENCORD_USER_DATA_DIR") ?? Standard, "settings", "settings.json");
    static readonly string Cli = Path.Combine(VC, "Installer", "VencordInstallerCli.exe");
    static readonly string Previous = Path.Combine(Root, "prior-vencord.asar");
    static readonly string VersionFile = Path.Combine(VC, "lookhere.json");
    static readonly string[] Files = ["dist/patcher.js","dist/renderer.js","dist/renderer.css","dist/preload.js","dist/package.json",
        "dist/renderer.js.LEGAL.txt","dist/patcher.js.LEGAL.txt","Installer/VencordInstallerCli.exe","lookhere.json"];
    public static bool Same(string? a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    public static JsonObject Load(string file) => File.Exists(file)
        ? JsonNode.Parse(File.ReadAllText(file))?.AsObject() ?? throw new InvalidDataException("Empty settings file.")
        : new JsonObject();

    /// <summary>LookHere's own settings. A damaged file is set aside, so the app still opens, with defaults.</summary>
    public static JsonObject LoadOrReset(string file)
    {
        try { return Load(file); }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException)
        {
            Log(Path.GetFileName(file) + " was damaged. Using defaults: " + ex.Message);
            try { File.Move(file, file + ".damaged", true); }
            catch (Exception move) when (move is IOException or UnauthorizedAccessException) { }
            return new JsonObject();
        }
    }

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(Root);
            var file = Path.Combine(Root, "launcher.log");
            if (File.Exists(file) && new FileInfo(file).Length > 262144) File.Move(file, file + ".old", true);
            File.AppendAllText(file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss zzz} {message}\n");
        }
        catch { }
    }

    public static string VencordVersion(Discord? discord)
    {
        var patch = discord?.Patcher ?? Path.Combine(Standard, "dist", "patcher.js");
        if (!File.Exists(patch)) return "Not detected";
        if (Same(patch, Patcher) && File.Exists(VersionFile))
        {
            try { return Load(VersionFile)["vencord"]?.ToString() ?? "Custom build"; }
            catch (JsonException) { return "Repair required"; }
        }
        var line = File.ReadLines(patch).FirstOrDefault() ?? "";
        return line.StartsWith("// Vencord ") ? "Build " + line[11..].Trim() : "Custom build";
    }

    public static string? VersionOf(string component)
    {
        if (component == "launcher") return typeof(Install).Assembly.GetName().Version!.ToString(3);
        if (component == "overlay") return File.Exists(Overlay)
            ? FileVersionInfo.GetVersionInfo(Overlay).ProductVersion?.Split('+')[0] : null;
        if (!File.Exists(Patcher)) return null;
        if (!File.Exists(VersionFile)) return "0.1.0";
        try
        {
            var version = Load(VersionFile)["version"]?.ToString();
            return Version.TryParse(version, out _) ? version : null;
        }
        catch (JsonException) { return null; }
    }

    static bool Ours(Process p)
    {
        try { return p.MainModule?.FileName?.StartsWith(Local + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) == true; }
        catch { return false; }
    }

    static bool Exited(Process p)
    {
        try { return p.HasExited; }
        catch { return true; }
    }

    static List<Process> DiscordProcesses()
    {
        var list = new List<Process>();
        foreach (var name in new[] { "Discord", "DiscordPTB", "DiscordCanary" })
        {
            Process[] found;
            try { found = Process.GetProcessesByName(name); } catch { continue; }
            foreach (var p in found)
            {
                if (Ours(p)) list.Add(p);
                else p.Dispose();
            }
        }
        return list;
    }

    static List<Process> OverlayProcesses()
    {
        var list = new List<Process>();
        Process[] found;
        try { found = Process.GetProcessesByName("LookHereOverlay"); } catch { return list; }
        foreach (var p in found)
        {
            if (Ours(p)) list.Add(p);
            else p.Dispose();
        }
        return list;
    }

    static bool OverlayStopped()
    {
        foreach (var p in OverlayProcesses())
            using (p)
                if (!Exited(p)) return false;
        return true;
    }

    static bool WaitUntil(Func<bool> done, int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            if (done()) return true;
            Thread.Sleep(100);
        }
        return done();
    }

    static void KillAll(IEnumerable<Process> processes)
    {
        foreach (var p in processes)
        {
            try { if (!Exited(p)) p.Kill(); } catch { /* already gone */ }
        }
    }

    public static bool DiscordRunning()
    {
        var running = false;
        foreach (var p in DiscordProcesses()) using (p) if (!Exited(p)) running = true;
        return running;
    }

    /// <summary>Closes Discord and the overlay so their files can be replaced. Returns true when Discord was running.</summary>
    public static bool CloseDiscord()
    {
        bool wasRunning = DiscordRunning();
        if (wasRunning)
        {
            var processes = DiscordProcesses();
            try
            {
                // Ask the windows to close first, then terminate anything that stays open.
                foreach (var p in processes) try { if (!Exited(p) && p.MainWindowHandle != 0) p.CloseMainWindow(); } catch { }
                if (!WaitUntil(() => processes.All(Exited), 1500))
                {
                    KillAll(processes);
                    KillAll(DiscordProcesses());
                    WaitUntil(() => !DiscordRunning(), 10000);
                }
            }
            finally { foreach (var p in processes) p.Dispose(); }
        }
        // The overlay exits when Discord closes; stop any remaining overlay process.
        if (!WaitUntil(OverlayStopped, 1500))
        {
            foreach (var p in OverlayProcesses())
                using (p) try { if (!Exited(p)) p.Kill(); } catch { }
            WaitUntil(OverlayStopped, 4000);
        }
        if (DiscordRunning() || !OverlayStopped())
            throw new IOException("Discord or the LookHere overlay did not close. Quit Discord from the system tray and try again.");
        return wasRunning;
    }

    public static bool LaunchDiscord()
    {
        try
        {
            var discord = Discord.Detect();
            if (discord == null) return false;
            discord.Launch();
            return true;
        }
        catch (Exception ex)
        {
            Log("Discord restart failed: " + ex.Message);
            return false;
        }
    }

    /// <summary>Starts Discord again after a change. Returns false when Discord was not running before or cannot start.</summary>
    public static bool RestartDiscord(bool wasRunning) => wasRunning && !DiscordRunning() && LaunchDiscord();

    public static void RequireClosed()
    {
        foreach (var p in DiscordProcesses())
            using (p)
                if (!Exited(p)) throw new IOException("Quit Discord from the system tray and stop sharing before applying changes.");
        if (!OverlayStopped()) throw new IOException("Quit Discord from the system tray and stop sharing before applying changes.");
    }

    public static JsonObject LegacyOptions()
    {
        var file = File.Exists(Config) ? Config : Path.Combine(VC, "settings", "settings.json");
        return Load(file)["plugins"]?["LookHere"]?.DeepClone().AsObject() ?? new();
    }

    private static string PointerFile => Path.Combine(Root, "pointer.json");

    public static JsonObject Options()
    {
        if (File.Exists(PointerFile)) return LoadOrReset(PointerFile);
        var options = new JsonObject();
        if (File.Exists(Patcher))
        {
            JsonObject previous;
            // Vencord's file is not ours to repair.
            try { previous = LegacyOptions(); }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or InvalidOperationException) { return options; }
            foreach (var key in new[] { "holdHotkey", "scale", "showNames", "dot" })
                if (previous[key] != null) options[key] = previous[key]!.DeepClone();
        }
        return options;
    }

    public static void SaveOptions(FileBatch batch, JsonObject changes)
    {
        var current = Options();
        foreach (var (key, value) in changes) current[key] = value?.DeepClone();
        batch.Text(PointerFile, current.ToJsonString());
    }

    static void RemoveLegacyLoader(FileBatch batch, Discord discord)
    {
        batch.Remember(discord.Asar);
        batch.Remember(discord.Original);
        var info = new ProcessStartInfo(Cli)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            ArgumentList = { "--uninstall", "--location", discord.Root }
        };
        info.Environment["VENCORD_DEV_INSTALL"] = "1";
        info.Environment["VENCORD_USER_DATA_DIR"] = VC;
        using var process = Process.Start(info)!;
        if (!process.WaitForExit(90000)) { process.Kill(); process.WaitForExit(); throw new TimeoutException("Vencord setup timed out."); }
        if (process.ExitCode != 0 || discord.Managed || !File.Exists(discord.Asar))
            throw new IOException("Vencord setup failed. Make sure a running Discord or the LookHere overlay is fully closed, then run Repair again.");
    }

    public static void Uninstall(bool removeStartup = false)
    {
        var discord = Discord.Detect();
        using var batch = new FileBatch();
        if (discord?.Managed == true)
        {
            RequireClosed();
            if (!File.Exists(PointerFile)) SaveOptions(batch, new JsonObject());
            if (File.Exists(Previous) && File.Exists(Path.Combine(Standard, "dist", "patcher.js")))
                batch.Write(discord.Asar, File.ReadAllBytes(Previous));
            else RemoveLegacyLoader(batch, discord);
        }
        foreach (var file in Files.Select(n => Path.Combine(VC, n)).Append(Overlay).Append(Previous))
        {
            if (!File.Exists(file)) continue;
            batch.Remember(file);
            File.Delete(file);
        }
        if (removeStartup)
        {
            // A full uninstall also removes the stored Discord sign-in token.
            var token = Path.Combine(Root, "discord.dat");
            if (File.Exists(token)) { batch.Remember(token); File.Delete(token); }
        }
        batch.Commit();
        if (removeStartup)
        {
            var path = Path.Combine(Root, "launcher.json");
            if (File.Exists(path))
            {
                Startup(false);
                var prefs = Load(path);
                prefs["startup"] = false;
                using var change = new FileBatch();
                change.Text(path, prefs.ToJsonString());
                change.Commit();
            }
        }
    }

    /// <summary>Tests use their own key.</summary>
    internal static string StartupKey = @"Software\Microsoft\Windows\CurrentVersion";
    // Task Manager and Windows Settings keep their own switch here. An odd first byte means off.
    static string ApprovedKey => StartupKey + @"\Explorer\StartupApproved\Run";

    public static void Startup(bool enable)
    {
        using var key = Registry.CurrentUser.CreateSubKey(StartupKey + @"\Run");
        if (enable)
        {
            key.SetValue("LookHere", "\"" + Environment.ProcessPath + "\" --startup");
            using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true);
            approved?.DeleteValue("LookHere", false);
        }
        else key.DeleteValue("LookHere", false);
    }

    /// <summary>What Windows will really do at the next sign-in.</summary>
    public static bool StartsWithWindows()
    {
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        if (approved?.GetValue("LookHere") is byte[] { Length: > 0 } state && (state[0] & 1) == 1) return false;
        return StartupTarget() is string target && File.Exists(target);
    }

    /// <summary>Points the entry to this LookHere if it is missing or its program was moved. Leaves the switch in Windows alone.</summary>
    public static void RepairStartup()
    {
        if (StartupTarget() is string target && File.Exists(target)) return;
        using var key = Registry.CurrentUser.CreateSubKey(StartupKey + @"\Run");
        key.SetValue("LookHere", "\"" + Environment.ProcessPath + "\" --startup");
    }

    static string? StartupTarget()
    {
        using var key = Registry.CurrentUser.OpenSubKey(StartupKey + @"\Run");
        return key?.GetValue("LookHere") is string command && command.Split('"') is [_, var path, ..] ? path : null;
    }
}
