import { ConnectSrc, CspPolicies } from "@main/csp";
import { DEFAULT_RELAY_URL, SOCKET_URL } from "./protocol";
import { spawn, type ChildProcess } from "child_process";
import { app, desktopCapturer, screen, type IpcMainInvokeEvent } from "electron";
import { closeSync, existsSync, mkdirSync, openSync, statSync, writeFileSync } from "fs";
import { basename, dirname, isAbsolute, join } from "path";

const OVERLAY_EXE_NAME = "LookHereOverlay.exe";
const SESSION_ID_RE = /^[A-Za-z0-9_-]{8,128}$/;
const TOKEN_RE = /^[A-Za-z0-9_-]{20,128}$/;
const HOST_RE = /^(\[[0-9a-f:.]+\]|[a-z0-9]([a-z0-9.-]*[a-z0-9])?)(:\d{1,5})?$/i;
const LOG_MAX_BYTES = 256 * 1024;

export interface OverlayLaunchResult {
    ok: boolean;
    error?: string;
}

export interface OverlayStatusResult {
    running: boolean;
    pid: number | null;
    lastError: string | null;
    logPath: string | null;
    exeFound: boolean;
    exePath: string | null;
}

/**
 * Adds the relay host to Vencord's desktop CSP (fetch + WebSocket).
 * Only http/https relay URLs with a plain host and optional port are accepted.
 */
function registerRelayCsp(rawUrl: string): boolean {
    if (typeof rawUrl !== "string" || rawUrl.length > 2048) return false;
    let url: URL;
    try {
        url = new URL(rawUrl.trim());
    } catch {
        return false;
    }
    if (url.protocol !== "http:" && url.protocol !== "https:") return false;
    if (url.username || url.password) return false;
    if (!HOST_RE.test(url.host)) return false;

    const httpOrigin = `${url.protocol}//${url.host}`;
    const wsOrigin = `${url.protocol === "https:" ? "wss:" : "ws:"}//${url.host}`;
    const allowed = [...ConnectSrc];

    for (const origin of [httpOrigin, wsOrigin]) {
        const current = CspPolicies[origin] ?? [];
        CspPolicies[origin] = Array.from(new Set([...current, ...allowed]));
    }
    return true;
}

// Register the production origin before Discord constructs its CSP.
registerRelayCsp(DEFAULT_RELAY_URL);

export async function prepareRelay(_: IpcMainInvokeEvent, rawUrl: string): Promise<boolean> {
    if (rawUrl !== DEFAULT_RELAY_URL || !registerRelayCsp(rawUrl)) throw new Error("Invalid relay URL.");
    return true;
}

let overlayProcess: ChildProcess | null = null;
let overlayStopping = false;
let overlayLastError: string | null = null;
let overlayLogPath: string | null = null;
let overlayLastExePath: string | null = null;
let operationQueue: Promise<unknown> = Promise.resolve();

function enqueue<T>(task: () => Promise<T>): Promise<T> {
    const run = operationQueue.then(task, task);
    operationQueue = run.then(() => undefined, () => undefined);
    return run;
}

function localAppDataDir(): string {
    return process.env.LOCALAPPDATA || join(app.getPath("home"), "AppData", "Local");
}

function overlayDataDir(): string {
    return join(localAppDataDir(), "LookHere");
}

function expandEnvironmentVariables(value: string): string {
    return value.replace(/%([^%]+)%/g, (match, name: string) => process.env[name] ?? process.env[name.toUpperCase()] ?? match);
}

function isOverlayExecutable(candidate: string): boolean {
    return basename(candidate).toLowerCase() === OVERLAY_EXE_NAME.toLowerCase();
}

function resolveOverlayExe(configuredPath: unknown): { path: string | null; explicitProblem: string | null; } {
    const candidates: string[] = [];
    let explicitProblem: string | null = null;

    if (typeof configuredPath === "string" && configuredPath.trim()) {
        const expanded = expandEnvironmentVariables(configuredPath.trim());
        if (!isAbsolute(expanded) || !isOverlayExecutable(expanded)) {
            return { path: null, explicitProblem: "The overlay path must be an absolute path to LookHereOverlay.exe." };
        }
        try {
            if (existsSync(expanded) && statSync(expanded).isFile()) {
                overlayLastExePath = expanded;
                return { path: expanded, explicitProblem: null };
            }
        } catch { /* treat as missing */ }
        return { path: null, explicitProblem: "LookHereOverlay.exe was not found at the path set in LookHere settings." };
    }
    const envPath = process.env.LOOKHERE_OVERLAY_PATH?.trim();
    if (envPath) {
        const expanded = expandEnvironmentVariables(envPath);
        if (isAbsolute(expanded) && isOverlayExecutable(expanded)) candidates.push(expanded);
    }
    candidates.push(join(overlayDataDir(), OVERLAY_EXE_NAME));

    for (const candidate of candidates) {
        try {
            if (existsSync(candidate) && statSync(candidate).isFile()) {
                const resolved = candidate;
                overlayLastExePath = resolved;
                return { path: resolved, explicitProblem: null };
            }
        } catch { /* keep looking */ }
    }
    return { path: null, explicitProblem };
}

function findOverlayExeForStatus(): string | null {
    if (overlayLastExePath && existsSync(overlayLastExePath)) return overlayLastExePath;
    const resolved = resolveOverlayExe("");
    return resolved.path;
}

function buildStatus(): OverlayStatusResult {
    const child = overlayProcess;
    const running = !!child && child.exitCode === null && !child.killed;
    const exePath = running ? overlayLastExePath : findOverlayExeForStatus();
    return {
        running,
        pid: running ? child!.pid ?? null : null,
        lastError: overlayLastError,
        logPath: overlayLogPath,
        exeFound: !!exePath,
        exePath
    };
}

function prepareLogFile(): string {
    const dir = overlayDataDir();
    const logPath = join(dir, "overlay.log");
    try {
        mkdirSync(dir, { recursive: true });
        if (existsSync(logPath) && statSync(logPath).size > LOG_MAX_BYTES) writeFileSync(logPath, "");
    } catch { /* logging is best effort */ }
    overlayLogPath = logPath;
    return logPath;
}

function stopOverlayProcess(): Promise<void> {
    const child = overlayProcess;
    if (!child || child.exitCode !== null) {
        overlayProcess = null;
        overlayStopping = false;
        return Promise.resolve();
    }
    overlayStopping = true;
    return new Promise<void>(resolve => {
        let finished = false;
        let killTimer: ReturnType<typeof setTimeout> | null = null;
        let giveUpTimer: ReturnType<typeof setTimeout> | null = null;
        const finish = () => {
            if (finished) return;
            finished = true;
            if (killTimer) clearTimeout(killTimer);
            if (giveUpTimer) clearTimeout(giveUpTimer);
            if (overlayProcess === child) overlayProcess = null;
            overlayStopping = false;
            resolve();
        };
        child.once("exit", finish);
        try {
            // Closing stdin is the overlay's normal shutdown signal.
            child.stdin?.end();
        } catch { /* already closed */ }
        killTimer = setTimeout(() => {
            if (child.exitCode === null) {
                try { child.kill(); } catch { /* already gone */ }
            }
        }, 450);
        giveUpTimer = setTimeout(finish, 1400);
    });
}

interface OverlayLaunchPayload {
    wsUrl: string;
    sessionId: string;
    overlayToken: string;
    monitor: number;
    pid: number | null;
    windowTitle: string;
    exePath?: string;
    sourceId?: string;
    region?: Electron.Rectangle;
    hwnd: number;
    showNames: boolean;
    scale: number;
    dot: boolean;
}

function parseLaunchPayload(raw: unknown): OverlayLaunchPayload {
    if (typeof raw !== "string" || raw.length > 8192) throw new Error("Invalid overlay payload.");
    let data: any;
    try {
        data = JSON.parse(raw);
    } catch {
        throw new Error("Invalid overlay payload.");
    }
    if (!data || typeof data !== "object") throw new Error("Invalid overlay payload.");

    let ws: URL;
    try {
        ws = new URL(String(data.wsUrl));
    } catch {
        throw new Error("Invalid overlay relay URL.");
    }
    if (ws.href !== SOCKET_URL) throw new Error("Unexpected overlay destination.");
    if (ws.protocol !== "ws:" && ws.protocol !== "wss:") throw new Error("Overlay relay URL must use ws or wss.");
    if (ws.username || ws.password) throw new Error("Overlay relay URL must not contain credentials.");
    if (!HOST_RE.test(ws.host)) throw new Error("Overlay relay URL has an unsupported host.");

    if (typeof data.sessionId !== "string" || !SESSION_ID_RE.test(data.sessionId)) throw new Error("Invalid overlay session.");
    if (typeof data.overlayToken !== "string" || !TOKEN_RE.test(data.overlayToken)) throw new Error("Invalid overlay token.");
    if (!Number.isInteger(data.monitor) || data.monitor < 1 || data.monitor > 16) throw new Error("Invalid overlay monitor.");
    if (data.pid != null && (!Number.isInteger(data.pid) || data.pid <= 0)) throw new Error("Invalid overlay target window.");

    const windowTitle = typeof data.windowTitle === "string"
        ? data.windowTitle.replace(/[\u0000-\u001f\u007f]/g, " ").slice(0, 200)
        : "";

    const auto = !data.captureMode || data.captureMode === "auto";
    const sourceId = auto && typeof data.sourceId === "string" ? data.sourceId : "";
    const hwnd = Number(/^window:(\d+):\d+$/.exec(sourceId)?.[1] ?? 0);
    const region = data.captureMode === "region" ? JSON.parse(data.region) : undefined;
    if (data.captureMode === "region" && (!region || ![region.x, region.y, region.width, region.height].every(Number.isInteger)
        || region.width < 1 || region.height < 1)) throw new Error("Select a valid capture region in LookHere.");

    return {
        sourceId, hwnd, region,
        showNames: data.showNames !== false,
        scale: Number.isFinite(data.scale) ? Math.max(0.6, Math.min(2, data.scale)) : 1,
        dot: data.dot === true,
        wsUrl: ws.toString(),
        sessionId: data.sessionId,
        overlayToken: data.overlayToken,
        monitor: data.monitor,
        pid: auto && !sourceId.startsWith("screen:") ? data.pid ?? null : null,
        windowTitle,
        exePath: typeof data.exePath === "string" ? data.exePath : ""
    };
}

function launchOverlayInner(rawPayload: unknown): Promise<OverlayLaunchResult> {
    return enqueue(async (): Promise<OverlayLaunchResult> => {
        overlayLastError = null;
        if (process.platform !== "win32") {
            overlayLastError = "The desktop overlay is only available on Windows.";
            return { ok: false, error: overlayLastError };
        }

        await stopOverlayProcess();

        let payload: OverlayLaunchPayload;
        try {
            payload = parseLaunchPayload(rawPayload);
        } catch (error) {
            overlayLastError = error instanceof Error ? error.message : "Invalid overlay payload.";
            return { ok: false, error: overlayLastError };
        }

        if (payload.sourceId?.startsWith("screen:")) {
            try {
                // Request identifiers only. Never capture thumbnails or send display metadata to the relay.
                const sources = await desktopCapturer.getSources({ types: ["screen"], thumbnailSize: { width: 0, height: 0 } });
                const id = sources.find(s => s.id === payload.sourceId)?.display_id;
                const display = screen.getAllDisplays().find(d => String(d.id) === id);
                if (display) payload.region = screen.dipToScreenRect(null, display.bounds);
            } catch { /* use selected fallback monitor */ }
        }
        const resolved = resolveOverlayExe(payload.exePath);
        if (!resolved.path) {
            overlayLastError = resolved.explicitProblem
                ?? "LookHereOverlay.exe was not found. Run the overlay install script or set its path in LookHere settings.";
            return { ok: false, error: overlayLastError };
        }

        const logPath = prepareLogFile();
        let logFd: number | null = null;
        try {
            logFd = openSync(logPath, "a");
            const child = spawn(resolved.path, [], {
                cwd: dirname(resolved.path),
                windowsHide: true,
                stdio: ["pipe", logFd, logFd],
                env: process.env
            });
            overlayProcess = child;
            overlayStopping = false;

            child.on("error", error => {
                if (overlayProcess === child) overlayProcess = null;
                if (!overlayStopping) overlayLastError = `Overlay process error: ${error.message}`;
            });
            child.on("exit", (code, signal) => {
                if (overlayProcess === child) overlayProcess = null;
                if (!overlayStopping && code !== 0) {
                    overlayLastError = `Overlay exited (${signal ?? `code ${code}`}). See ${logPath}.`;
                }
                overlayStopping = false;
            });

            // The startup payload goes over stdin only: tokens are never placed in command-line arguments or logs.
            child.stdin?.on("error", () => { /* overlay exited early */ });
            child.stdin?.write(`${JSON.stringify(payload)}\n`);
            return { ok: true };
        } catch (error) {
            if (overlayProcess) overlayProcess = null;
            overlayLastError = `Could not start LookHereOverlay.exe: ${error instanceof Error ? error.message : String(error)}`;
            return { ok: false, error: overlayLastError };
        } finally {
            if (logFd !== null) {
                try { closeSync(logFd); } catch { /* ignore */ }
            }
        }
    });
}

export async function launchOverlay(_: IpcMainInvokeEvent, payloadJson: string): Promise<OverlayLaunchResult> {
    return launchOverlayInner(payloadJson);
}

export async function stopOverlay(_: IpcMainInvokeEvent): Promise<{ ok: boolean; }> {
    return enqueue(async () => {
        await stopOverlayProcess();
        return { ok: true };
    });
}

export async function overlayStatus(_: IpcMainInvokeEvent): Promise<OverlayStatusResult> {
    return buildStatus();
}
