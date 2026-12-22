using System.Net.Http;
using System.Security.Cryptography;

namespace LookHere;

record Component(string Version, string Url, string Sha256, string MinLauncher, int Protocol);
record Release(string Version, string Notes, Dictionary<string, Component> Components)
{
    public static Release Parse(byte[] bytes) => JsonSerializer.Deserialize<Release>(bytes, JsonSerializerOptions.Web)
        ?? throw new InvalidDataException("Invalid update manifest.");
}

internal readonly record struct UpdateCardContent(string LeftLabel, string? RightVersion, bool CanCheck, bool CanUpdate);

internal static class UpdateCard
{
    public static UpdateCardContent For(bool checking, bool updateAvailable, string? version)
    {
        if (checking) return new("Checking For Updates...", null, false, false);
        if (updateAvailable && !string.IsNullOrWhiteSpace(version)) return new("Update Now", "v" + version, false, true);
        return new("Check For Updates", null, true, false);
    }
}

static class Updates
{
    internal const string Repo = "tacticoolsteve/LookHere";
    internal static readonly Dictionary<string, string> Names = new()
    {
        ["launcher"] = "LookHere.exe"
    };
    public static readonly HttpClient Client = new() { Timeout = TimeSpan.FromSeconds(90) };
    static Updates() => Client.DefaultRequestHeaders.UserAgent.ParseAdd("LookHere/" + Install.VersionOf("launcher"));
    static string Url(string version, string asset) => $"https://github.com/{Repo}/releases/download/v{version}/{asset}";

    public static void Verify(byte[] data, string hash)
    {
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(data)), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("SHA-256 verification failed. Nothing was installed.");
    }

    public static async Task<Release> Latest()
    {
        var info = JsonNode.Parse(await Client.GetStringAsync($"https://api.github.com/repos/{Repo}/releases/latest"))!;
        var version = Version.Parse(info["tag_name"]!.ToString().TrimStart('v')).ToString(3);
        var assets = info["assets"]!.AsArray().ToDictionary(a => a!["name"]!.ToString());
        string Digest(string file)
        {
            var asset = assets[file]!;
            var digest = asset["digest"]?.ToString();
            if (asset["browser_download_url"]?.ToString() != Url(version, file) || digest?.StartsWith("sha256:") != true)
                throw new InvalidDataException("Missing trusted GitHub asset metadata.");
            return digest[7..];
        }
        var expected = Digest("manifest.json");
        var data = await Client.GetByteArrayAsync(Url(version, "manifest.json"));
        Verify(data, expected);
        var release = Release.Parse(data);
        if (release.Version != version) throw new InvalidDataException("Release tag mismatch.");
        foreach (var (key, name) in Names)
        {
            var item = release.Components[key];
            if (item.Url != Url(version, name) || !Install.Same(item.Sha256, Digest(name))
                || Version.Parse(item.Version) > Version.Parse(version) || item.Protocol != 1)
                throw new InvalidDataException($"Incompatible {key} metadata.");
        }
        return release;
    }

    public static bool Newer(string key, Component item)
    {
        var current = Install.VersionOf(key);
        return Version.TryParse(current, out var version) && version < Version.Parse(item.Version);
    }

    static async Task<byte[]> Download(Component item, Action<double> report)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
        using var response = await Client.GetAsync(item.Url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var output = new MemoryStream();
        var buffer = new byte[81920];
        var length = response.Content.Headers.ContentLength;
        long last = 0;
        while (true)
        {
            int count = await stream.ReadAsync(buffer, timeout.Token);
            if (count == 0) break;
            if (output.Length + count > 160_000_000) throw new InvalidDataException("Oversized download.");
            output.Write(buffer, 0, count);
            if (output.Length - last >= 512000)
            {
                last = output.Length;
                report(length > 0 ? last * 100.0 / length.Value : 0);
            }
        }
        var bytes = output.ToArray();
        Verify(bytes, item.Sha256);
        report(100);
        return bytes;
    }

    /// <summary>Downloads and verifies the new version. Nothing on disk changes yet.</summary>
    public static async Task<byte[]> Fetch(Release release, Action<double> report)
    {
        var item = release.Components["launcher"];
        if (item.Protocol != 1 || item.Version != release.Version ||
            Version.Parse(item.MinLauncher) > Version.Parse(Install.VersionOf("launcher")!) || !Newer("launcher", item))
            throw new InvalidDataException("No compatible newer version of LookHere.");
        return await Download(item, report);
    }

    /// <summary>Stages the verified download. A helper swaps it in as soon as this process has exited.</summary>
    public static void Apply(Release release, byte[] bytes) => BeginSwap(bytes, release.Components["launcher"]);

    static string Stage => Path.Combine(Install.App, "LookHere.next");
    static string Helper => Path.Combine(Install.App, "LookHereUpdater.exe");
    static void BeginSwap(byte[] bytes, Component item)
    {
        File.WriteAllBytes(Stage, bytes);
        if (FileVersionInfo.GetVersionInfo(Stage).ProductVersion?.Split('+')[0] != item.Version)
            throw new InvalidDataException("Unexpected launcher version.");
        File.Copy(Environment.ProcessPath!, Helper, true);
        Process.Start(new ProcessStartInfo(Helper) { ArgumentList = { "--swap", Environment.ProcessId.ToString(), item.Sha256 } });
    }

    public static void Swap(int pid, string expected)
    {
        var launcher = Path.Combine(Install.App, Names["launcher"]);
        try
        {
            try
            {
                using var old = Process.GetProcessById(pid);
                if (!old.WaitForExit(30000)) throw new TimeoutException("Launcher still open.");
            }
            catch (ArgumentException) { }
            var bytes = File.ReadAllBytes(Stage);
            Verify(bytes, expected);
            using var batch = new FileBatch();
            batch.Write(launcher, bytes);
            var name = "LookHere-" + Guid.NewGuid().ToString("N");
            using var ready = new EventWaitHandle(false, EventResetMode.AutoReset, name);
            using var next = Process.Start(new ProcessStartInfo(launcher) { ArgumentList = { "--updated", name } })!;
            var timer = Stopwatch.StartNew();
            while (!ready.WaitOne(100))
            {
                if (!next.HasExited && timer.Elapsed.TotalSeconds < 30) continue;
                if (!next.HasExited) { next.Kill(); next.WaitForExit(); }
                throw new IOException("New launcher failed startup. Reverting.");
            }
            if (next.HasExited) throw new IOException("New launcher exited during startup.");
            batch.Commit();
        }
        catch (Exception ex)
        {
            Install.Log(ex.Message);
            Process.Start(new ProcessStartInfo(launcher) { ArgumentList = { "--rollback" } });
        }
        finally { File.Delete(Stage); }
    }
}
