using Forms = System.Windows.Forms;

namespace LookHere;

/// <summary>What the overlay child should show: its JSON line and the session layers that line carries (0 = none).</summary>
internal sealed record OverlayPlan(string Json, int HostLayer, int ViewerLayer)
{
    public static readonly OverlayPlan None = new("", 0, 0);
}

internal sealed partial class StandaloneManager
{
    // ---------------------------------------------------------------------------------------------
    // Areas
    // ---------------------------------------------------------------------------------------------

    private static Area MonitorArea(int index)
    {
        try
        {
            var screens = Forms.Screen.AllScreens
                .OrderByDescending(s => s.Primary)
                .ThenBy(s => s.Bounds.X)
                .ThenBy(s => s.Bounds.Y)
                .ToArray();
            if (screens.Length == 0) return new Area(0, 0, 1280, 720);
            var bounds = screens[Math.Clamp(index - 1, 0, screens.Length - 1)].Bounds;
            return new Area(bounds.X, bounds.Y, bounds.Width, bounds.Height);
        }
        catch
        {
            return new Area(0, 0, 1280, 720);
        }
    }

    /// <summary>The desktop area the standalone host shares: a monitor, a whole window (its frame) or a custom region.</summary>
    private Area ShareRegionArea()
    {
        if (_shareMode == "region" && _shareRegion is Area region && !region.IsEmpty) return region;
        return MonitorArea(_shareMonitor);
    }

    private Area WatchArea()
    {
        if (_watchMode != "region" && _focus != null) return _focus.Bounds;
        if (_watchMode == "region" && _watchRegion is Area region && !region.IsEmpty) return region;
        return MonitorArea(_watchMonitor);
    }

    private double? ShareAspect()
    {
        if (_shareMode == "window" && _shareHwnd != 0)
        {
            var resolved = Windows.Find(_shareHwnd, _sharePid, _shareTitle);
            long hwnd = resolved?.Hwnd ?? _shareHwnd;
            int pid = resolved?.Pid ?? _sharePid;
            var frame = Windows.Frame(hwnd, pid);
            return frame is Area area && area.Height > 0 ? (double)area.Width / area.Height : null;
        }
        var shared = ShareRegionArea();
        return shared.Height > 0 ? (double)shared.Width / shared.Height : null;
    }

    // ---------------------------------------------------------------------------------------------
    // Overlay payload and process
    // ---------------------------------------------------------------------------------------------

    private DateTime _hostOverlayDeadline = DateTime.MaxValue;
    private bool _hostOverlayReady;
    internal static bool NeedsOverlayRecovery(bool stopping, DateTime deadline, DateTime now) =>
        !stopping && deadline != DateTime.MaxValue && now >= deadline;

    private static double OptionDouble(JsonObject options, string key, double fallback)
    {
        try
        {
            if (options[key] is not JsonValue value) return fallback;
            if (value.TryGetValue(out double d)) return d;
            if (value.TryGetValue(out int i)) return i;
            return fallback;
        }
        catch { return fallback; }
    }

    private static bool OptionBool(JsonObject options, string key, bool fallback)
    {
        try { return options[key]?.GetValue<bool>() ?? fallback; } catch { return fallback; }
    }

    /// <summary>
    /// One JSON line for the overlay child. Host and viewer layers travel together so one overlay
    /// process provides simultaneous sharing and viewing. Session tokens go over stdin only.
    /// A layer stays for as long as its relay session does. Lost connections and hidden videos do not remove it.
    /// </summary>
    private OverlayPlan BuildOverlayPlan()
    {
        bool hostPart = _host is { SessionId.Length: > 0, OverlayToken.Length: > 0 };
        var viewer = _viewer is { SessionId.Length: > 0, ViewerToken.Length: > 0 } ? _viewer : null;
        if (!hostPart && viewer == null) return OverlayPlan.None;

        JsonObject options;
        try { options = Install.Options(); } catch { options = new JsonObject(); }
        double scale = Math.Clamp(OptionDouble(options, "scale", 1), 0.6, 2);
        bool dot = OptionBool(options, "dot", false);
        bool showNames = OptionBool(options, "showNames", true);
        bool drawing = OptionBool(options, "drawing", true);
        string hotkey = options["holdHotkey"]?.ToString() ?? "ShiftLeft";

        var root = new JsonObject
        {
            ["wsUrl"] = Relay.WebSocketUrl,
            ["monitor"] = Math.Clamp(hostPart ? _shareMonitor : _watchMonitor, 1, 16)
        };
        if (hostPart)
        {
            var host = _host!;
            root["layer"] = host.Layer;
            root["sessionId"] = host.SessionId;
            root["overlayToken"] = host.OverlayToken;
            if (_shareMode == "window" && _shareHwnd != 0)
            {
                var resolved = Windows.Find(_shareHwnd, _sharePid, _shareTitle);
                root["hwnd"] = resolved?.Hwnd ?? _shareHwnd;
                root["pid"] = resolved?.Pid ?? _sharePid;
                root["windowTitle"] = resolved?.Title ?? _shareTitle;
            }
            else
            {
                root["region"] = ShareRegionArea().ToJson();
            }
        }
        if (viewer != null)
        {
            string cursorName;
            lock (_prefs) cursorName = PrefString(_prefs, "cursorColor", CursorColors.Default);
            var cursorColor = CursorColors.Palette.GetValueOrDefault(cursorName, CursorColors.Palette[CursorColors.Default]);
            // Aspect is not part of the payload: the viewer layer receives it from the relay (ready/meta).
            root["viewer"] = new JsonObject
            {
                ["layer"] = viewer.Layer,
                ["paused"] = !HasWatchArea,
                ["sessionId"] = viewer.SessionId,
                ["viewerToken"] = viewer.ViewerToken,
                ["cursorColor"] = cursorColor,
                ["wsUrl"] = Relay.WebSocketUrl,
                ["area"] = WatchArea().ToJson(),
                ["focusWindow"] = _watchMode != "region" ? _focus?.Hwnd : null,
                ["hotkeyVk"] = Standalone.VirtualKey(hotkey),
                ["pingVk"] = Standalone.VirtualKey(options["pingKey"]?.ToString() ?? "VK:4"),
                ["drawVk"] = Standalone.VirtualKey(options["drawKey"]?.ToString() ?? "VK:4"),
                ["independentActions"] = OptionBool(options, "independentActions", false),
                ["requireDiscordFocus"] = true
            };
        }
        root["scale"] = Math.Round(scale, 2);
        root["dot"] = dot;
        root["showNames"] = showNames;
        root["drawing"] = drawing;
        return new OverlayPlan(root.ToJsonString(), hostPart ? _host!.Layer : 0, viewer?.Layer ?? 0);
    }

    private bool SyncOverlay(DateTime now)
    {
        bool changed = false;
        var process = _overlayProcess;
        if (process != null && HasExited(process))
        {
            CleanupOverlay(process);
            process = null;
            changed = true;
        }
        if (_overlayDirty)
        {
            _overlayDirty = false;
            _overlayDesired = BuildOverlayPlan();
        }
        var desired = _overlayDesired;
        if (process != null && _overlayStopping == process) return changed;
        if (desired.Json.Length == 0)
        {
            if (process != null) RequestStopOverlay(process);
            return changed;
        }
        if (process == null)
        {
            if (now < _overlayNextStartAt) return changed;
            StartOverlay(desired);
            return true;
        }
        // New areas, options and sessions go to the running overlay, so nobody's pointer is interrupted.
        if (_overlaySent.Json != desired.Json) return SendOverlay(process, desired, now) || changed;
        // While the relay itself is out of reach, a new overlay process could not connect either.
        if (_hostOverlayDeadline != DateTime.MaxValue && _host?.State != "connected") _hostOverlayDeadline = now.AddSeconds(25);
        if (NeedsOverlayRecovery(_overlayStopping == process, _hostOverlayDeadline, now))
        {
            Install.Log("Host overlay unavailable. Restarting overlay with current session credentials.");
            RequestStopOverlay(process);
            _overlayNextStartAt = now.AddSeconds(2);
            return true;
        }
        return changed;
    }

    /// <summary>Updates the running overlay. A child that stops reading is restarted and never blocks this loop.</summary>
    private bool SendOverlay(Process process, OverlayPlan plan, DateTime now)
    {
        if (!_overlayWrite.IsCompleted)
        {
            if (now - _overlayWriteAt < TimeSpan.FromSeconds(3)) return false;
            Install.Log("Overlay stopped reading updates. Restarting it.");
            RequestStopOverlay(process);
            return true;
        }
        WriteOverlay(process, plan, now);
        return OverlaySent(plan, now, false);
    }

    private void WriteOverlay(Process process, OverlayPlan plan, DateTime now)
    {
        _overlayWriteAt = now;
        _overlayWrite = Task.Run(() =>
        {
            try
            {
                process.StandardInput.WriteLine(plan.Json);
                process.StandardInput.Flush();
            }
            catch (Exception) { /* the overlay exited early; the next tick cleans it up */ }
        });
    }

    /// <summary>Starts the connection deadlines of layers the overlay did not have before.</summary>
    private bool OverlaySent(OverlayPlan plan, DateTime now, bool fresh)
    {
        bool host = fresh || plan.HostLayer != _overlaySent.HostLayer;
        bool viewer = fresh || plan.ViewerLayer != _overlaySent.ViewerLayer;
        _overlaySent = plan;
        if (host)
        {
            _hostOverlayReady = false;
            _hostOverlayDeadline = plan.HostLayer == 0 ? DateTime.MaxValue : now.AddSeconds(25);
        }
        if (viewer && plan.ViewerLayer != 0 && _viewer != null)
        {
            _viewer.State = "connecting";
            _viewerDeadline = now.AddSeconds(15);
        }
        return host || viewer;
    }

    private void OnOverlayStatus(string line)
    {
        // "<layer> <status>". Layer numbers are never reused, so a late line from an earlier session matches nothing.
        int space = line.IndexOf(' ');
        if (space < 1 || !int.TryParse(line.AsSpan(0, space), out int layer) || layer < 1) return;
        string status = line[(space + 1)..];
        if (_host?.Layer == layer)
        {
            bool ready = status == "host-ready";
            if (ready) _hostOverlayDeadline = DateTime.MaxValue;
            else if (status == "host-render-failed") _hostOverlayDeadline = DateTime.UtcNow;
            // The host connection normally hears the same news and moves on to a new session.
            else if (status == "host-ended") _hostOverlayDeadline = DateTime.UtcNow.AddSeconds(3);
            else if (_hostOverlayReady) _hostOverlayDeadline = DateTime.UtcNow.AddSeconds(25);
            if (_hostOverlayReady == ready) return;
            _hostOverlayReady = ready;
            Install.Log(ready ? "Host overlay connected." : "Host overlay reconnecting.");
            Publish();
        }
        else if (_viewer is { } viewer && viewer.Layer == layer)
        {
            if (status == "disconnected") { OnViewerSocketError(viewer); return; }
            var flags = InspectViewerMessage(status);
            OnViewerMessage(viewer, flags.Ready, flags.Ended, flags.CanPoint, flags.CodeRequired);
        }
    }

    private static bool HasExited(Process process)
    {
        try { return process.HasExited; } catch { return true; }
    }

    private void StartOverlay(OverlayPlan plan)
    {
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                ArgumentList = { "--overlay" },
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Install.Root
            };
            var process = new Process { StartInfo = info };
            // The overlay owns the only viewer socket. A second connection with
            // the same token would evict it. Only status flags cross this pipe.
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data is not { Length: > 0 and <= 256 } line) return;
                Post(() => { if (_overlayProcess == process && _overlayStopping != process) OnOverlayStatus(line); });
            };
            process.ErrorDataReceived += (_, e) => { if (!string.IsNullOrEmpty(e.Data)) Install.Log("overlay: " + e.Data); };
            if (!process.Start())
            {
                process.Dispose();
                _overlayNextStartAt = DateTime.UtcNow.AddSeconds(3);
                return;
            }
            process.BeginErrorReadLine();
            process.BeginOutputReadLine();
            _overlayProcess = process;
            _overlayStopping = null;
            WriteOverlay(process, plan, DateTime.UtcNow);
            OverlaySent(plan, DateTime.UtcNow, true);
            Install.Log("Standalone overlay started.");
        }
        catch (Exception ex)
        {
            Install.Log("Standalone overlay start failed: " + ex.Message);
            _overlayNextStartAt = DateTime.UtcNow.AddSeconds(3);
        }
    }

    private void RequestStopOverlay(Process process)
    {
        if (_overlayStopping == process) return;
        _overlayStopping = process;
        CloseOverlayInput(process);
        _ = Task.Run(() =>
        {
            try
            {
                if (!process.WaitForExit(450))
                {
                    try { process.Kill(); } catch { }
                    process.WaitForExit(1500);
                }
            }
            catch { /* already gone */ }
        });
    }

    /// <summary>End of input tells the overlay to exit. A stuck write still owns the pipe, so then it is killed instead.</summary>
    private void CloseOverlayInput(Process process)
    {
        try { if (_overlayWrite.Wait(100)) process.StandardInput.Close(); } catch { }
    }

    private void CleanupOverlay(Process process)
    {
        if (_overlayProcess == process) _overlayProcess = null;
        _hostOverlayReady = false;
        bool expected = _overlayStopping == process;
        if (expected) _overlayStopping = null;
        _overlaySent = OverlayPlan.None;
        try { process.Dispose(); } catch { }
        if (expected) return;
        Install.Log("Standalone overlay exited unexpectedly.");
        _overlayNextStartAt = DateTime.UtcNow.AddMilliseconds(800);
        var viewer = _viewer;
        if (viewer != null && viewer.SessionId.Length > 0) HandleViewerLost(viewer);
    }

    /// <summary>
    /// Stops all sharing, watching and the overlay child process before a maintenance action
    /// (update, repair, plugin or overlay file replacement) touches LookHere files or closes Discord.
    /// </summary>
    public void Suspend()
    {
        if (_loop == null || _lifetime.IsCancellationRequested) return;
        using var done = new ManualResetEventSlim(false);
        Post(() => { SuspendCore(); done.Set(); });
        try { done.Wait(8000); } catch { }
    }

    /// <summary>Returns to normal operation after a maintenance action.</summary>
    public void Resume() => Post(() =>
    {
        if (!_suspended) return;
        _suspended = false;
        _autoHostError = null;
        _autoHostErrorFor = "";
        _autoHostNextAt = DateTime.MinValue;
        _nextAutoViewerAt = DateTime.MinValue;
        _nextLobbyAt = DateTime.MinValue;
        _message = null;
        Publish();
    });

    private void SuspendCore()
    {
        _suspended = true;
        if (_host != null) RemoveHost(_host);
        if (_viewer != null) StopViewerSession(_viewer);
        _manualHost = false;
        _manualHostCode = "";
        _manualHostKey = "";
        _manualWatch = null;
        _viewerNotice = null;
        _viewerNoticeRetrying = false;
        _codeError = null;
        _verifyBusy = false;
        var process = _overlayProcess;
        if (process != null)
        {
            _overlayProcess = null;
            _overlayStopping = process;
            _overlaySent = OverlayPlan.None;
            CloseOverlayInput(process);
            try
            {
                if (!process.WaitForExit(450))
                {
                    try { process.Kill(); } catch { }
                    process.WaitForExit(1200);
                }
            }
            catch { }
            try { process.Dispose(); } catch { }
            _overlayStopping = null;
            _overlayDirty = true;
        }
        _overlayDesired = OverlayPlan.None;
        Publish();
    }

    private async Task CleanupAsync()
    {
        SaveWatch(closing: true);
        _hostGen++;
        _viewerGen++;
        _lobbyPollGen++;
        var host = _host;
        _host = null;
        if (host != null)
        {
            host.Stopped = true;
            var wire = host.Wire;
            host.Wire = null;
            if (wire != null)
            {
                await wire.SendAsync("{\"t\":\"end\"}").ConfigureAwait(false);
                await Task.Delay(120).ConfigureAwait(false);
                wire.Abort();
            }
        }
        var viewer = _viewer;
        _viewer = null;
        if (viewer != null)
        {
            viewer.Stopped = true;
        }
        var process = _overlayProcess;
        _overlayProcess = null;
        if (process != null)
        {
            _overlayStopping = process;
            CloseOverlayInput(process);
            try
            {
                if (!process.WaitForExit(500))
                {
                    try { process.Kill(); } catch { }
                    process.WaitForExit(1200);
                }
            }
            catch { }
            try { process.Dispose(); } catch { }
        }
        Install.Log("Standalone manager stopped.");
    }
}
