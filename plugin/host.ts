import { Logger } from "@utils/Logger";

import { isAccessMode, type AccessMode, type CreateSessionResponse, type SessionConfig, type ViewerInfo } from "./protocol";
import { LookHereNative, RelayHttpError, relayRequest } from "./relay";
import { remoteStore } from "./remote";
import { connectRoom, retryDelay, type RoomCloseInfo, type RoomSocket } from "./roomSocket";
import { settings } from "./settings";
import type { StreamIdentity, StreamTargetInfo } from "./streamContext";

const logger = new Logger("LookHere");

export type HostStatus = "idle" | "starting" | "connected" | "reconnecting" | "error";

export interface HostSnapshot {
    active: boolean;
    status: HostStatus;
    streamKey: string | null;
    config: SessionConfig;
    joinCode: string;
    viewers: ReadonlyMap<string, ViewerInfo>;
    pointingCount: number;
    error: string | null;
    overlayActive: boolean;
    overlayError: string | null;
    nativeAvailable: boolean;
}

const INITIAL_CONFIG: SessionConfig = { enabled: true, access: "open", maxPointers: 8, cursorTimeoutMs: 2500 };

type HostListener = () => void;

class HostManager {
    private stream: StreamIdentity | null = null;
    private streamGen = 0;
    private connGen = 0;
    private active = false;
    private status: HostStatus = "idle";
    private streamKey: string | null = null;
    private discoveryKey: string | null = null;
    private sessionId: string | null = null;
    private hostToken: string | null = null;
    private overlayToken: string | null = null;
    private wsUrl: string | null = null;
    private joinCode = "";
    private config: SessionConfig = { ...INITIAL_CONFIG };
    private viewers = new Map<string, ViewerInfo>();
    private pointingCount = 0;
    private error: string | null = null;
    private ws: RoomSocket | null = null;
    private wsAttempt = 0;
    private createAttempt = 0;
    private retryTimer: ReturnType<typeof setTimeout> | null = null;
    private target: StreamTargetInfo = { pid: null, sourceName: null };
    private overlayDesired = false;
    private overlayActive = false;
    private overlayError: string | null = null;
    private overlayTargetKey = "";
    private lastAutoOverlaySetting: boolean | null = null;
    private readonly nativeAvailable = LookHereNative !== null;
    private readonly listeners = new Set<HostListener>();
    private snapshot: HostSnapshot = this.buildSnapshot();

    private buildSnapshot(): HostSnapshot {
        return {
            active: this.active,
            status: this.status,
            streamKey: this.streamKey,
            config: { ...this.config },
            joinCode: this.joinCode,
            viewers: new Map(this.viewers),
            pointingCount: this.pointingCount,
            error: this.error,
            overlayActive: this.overlayActive,
            overlayError: this.overlayError,
            nativeAvailable: this.nativeAvailable
        };
    }

    private publish(): void {
        this.snapshot = this.buildSnapshot();
        for (const listener of this.listeners) {
            try {
                listener();
            } catch (e) {
                logger.error("host listener failed", e);
            }
        }
    }

    subscribe(listener: HostListener): () => void {
        this.listeners.add(listener);
        return () => this.listeners.delete(listener);
    }

    getSnapshot(): HostSnapshot {
        return this.snapshot;
    }

    private clearRetry(): void {
        if (this.retryTimer !== null) {
            clearTimeout(this.retryTimer);
            this.retryTimer = null;
        }
    }

    private closeSocket(): void {
        const ws = this.ws;
        this.ws = null;
        ws?.close();
    }

    private defaultsFromSettings(): SessionConfig {
        const rawAccess = settings.store.defaultAccess;
        const access: AccessMode = isAccessMode(rawAccess) ? rawAccess : "open";
        const maxPointers = Number(settings.store.defaultMaxPointers);
        const cursorTimeoutMs = Number(settings.store.cursorTimeout);
        return {
            enabled: true,
            access,
            maxPointers: Number.isFinite(maxPointers) ? Math.max(1, Math.min(16, Math.floor(maxPointers))) : 8,
            cursorTimeoutMs: Number.isFinite(cursorTimeoutMs) ? Math.max(1000, Math.min(10000, Math.floor(cursorTimeoutMs))) : 2500
        };
    }

    /** Called by the runtime whenever the local user starts or stops a stream. */
    sync(stream: StreamIdentity, target: StreamTargetInfo): void {
        const targetChanged = JSON.stringify(this.target) !== JSON.stringify(target);
        this.target = target;

        if (this.active && this.streamKey === stream.key) {
            if (targetChanged && this.overlayActive) this.relaunchOverlay();
            return;
        }
        this.stopInternal();
        this.startInternal(stream);
    }

    private startInternal(stream: StreamIdentity): void {
        const gen = ++this.streamGen;
        this.active = true;
        this.stream = stream;
        this.streamKey = stream.key;
        this.discoveryKey = stream.discoveryKey;
        this.status = "starting";
        this.error = null;
        this.joinCode = "";
        this.viewers.clear();
        this.pointingCount = 0;
        this.overlayDesired = settings.store.autoLaunchOverlay;
        this.lastAutoOverlaySetting = settings.store.autoLaunchOverlay;
        this.overlayActive = false;
        this.overlayError = null;
        this.publish();
        this.beginCreate(gen, 0, false);
    }

    private beginCreate(gen: number, attempt: number, isRestart: boolean): void {
        if (gen !== this.streamGen || !this.active || !this.stream) return;
        this.clearRetry();
        this.closeSocket();
        const conn = ++this.connGen;
        this.createAttempt = attempt;
        this.status = attempt === 0 && !isRestart ? "starting" : "reconnecting";
        this.error = null;
        this.publish();

        const config = isRestart ? this.config : this.defaultsFromSettings();
        this.config = config;
        void relayRequest<CreateSessionResponse>("/api/sessions", {
            discoveryKey: this.discoveryKey,
            config
        }).then(created => {
            if (gen !== this.streamGen || conn !== this.connGen || !this.active) {
                this.retireSession(created);
                return;
            }
            this.sessionId = created.sessionId;
            this.hostToken = created.hostToken;
            this.overlayToken = created.overlayToken;
            this.joinCode = created.joinCode;
            this.config = { ...created.config };
            this.wsUrl = created.wsUrl;
            this.wsAttempt = 0;
            remoteStore.setCursorTimeout(this.config.cursorTimeoutMs);
            this.connectSocket(gen, conn);
        }).catch(error => {
            if (gen !== this.streamGen || conn !== this.connGen || !this.active) return;
            this.handleCreateError(gen, attempt, error);
        });
    }

    private retireSession(created: CreateSessionResponse): void {
        // A session was created after the stream ended or restarted. End it politely.
        try {
            const ws = new WebSocket(created.wsUrl);
            ws.onopen = () => {
                ws.send(JSON.stringify({ t: "auth", role: "host", sessionId: created.sessionId, token: created.hostToken }));
                setTimeout(() => {
                    try {
                        ws.send(JSON.stringify({ t: "end" }));
                        ws.close();
                    } catch { /* already gone */ }
                }, 100);
            };
            ws.onerror = () => ws.close();
        } catch { /* ignore */ }
    }

    private handleCreateError(gen: number, attempt: number, error: unknown): void {
        if (error instanceof RelayHttpError) {
            if (error.code === "session_exists") {
                this.status = "reconnecting";
                this.error = null;
                this.publish();
                this.retryTimer = setTimeout(() => this.beginCreate(gen, attempt + 1, true), 1600);
                return;
            }
            if (error.code === "invalid_discovery_key" || error.status === 400 || error.code === "invalid_config") {
                this.fail("The relay rejected the session request.");
                return;
            }
            if (error.code === "session_full" || error.code === "rate_limited" || error.code === "server_busy") {
                this.status = "reconnecting";
                this.error = error.code === "rate_limited" ? "Relay is busy. Retrying…" : "Relay is full. Retrying…";
                this.publish();
                this.retryTimer = setTimeout(() => this.beginCreate(gen, attempt + 1, true), retryDelay(attempt + 1, 1000, 10000));
                return;
            }
        }
        this.status = "reconnecting";
        this.error = "Cannot reach the LookHere relay. Retrying…";
        this.publish();
        this.retryTimer = setTimeout(() => this.beginCreate(gen, attempt + 1, true), retryDelay(attempt + 1, 800, 8000));
    }

    private fail(message: string): void {
        this.status = "error";
        this.error = message;
        this.publish();
    }

    private connectSocket(gen: number, conn: number): void {
        if (gen !== this.streamGen || conn !== this.connGen || !this.sessionId || !this.hostToken || !this.wsUrl) return;
        if (this.status !== "starting") this.status = "reconnecting";
        this.closeSocket();
        const socket = connectRoom(
            this.wsUrl,
            { role: "host", sessionId: this.sessionId, token: this.hostToken },
            {
                onMessage: message => {
                    if (gen !== this.streamGen || conn !== this.connGen) return;
                    this.handleMessage(message);
                },
                onClose: info => {
                    if (gen !== this.streamGen || conn !== this.connGen) return;
                    this.handleClose(gen, conn, info);
                }
            }
        );
        this.ws = socket;
    }

    private handleMessage(message: any): void {
        switch (message?.t) {
            case "ready": {
                this.status = "connected";
                this.error = null;
                this.wsAttempt = 0;
                this.applyConfig(message.config);
                this.joinCode = typeof message.joinCode === "string" ? message.joinCode : this.joinCode;
                this.viewers = new Map((message.viewers ?? []).map((v: ViewerInfo) => [v.id, v]));
                this.pointingCount = Number(message.pointingCount) || 0;
                remoteStore.setViewers(this.viewers.values());
                remoteStore.replacePointers(Array.isArray(message.pointers) ? message.pointers : [], Date.now());
                this.publish();
                if (this.overlayDesired && !this.overlayActive) this.launchOverlay();
                return;
            }
            case "state": {
                this.applyConfig(message);
                this.publish();
                return;
            }
            case "join": {
                const viewer = message.viewer as ViewerInfo | undefined;
                if (!viewer?.id) return;
                this.viewers.set(viewer.id, viewer);
                remoteStore.upsertViewer(viewer);
                this.publish();
                return;
            }
            case "leave": {
                if (typeof message.id !== "string") return;
                this.viewers.delete(message.id);
                remoteStore.removeViewer(message.id);
                this.publish();
                return;
            }
            case "count": {
                const pointing = Number(message.pointing);
                if (Number.isFinite(pointing) && pointing !== this.pointingCount) {
                    this.pointingCount = Math.max(0, Math.floor(pointing));
                    this.publish();
                }
                return;
            }
            case "clear": {
                remoteStore.clearPointers();
                if (this.pointingCount !== 0) {
                    this.pointingCount = 0;
                    this.publish();
                }
                return;
            }
            case "p": {
                if (typeof message.id === "string") remoteStore.updatePointer(message.id, message.x, message.y, Date.now());
                return;
            }
            case "h": {
                if (typeof message.id === "string") remoteStore.hidePointer(message.id);
                return;
            }
            case "ping": {
                if (typeof message.id === "string") remoteStore.addPing(message.id, message.x, message.y, Number(message.n) || 0, Date.now());
                return;
            }
            default:
                return;
        }
    }

    private applyConfig(source: Partial<SessionConfig> | undefined): void {
        if (!source) return;
        if (typeof source.enabled === "boolean") this.config.enabled = source.enabled;
        if (isAccessMode(source.access)) this.config.access = source.access;
        if (typeof source.maxPointers === "number" && Number.isFinite(source.maxPointers)) {
            this.config.maxPointers = Math.max(1, Math.min(16, Math.floor(source.maxPointers)));
        }
        if (typeof source.cursorTimeoutMs === "number" && Number.isFinite(source.cursorTimeoutMs)) {
            this.config.cursorTimeoutMs = Math.max(1000, Math.min(10000, Math.floor(source.cursorTimeoutMs)));
        }
        remoteStore.setCursorTimeout(this.config.cursorTimeoutMs);
    }

    private handleClose(gen: number, conn: number, info: RoomCloseInfo): void {
        if (gen !== this.streamGen || conn !== this.connGen) return;
        this.ws = null;
        remoteStore.clearPointers();
        this.pointingCount = 0;

        if (info.code === 4001 && info.reason === "replaced") {
            this.stopOverlayProcess();
            this.overlayActive = false;
            this.fail("LookHere is connected in another window.");
            return;
        }
        if (info.code === 4004 || info.code === 4001) {
            // The relay ended the session (timeout, deploy, restart). Create a fresh one while the stream is live.
            this.stopOverlayProcess();
            this.overlayActive = false;
            this.status = "reconnecting";
            this.error = null;
            this.publish();
            this.retryTimer = setTimeout(() => this.beginCreate(gen, 0, true), 800);
            return;
        }

        this.wsAttempt++;
        this.status = "reconnecting";
        this.error = info.reason === "replaced" ? "Another host connection replaced this one. Retrying…" : null;
        this.publish();
        const delay = retryDelay(this.wsAttempt - 1, 500, 8000);
        this.retryTimer = setTimeout(() => {
            if (gen !== this.streamGen || conn !== this.connGen) return;
            this.connectSocket(gen, conn);
        }, delay);
    }

    private sendConfig(patch: Partial<SessionConfig>): void {
        if (!this.active || this.status !== "connected" || !this.ws) return;
        this.applyConfig(patch);
        this.publish();
        if (!this.ws.send({ t: "config", ...patch })) {
            this.error = "Connection lost. Reconnecting…";
            this.publish();
        }
    }

    setEnabled(enabled: boolean): void {
        this.sendConfig({ enabled });
    }

    setAccess(access: AccessMode): void {
        if (!isAccessMode(access)) return;
        this.sendConfig({ access });
    }

    setMaxPointers(maxPointers: number): void {
        const value = Math.max(1, Math.min(16, Math.floor(Number(maxPointers) || 1)));
        this.sendConfig({ maxPointers: value });
    }

    clearPointers(): void {
        if (!this.active || !this.ws) return;
        remoteStore.clearPointers();
        this.ws.send({ t: "clear" });
        if (this.pointingCount !== 0) {
            this.pointingCount = 0;
            this.publish();
        }
    }

    private stopOverlayProcess(): void {
        if (!LookHereNative?.stopOverlay) return;
        void LookHereNative.stopOverlay().catch(error => logger.error("Failed to stop overlay", error));
    }

    private overlayPayload(): string {
        const monitor = Number(settings.store.overlayMonitor);
        // Pass capture metadata only to the local helper.
        return JSON.stringify({
            wsUrl: this.wsUrl,
            sessionId: this.sessionId,
            overlayToken: this.overlayToken,
            monitor: Number.isFinite(monitor) ? monitor : 1,
            sourceId: this.target.sourceId,
            captureMode: settings.store.captureMode,
            region: settings.store.region,
            scale: settings.store.scale,
            dot: settings.store.dot,
            showNames: settings.store.showNames,
            pid: this.target.pid,
            windowTitle: this.target.sourceName ?? "",
            exePath: settings.store.overlayPath ?? ""
        });
    }

    private launchOverlay(): void {
        if (!this.active || this.status !== "connected" || !LookHereNative?.launchOverlay) {
            if (!LookHereNative) {
                this.overlayActive = false;
                this.overlayError = "The desktop overlay is only available in Vencord on Discord desktop for Windows.";
                this.publish();
            }
            return;
        }
        const payload = this.overlayPayload();
        this.overlayTargetKey = `${this.target.pid ?? ""}:${this.target.sourceName ?? ""}:${settings.store.overlayMonitor}`;
        void LookHereNative.launchOverlay(payload).then(result => {
            if (!this.active) {
                this.stopOverlayProcess();
                return;
            }
            this.overlayActive = !!result?.ok;
            this.overlayError = result?.ok ? null : (result?.error ?? "Could not start the desktop overlay.");
            if (this.overlayError) this.overlayDesired = false;
            this.publish();
        }).catch(error => {
            this.overlayActive = false;
            this.overlayError = error instanceof Error ? error.message : "Could not start the desktop overlay.";
            this.overlayDesired = false;
            this.publish();
        });
    }

    private relaunchOverlay(): void {
        if (!this.overlayActive && !this.overlayDesired) return;
        if (!LookHereNative?.launchOverlay || this.status !== "connected") return;
        this.launchOverlay();
    }

    toggleOverlay(): void {
        if (this.overlayActive) {
            this.overlayDesired = false;
            this.overlayActive = false;
            this.overlayError = null;
            this.stopOverlayProcess();
            this.publish();
            return;
        }
        this.overlayDesired = true;
        if (this.status === "connected") {
            this.launchOverlay();
        } else if (!LookHereNative) {
            this.overlayError = "The desktop overlay is only available in Vencord on Discord desktop for Windows.";
            this.overlayDesired = false;
            this.publish();
        }
    }

    async refreshOverlayStatus(): Promise<void> {
        if (!LookHereNative?.overlayStatus || !this.overlayActive) return;
        try {
            const status = await LookHereNative.overlayStatus();
            if (this.overlayActive && !status?.running) {
                this.overlayActive = false;
                this.overlayError = status?.lastError ?? null;
                this.publish();
            }
        } catch { /* ignore */ }
    }

    /** Called by the runtime on settings changes. */
    applySettingsChanged(): void {
        if (!this.active) return;
        const auto = settings.store.autoLaunchOverlay;
        if (this.lastAutoOverlaySetting !== auto) {
            this.lastAutoOverlaySetting = auto;
            this.overlayDesired = auto;
            if (auto && this.status === "connected" && !this.overlayActive) {
                this.overlayDesired = true;
                this.launchOverlay();
            } else if (!auto && this.overlayActive) {
                this.overlayDesired = false;
                this.overlayActive = false;
                this.stopOverlayProcess();
                this.publish();
            }
        }
        if (this.overlayActive) {
            const key = `${this.target.pid ?? ""}:${this.target.sourceName ?? ""}:${settings.store.overlayMonitor}`;
            if (key !== this.overlayTargetKey) this.relaunchOverlay();
        }
    }

    retry(): void {
        if (!this.active || !this.stream) return;
        const stream = this.stream;
        const target = { ...this.target };
        this.stopInternal();
        this.sync(stream, target);
    }

    private stopInternal(): void {
        this.streamGen++;
        this.connGen++;
        this.clearRetry();
        const ws = this.ws;
        this.ws = null;
        if (ws) {
            ws.send({ t: "end" });
            ws.close();
        }
        if (this.overlayActive || this.overlayDesired) this.stopOverlayProcess();
        this.active = false;
        this.status = "idle";
        this.stream = null;
        this.streamKey = null;
        this.discoveryKey = null;
        this.sessionId = null;
        this.hostToken = null;
        this.overlayToken = null;
        this.wsUrl = null;
        this.joinCode = "";
        this.viewers.clear();
        this.pointingCount = 0;
        this.error = null;
        this.overlayActive = false;
        this.overlayError = null;
        this.overlayDesired = false;
        remoteStore.reset();
        this.publish();
    }

    stop(): void {
        if (!this.active && this.status === "idle") {
            this.target = { pid: null, sourceName: null };
            return;
        }
        this.stopInternal();
        this.target = { pid: null, sourceName: null };
    }
}

export const hostManager = new HostManager();
