using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;

namespace LookHere;

internal sealed record DiscordToken(string AccessToken, string? RefreshToken, long ExpiresAtMs, string ClientId);

/// <summary>
/// Optional Discord OAuth2 sign-in with Authorization Code + PKCE (public client, no client secret).
/// The browser returns to a loopback listener on this PC only. Tokens are stored with Windows DPAPI
/// for the current user. Only the access token leaves this PC, encrypted, for the official relay's sign-in check.
/// </summary>
internal sealed class DiscordAuth
{
    private static readonly HttpClient Http = CreateClient();

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB { public int cbData; public IntPtr pbData; }

    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptProtectData(ref DATA_BLOB pDataIn, string? szDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);
    [DllImport("crypt32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUnprotectData(ref DATA_BLOB pDataIn, IntPtr ppszDataDescr, ref DATA_BLOB pOptionalEntropy,
        IntPtr pvReserved, IntPtr pPromptStruct, int dwFlags, out DATA_BLOB pDataOut);
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("LookHere.Discord.v1");
    private readonly string _file;
    private readonly HttpClient _http;
    private DiscordToken? _token;
    private bool _loaded;
    private int _generation;

    /// <param name="discord">Test hook: answers in place of Discord.</param>
    public DiscordAuth(string? file = null, HttpMessageHandler? discord = null)
    {
        _file = file ?? Path.Combine(Install.Root, "discord.dat");
        _http = discord == null ? Http : CreateClient(discord);
    }

    private static HttpClient CreateClient(HttpMessageHandler? handler = null)
    {
        var client = new HttpClient(handler ?? new HttpClientHandler()) { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LookHere/" + Install.VersionOf("launcher"));
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    }

    internal static byte[] Protect(byte[] plain)
    {
        GCHandle dataHandle = GCHandle.Alloc(plain, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = plain.Length, pbData = dataHandle.AddrOfPinnedObject() };
            var entropy = new DATA_BLOB { cbData = Entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };
            if (!CryptProtectData(ref input, "LookHere Discord sign-in", ref entropy, IntPtr.Zero, IntPtr.Zero, 0x1, out var output))
                throw new InvalidOperationException("Could not protect sign-in data.");
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally { LocalFree(output.pbData); }
        }
        finally
        {
            dataHandle.Free();
            entropyHandle.Free();
        }
    }

    internal static byte[] Unprotect(byte[] cipher)
    {
        GCHandle dataHandle = GCHandle.Alloc(cipher, GCHandleType.Pinned);
        GCHandle entropyHandle = GCHandle.Alloc(Entropy, GCHandleType.Pinned);
        try
        {
            var input = new DATA_BLOB { cbData = cipher.Length, pbData = dataHandle.AddrOfPinnedObject() };
            var entropy = new DATA_BLOB { cbData = Entropy.Length, pbData = entropyHandle.AddrOfPinnedObject() };
            if (!CryptUnprotectData(ref input, IntPtr.Zero, ref entropy, IntPtr.Zero, IntPtr.Zero, 0x1, out var output))
                throw new InvalidDataException("Sign-in data could not be read.");
            try
            {
                var result = new byte[output.cbData];
                Marshal.Copy(output.pbData, result, 0, output.cbData);
                return result;
            }
            finally { LocalFree(output.pbData); }
        }
        finally
        {
            dataHandle.Free();
            entropyHandle.Free();
        }
    }

    internal void SaveToken(DiscordToken token)
    {
        _generation++;
        _token = token;
        _loaded = true;
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var plain = JsonSerializer.SerializeToUtf8Bytes(token, JsonSerializerOptions.Web);
        using var batch = new FileBatch();
        batch.Write(_file, Protect(plain));
        batch.Commit();
    }

    internal DiscordToken? LoadToken()
    {
        if (_loaded) return _token;
        _token = null;
        try
        {
            if (File.Exists(_file))
            {
                var plain = Unprotect(File.ReadAllBytes(_file));
                var token = JsonSerializer.Deserialize<DiscordToken>(plain, JsonSerializerOptions.Web);
                if (token != null && !string.IsNullOrEmpty(token.AccessToken) && token.ClientId.Length > 0) _token = token;
            }
            _loaded = true;
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            Install.Log("Discord token load failed: " + ex.Message);
            _loaded = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Busy, for example during a virus scan. The next look reads it again.
            Install.Log("Discord token is not readable right now: " + ex.Message);
        }
        return _token;
    }

    public bool SignedIn => LoadToken() != null;

    public void SignOut()
    {
        _generation++;
        _token = null;
        _loaded = true;
        try { if (File.Exists(_file)) File.Delete(_file); } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    /// <summary>Returns a usable access token for the configured Discord application, refreshing it when needed.</summary>
    public async Task<string?> ValidAccessTokenAsync(string clientId, CancellationToken ct)
    {
        var token = LoadToken();
        if (token == null) return null;
        if (!string.Equals(token.ClientId, clientId, StringComparison.Ordinal))
        {
            // The relay now uses a different Discord application: the old token is useless.
            SignOut();
            return null;
        }
        if (DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() < token.ExpiresAtMs) return token.AccessToken;
        return await RefreshAsync(clientId, ct);
    }

    /// <summary>Forces a refresh after the relay rejects the access token. Returns null when re-sign-in is needed.</summary>
    public async Task<string?> RefreshAsync(string clientId, CancellationToken ct)
    {
        var token = LoadToken();
        if (token == null || string.IsNullOrEmpty(token.RefreshToken)) { SignOut(); return null; }
        int generation = _generation;
        try
        {
            var next = await TokenRequest(new Dictionary<string, string>
            {
                ["client_id"] = clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = token.RefreshToken!
            }, ct);
            // A sign-out or newer sign-in that finished during the request wins; never save over it.
            if (generation != _generation) return null;
            try { SaveToken(new DiscordToken(next.AccessToken, next.RefreshToken ?? token.RefreshToken, ExpiryFrom(next.ExpiresIn), clientId)); }
            catch (Exception ex)
            {
                // Still signed in for as long as LookHere runs.
                Install.Log("Could not store the renewed Discord sign-in: " + ex.Message);
            }
            return next.AccessToken;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or IOException or JsonException or InvalidDataException)
        {
            // Only a clear refusal from Discord ends the sign-in.
            throw RelayApi.DiscordSilent();
        }
        catch (Exception)
        {
            Install.Log("Discord token refresh rejected");
            if (generation == _generation) SignOut();
            return null;
        }
    }

    private sealed record TokenResponse(string AccessToken, string? RefreshToken, double ExpiresIn);

    private static long ExpiryFrom(double expiresIn) =>
        DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + (long)Math.Max(60, expiresIn) * 1000 - 30000;

    private async Task<TokenResponse> TokenRequest(Dictionary<string, string> form, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, Standalone.TokenEndpoint) { Content = new FormUrlEncodedContent(form) };
        using var response = await _http.SendAsync(request, ct);
        string text = await response.Content.ReadAsStringAsync(ct);
        if ((int)response.StatusCode is 400 or 401)
            throw new InvalidOperationException("Discord token request failed (" + (int)response.StatusCode + ").");
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Discord is not answering right now (" + (int)response.StatusCode + "). Try again in a moment.");
        using var doc = JsonDocument.Parse(text);
        var root = doc.RootElement;
        string access = root.TryGetProperty("access_token", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() ?? "" : "";
        if (access.Length < 20) throw new InvalidDataException("Discord token response is incomplete.");
        string? refresh = root.TryGetProperty("refresh_token", out var r) && r.ValueKind == JsonValueKind.String ? r.GetString() : null;
        double expires = root.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double parsed) ? parsed : 3600;
        return new TokenResponse(access, refresh, expires);
    }

    /// <summary>Runs the full browser sign-in: opens Discord, waits for the loopback callback and stores tokens.</summary>
    public async Task SignInAsync(string clientId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(clientId) || !clientId.All(char.IsAsciiDigit))
            throw new InvalidOperationException("Discord sign-in is not configured on the relay.");
        // Keep any previous token until the new sign-in succeeds.
        string verifier = Standalone.NewPkceVerifier();
        string state = Standalone.NewOAuthState();
        int port = new Uri(Standalone.RedirectUri).Port;
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var callback = WaitForCallbackAsync(port, state, waitCts.Token);
        string url = Standalone.AuthorizeUrl(clientId, Standalone.PkceChallenge(verifier), state);
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            waitCts.Cancel();
            try { await callback; } catch { /* stop the loopback listener */ }
            throw new InvalidOperationException("Could not open the web browser: " + ex.Message);
        }
        string? code, error;
        try
        {
            (code, error) = await callback;
        }
        catch (SocketException)
        {
            throw new IOException("Port " + port + " is busy. Close the other program and try again.");
        }
        if (string.IsNullOrEmpty(code))
        {
            throw new InvalidOperationException(error switch
            {
                "timeout" => "Discord sign-in timed out.",
                "access_denied" => "Discord sign-in was cancelled.",
                "state" => "Discord sign-in response did not match. Try again.",
                _ => "Discord sign-in did not complete. Try again."
            });
        }
        var token = await TokenRequest(new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = Standalone.RedirectUri,
            ["code_verifier"] = verifier
        }, ct);
        SaveToken(new DiscordToken(token.AccessToken, token.RefreshToken, ExpiryFrom(token.ExpiresIn), clientId));
    }

    private static async Task<(string? Code, string? Error)> WaitForCallbackAsync(int port, string expectedState, CancellationToken ct)
    {
        var listener = new TcpListener(System.Net.IPAddress.Loopback, port);
        listener.Start();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                using var stream = client.GetStream();
                var received = new StringBuilder();
                var buffer = new byte[8192];
                while (received.Length < 8192)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(), timeout.Token);
                    if (read <= 0) break;
                    received.Append(Encoding.ASCII.GetString(buffer, 0, read));
                    if (received.ToString().Contains("\r\n\r\n", StringComparison.Ordinal)) break;
                }
                string requestLine = received.ToString().Split("\r\n")[0];
                string[] parts = requestLine.Split(' ');
                string target = parts.Length >= 2 ? parts[1] : "";
                if (parts[0] != "GET" || !target.StartsWith("/callback?", StringComparison.Ordinal))
                {
                    await RespondAsync(stream, 404, "Not found", "");
                    continue;
                }
                var query = ParseQuery(target);
                query.TryGetValue("state", out string? state);
                query.TryGetValue("code", out string? code);
                query.TryGetValue("error", out string? error);
                if (!string.Equals(state, expectedState, StringComparison.Ordinal))
                {
                    await RespondAsync(stream, 400, "Sign-in failed", "The response did not match this sign-in attempt. Return to LookHere and try again.");
                    return (null, "state");
                }
                if (!string.IsNullOrEmpty(error) || string.IsNullOrEmpty(code))
                {
                    await RespondAsync(stream, 400, "Sign-in cancelled", "You can close this tab and return to LookHere.");
                    return (null, string.IsNullOrEmpty(error) ? "cancelled" : error);
                }
                await RespondAsync(stream, 200, "Signed in to LookHere", "You can close this tab and return to LookHere.");
                return (code, null);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (null, "timeout");
        }
        finally
        {
            listener.Stop();
        }
    }

    private static async Task RespondAsync(NetworkStream stream, int status, string title, string message)
    {
        string safeTitle = System.Net.WebUtility.HtmlEncode(title);
        string safeMessage = System.Net.WebUtility.HtmlEncode(message);
        string body = "<!doctype html><html><head><meta charset=\"utf-8\"><title>" + safeTitle
            + "</title></head><body style=\"font-family:Segoe UI,sans-serif;background:#171820;color:#f2f2fc;padding:48px\"><h2>"
            + safeTitle + "</h2><p>" + safeMessage + "</p></body></html>";
        byte[] bodyBytes = Encoding.UTF8.GetBytes(body);
        string reason = status switch { 200 => "OK", 400 => "Bad Request", _ => "Not Found" };
        string head = "HTTP/1.1 " + status + " " + reason + "\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: "
            + bodyBytes.Length + "\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head));
        await stream.WriteAsync(bodyBytes);
        await stream.FlushAsync();
    }

    private static Dictionary<string, string> ParseQuery(string target)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        int index = target.IndexOf('?');
        if (index < 0) return result;
        string query = target[(index + 1)..];
        int hash = query.IndexOf('#');
        if (hash >= 0) query = query[..hash];
        foreach (string pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = pair.IndexOf('=');
            string key = eq >= 0 ? pair[..eq] : pair;
            string value = eq >= 0 ? pair[(eq + 1)..] : "";
            try
            {
                result[Uri.UnescapeDataString(key.Replace('+', ' '))] = Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            catch (UriFormatException) { }
        }
        return result;
    }
}
