import { Logger } from "@utils/Logger";
import { UserStore } from "@webpack/common";

import { isAccessMode, type JoinSessionResponse, type SessionConfig, type ViewerInfo } from "./protocol";
import { RelayHttpError, relayRequest } from "./relay";
import { remoteStore } from "./remote";
import { connectRoom, retryDelay, type RoomCloseInfo, type RoomSocket } from "./roomSocket";
import { settings } from "./settings";
import type { StreamIdentity } from "./streamContext";

const logger = new Logger("LookHere");

export type ViewerStatus = "idle" | "joining" | "connected" | "reconnecting" | "error";

export interface ViewerSnapshot {
    active: boolean;
    status: ViewerStatus;
    streamKey: string | null;
    ownerId: string | null;
    canPoint: boolean;
    codeRequired: boolean;
    codeSubmitting: boolean;
    codeError: string | null;
    config: SessionConfig;
    self: ViewerInfo | null;
    viewers: ReadonlyMap<string, ViewerInfo>;
    hostConnected: boolean;
    error: string | null;
    notice: string | null;
    noticeSeq: number;
    denyReason: string | null;
    denySeq: number;
}

const INITIAL_CONFIG: SessionConfig = { enabled: true, access: "open", maxPointers: 8, cursorTimeoutMs: 2500 };
const JOIN_RETRY_DELAYS = [400, 800, 1600, 3200, 5000];
const LONG_JOIN_RETRY_MS = 5000;

type ViewerListener = () => void;

function currentDisplayName(): string {
    try {
        const user = UserStore.getCurrentUser();
        const raw = user?.globalName || user?.username || "Viewer";
        const cleaned = String(raw).replace(/[\u0000-\u001f\u007f]/g, " ").replace(/\s+/g, " ").trim().slice(0, 32);
        return cleaned || "Viewer";
    } catch {
        return "Viewer";
    }
}

class ViewerManager {
    private stream: StreamIdentity | null = null;
    private streamGen = 0;
    private connGen = 0;
    private retryTimer: ReturnType<typeof setTimeout> | null = null;
    private ws: RoomSocket | null = null;
    private active = false;
    private status: ViewerStatus = "idle";
    private streamKey: string | null = null;
    private ownerId: string | null = null;
    private sessionId: string | null = null;
    private viewerToken: string | null = null;
    private wsUrl: string | null = null;
    private config: SessionConfig = { ...INITIAL_CONFIG };
    private canPoint = false;
    private codeRequired = false;
    private codeSubmitting = false;
    private codeError: string | null = null;
    private self: ViewerInfo | null = null;
    private viewers = new Map<string, ViewerInfo>();
    private hostConnected = true;
    private error: string | null = null;
    private notice: string | null = null;
    private noticeSeq = 0;
    private denyReason: string | null = null;
    private denySeq = 0;
    private wsAttempt = 0;
    private hadReady = false;
    private codeSubmitSeq = 0;
    private localPingSeq = 0;
    private readonly listeners = new Set<ViewerListener>();
    private snapshot: ViewerSnapshot = this.buildSnapshot();

    private buildSnapshot(): ViewerSnapshot {
        return {
            active: this.active,
            status: this.status,
            streamKey: this.streamKey,
            ownerId: this.ownerId,
            canPoint: this.canPoint,
            codeRequired: this.codeRequired,
            codeSubmitting: this.codeSubmitting,
            codeError: this.codeError,
            config: { ...this.config },
            self: this.self,
            viewers: new Map(this.viewers),
            hostConnected: this.hostConnected,
            error: this.error,
            notice: this.notice,
            noticeSeq: this.noticeSeq,
            denyReason: this.denyReason,
            denySeq: this.denySeq
        };
    }

    private publish(): void {
        this.snapshot = this.buildSnapshot();
        for (const listener of this.listeners) {
            try {
                listener();
            } catch (e) {
                logger.error("viewer listener failed", e);
            }
        }
    }

    subscribe(listener: ViewerListener): () => void {
        this.listeners.add(listener);
        return () => this.listeners.delete(listener);
    }

    getSnapshot(): ViewerSnapshot {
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

    private scheduleRetry(fn: () => void, delay: number): void {
        this.clearRetry();
        this.retryTimer = setTimeout(() => {
            this.retryTimer = null;
            fn();
        }, delay);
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

    private setNotice(text: string): void {
        this.notice = text;
        this.noticeSeq++;
    }

    sync(stream: StreamIdentity | null): void {
        if (!stream || !settings.store.allowViewerPointers) {
            this.stopInternal();
            return;
        }
        if (this.active && this.streamKey === stream.key) return;
        this.stopInternal();
        this.startInternal(stream);
    }

    private startInternal(stream: StreamIdentity): void {
        const gen = ++this.streamGen;
        this.active = true;
        this.stream = stream;
        this.streamKey = stream.key;
        this.ownerId = stream.ownerId;
        this.status = "joining";
        this.error = null;
        this.notice = null;
        this.denyReason = null;
        this.codeError = null;
        this.codeRequired = false;
        this.codeSubmitting = false;
        this.canPoint = false;
        this.self = null;
        this.viewers.clear();
        this.hostConnected = true;
        this.hadReady = false;
        remoteStore.reset();
        this.publish();
        this.beginJoin(gen, 0, undefined, false);
    }

    private beginJoin(gen: number, attempt: number, code: string | undefined, manual: boolean): void {
        if (gen !== this.streamGen || !this.active || !this.stream) return;
        this.clearRetry();
        this.closeSocket();
        this.codeSubmitSeq++;
        this.codeSubmitting = false;
        const conn = ++this.connGen;
        this.status = attempt === 0 ? "joining" : "reconnecting";
        this.error = null;
        if (manual) this.codeError = null;
        this.publish();

        const name = currentDisplayName();
        const body: Record<string, unknown> = { discoveryKey: this.stream.discoveryKey, name };
        if (code) body.code = code;

        void relayRequest<JoinSessionResponse>(settings.store.relayUrl, "/api/sessions/join", body).then(joined => {
            if (gen !== this.streamGen || conn !== this.connGen || !this.active) return;
            this.sessionId = joined.sessionId;
            this.viewerToken = joined.viewerToken;
            this.wsUrl = joined.wsUrl;
            this.canPoint = !!joined.canPoint;
            this.codeRequired = !!joined.codeRequired;
            this.hostConnected = true;
            this.codeError = null;
            this.wsAttempt = 0;
            this.applyConfig(joined.config);
            this.connectSocket(gen, conn);
        }).catch(error => {
            if (gen !== this.streamGen || conn !== this.connGen || !this.active) return;
            this.handleJoinError(gen, attempt, code, manual, error);
        });
    }

    private retryableJoinError(error: unknown): boolean {
        if (!(error instanceof RelayHttpError)) return true;
        if (error.status === 0) return true;
        if (error.status >= 500) return true;
        return error.code === "rate_limited" || error.code === "session_full" || error.code === "server_busy";
    }

    private handleJoinError(gen: number, attempt: number, code: string | undefined, manual: boolean, error: unknown): void {
        if (error instanceof RelayHttpError) {
            switch (error.code) {
                case "invalid_code":
                    this.codeSubmitting = false;
                    this.codeError = "Incorrect invite code.";
                    this.codeRequired = true;
                    this.status = this.ws ? "connected" : "error";
                    if (!this.ws) this.error = "Enter the streamer's invite code to point.";
                    this.publish();
                    return;
                case "too_many_attempts":
                    this.codeSubmitting = false;
                    this.codeError = "Too many incorrect codes. Try again in a few minutes.";
                    this.status = this.ws ? "connected" : "error";
                    if (!this.ws) this.error = this.codeError;
                    this.publish();
                    return;
                case "invalid_discovery_key":
                case "invalid_body":
                case "invalid_json":
                    this.codeSubmitting = false;
                    this.error = "The relay rejected the session lookup.";
                    this.status = "error";
                    this.publish();
                    return;
                default:
                    break;
            }
        }

        if (error instanceof RelayHttpError && error.code === "session_not_found") {
            if (attempt < JOIN_RETRY_DELAYS.length) {
                this.status = "reconnecting";
                this.error = null;
                this.publish();
                const delay = JOIN_RETRY_DELAYS[attempt] ?? 5000;
                this.scheduleRetry(() => this.beginJoin(gen, attempt + 1, code, manual), delay);
                return;
            }
            // The host may still be connecting, retrying, or waking a sleeping relay.
            // Keep polling at a low rate while the stream stays open.
            this.codeSubmitting = false;
            this.status = "reconnecting";
            this.error = "Waiting for the streamer's LookHere session…";
            this.publish();
            this.scheduleRetry(() => this.beginJoin(gen, attempt + 1, code, manual), LONG_JOIN_RETRY_MS);
            return;
        }

        if (this.retryableJoinError(error) && attempt < JOIN_RETRY_DELAYS.length) {
            this.status = "reconnecting";
            this.error = error instanceof RelayHttpError && error.code === "session_full"
                ? "This LookHere session is full. Retrying…"
                : "Cannot reach the LookHere relay. Retrying…";
            this.publish();
            const delay = error instanceof RelayHttpError && error.code === "session_full"
                ? 5000
                : retryDelay(attempt, 500, 5000);
            this.scheduleRetry(() => this.beginJoin(gen, attempt + 1, code, manual), delay);
            return;
        }

        if (this.retryableJoinError(error)) {
            this.codeSubmitting = false;
            this.status = "reconnecting";
            this.error = error instanceof RelayHttpError && error.code === "session_full"
                ? "This LookHere session is full. Retrying…"
                : "Cannot reach the LookHere relay. Retrying…";
            this.publish();
            this.scheduleRetry(() => this.beginJoin(gen, attempt + 1, code, manual), LONG_JOIN_RETRY_MS);
            return;
        }

        this.codeSubmitting = false;
        this.status = "error";
        if (error instanceof RelayHttpError && (error.code === "session_full" || error.code === "rate_limited")) {
            this.error = error.code === "session_full" ? "This LookHere session is full." : "The relay is busy. Try again shortly.";
        } else {
            this.error = "Cannot reach the LookHere relay.";
        }
        this.publish();
    }

    private connectSocket(gen: number, conn: number): void {
        if (gen !== this.streamGen || conn !== this.connGen || !this.sessionId || !this.viewerToken || !this.wsUrl) return;
        if (this.hadReady) this.status = "reconnecting";
        else this.status = "joining";
        this.closeSocket();
        const socket = connectRoom(
            this.wsUrl,
            { role: "viewer", sessionId: this.sessionId, token: this.viewerToken },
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

    private registerViewers(message: any): void {
        this.viewers.clear();
        const self = message.self as ViewerInfo | undefined;
        if (self?.id) {
            this.self = self;
            this.viewers.set(self.id, self);
        }
        for (const viewer of (message.viewers ?? []) as ViewerInfo[]) {
            if (viewer?.id) this.viewers.set(viewer.id, viewer);
        }
        remoteStore.setViewers(this.viewers.values());
    }

    private handleMessage(message: any): void {
        switch (message?.t) {
            case "ready": {
                this.hadReady = true;
                this.status = "connected";
                this.error = null;
                this.codeError = null;
                this.wsAttempt = 0;
                this.hostConnected = true;
                this.applyConfig(message.config);
                this.canPoint = !!message.canPoint;
                this.codeRequired = !!message.codeRequired;
                this.registerViewers(message);
                remoteStore.replacePointers(Array.isArray(message.pointers) ? message.pointers : [], Date.now());
                this.publish();
                return;
            }
            case "state": {
                this.applyConfig(message);
                this.canPoint = !!message.canPoint;
                this.codeRequired = !!message.codeRequired;
                this.hostConnected = message.hostConnected !== false;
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
            case "clear": {
                remoteStore.clearPointers();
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
            case "deny": {
                const reason = message.reason === "max_pointers" ? "max_pointers" : "not_allowed";
                this.denyReason = reason;
                this.denySeq++;
                this.setNotice(reason === "max_pointers" ? "Pointer limit reached" : "Pointers are paused by the streamer");
                this.publish();
                return;
            }
            case "end": {
                this.handleSessionEnd(message.reason);
                return;
            }
            default:
                return;
        }
    }

    private handleSessionEnd(reason: unknown): void {
        const gen = this.streamGen;
        this.closeSocket();
        remoteStore.clearPointers();
        if (reason === "host_ended") {
            this.status = "error";
            this.error = "The streamer ended LookHere.";
            this.publish();
            return;
        }
        // Relay restart, idle timeout or session max age: the stream may still be live, so try once more.
        this.status = "reconnecting";
        this.error = null;
        this.publish();
        this.scheduleRetry(() => {
            if (gen === this.streamGen && this.active) this.beginJoin(gen, 0, undefined, false);
        }, 1200);
    }

    private handleClose(gen: number, conn: number, info: RoomCloseInfo): void {
        if (gen !== this.streamGen || conn !== this.connGen) return;
        this.ws = null;
        remoteStore.clearPointers();

        if (info.code === 4004) {
            this.status = "reconnecting";
            this.error = null;
            this.publish();
            this.scheduleRetry(() => this.beginJoin(gen, 0, undefined, false), 1000);
            return;
        }
        if (info.code === 4001) {
            if (info.reason === "replaced") {
                this.status = "error";
                this.error = "LookHere is connected in another Discord window.";
                this.publish();
                return;
            }
            // The read-only/verified token expired (for example after a long disconnect). Join again.
            this.status = "reconnecting";
            this.error = null;
            this.publish();
            this.scheduleRetry(() => this.beginJoin(gen, 0, undefined, false), 350);
            return;
        }
        if (info.code === 4007) {
            this.wsAttempt++;
            this.status = "reconnecting";
            this.error = null;
            this.publish();
            const delay = retryDelay(this.wsAttempt - 1, 500, 8000);
            this.scheduleRetry(() => this.connectSocket(gen, conn), delay);
            return;
        }

        this.wsAttempt++;
        this.status = "reconnecting";
        this.error = null;
        this.publish();
        const delay = retryDelay(this.wsAttempt - 1, 500, 8000);
        this.scheduleRetry(() => this.connectSocket(gen, conn), delay);
    }

    /** Re-joins the current stream (used by the context menu and by errors). */
    retry(): void {
        if (!this.active || !this.stream) return;
        this.beginJoin(this.streamGen, 0, undefined, false);
    }

    /** Validates an invite code and, on success, upgrades the current connection to a writable one. */
    async submitInviteCode(input: string): Promise<void> {
        if (!this.active || !this.stream) return;
        const compact = String(input ?? "").toUpperCase().replace(/[^A-Z0-9]/g, "");
        if (compact.length !== 8) {
            this.codeError = "Enter the 8-character invite code.";
            this.publish();
            return;
        }
        if (this.codeSubmitting) return;

        const submit = ++this.codeSubmitSeq;
        const gen = this.streamGen;
        this.codeSubmitting = true;
        this.codeError = null;
        this.publish();

        try {
            const joined = await relayRequest<JoinSessionResponse>(settings.store.relayUrl, "/api/sessions/join", {
                discoveryKey: this.stream.discoveryKey,
                name: currentDisplayName(),
                code: `${compact.slice(0, 4)}-${compact.slice(4)}`
            });
            if (gen !== this.streamGen || submit !== this.codeSubmitSeq || !this.active) return;

            this.clearRetry();
            const oldSocket = this.ws;
            this.ws = null;
            oldSocket?.close();
            const conn = ++this.connGen;
            this.sessionId = joined.sessionId;
            this.viewerToken = joined.viewerToken;
            this.wsUrl = joined.wsUrl;
            this.canPoint = !!joined.canPoint;
            this.codeRequired = !!joined.codeRequired;
            this.codeSubmitting = false;
            this.codeError = null;
            this.error = null;
            this.hostConnected = true;
            this.wsAttempt = 0;
            this.applyConfig(joined.config);
            this.connectSocket(gen, conn);
        } catch (error) {
            if (gen !== this.streamGen || submit !== this.codeSubmitSeq || !this.active) return;
            this.codeSubmitting = false;
            if (error instanceof RelayHttpError) {
                if (error.code === "invalid_code") this.codeError = "Incorrect invite code.";
                else if (error.code === "too_many_attempts") this.codeError = "Too many incorrect codes. Try again in a few minutes.";
                else if (error.code === "session_not_found") this.codeError = "This LookHere session has ended.";
                else this.codeError = "Could not verify the code. Check the relay connection.";
            } else {
                this.codeError = "Could not verify the code. Check the relay connection.";
            }
            this.publish();
        }
    }

    /** Sends one pointer frame at 20-30 Hz. Returns false when pointing is not currently allowed. */
    sendPointer(x: number, y: number): boolean {
        if (!this.active || !this.canPoint || !this.ws) return false;
        return this.ws.send({ t: "p", x, y });
    }

    sendHide(): void {
        this.ws?.send({ t: "h" });
    }

    /** Broadcasts a click ping and draws it locally right away for instant feedback. */
    sendPing(x: number, y: number): boolean {
        if (!this.active || !this.canPoint || !this.ws) return false;
        const sent = this.ws.send({ t: "ping", x, y });
        if (sent) this.addLocalPing(x, y);
        return sent;
    }

    /** Called by the pointer input controller for immediate local feedback; the relay sends it to everyone else. */
    addLocalPing(x: number, y: number): void {
        if (!this.self) return;
        remoteStore.addPing(this.self.id, x, y, ++this.localPingSeq, Date.now());
    }

    private stopInternal(): void {
        this.streamGen++;
        this.connGen++;
        this.codeSubmitSeq++;
        this.clearRetry();
        this.closeSocket();
        this.active = false;
        this.status = "idle";
        this.stream = null;
        this.streamKey = null;
        this.ownerId = null;
        this.sessionId = null;
        this.viewerToken = null;
        this.wsUrl = null;
        this.canPoint = false;
        this.codeRequired = false;
        this.codeSubmitting = false;
        this.codeError = null;
        this.self = null;
        this.viewers.clear();
        this.hostConnected = true;
        this.error = null;
        this.notice = null;
        this.denyReason = null;
        this.wsAttempt = 0;
        this.hadReady = false;
        remoteStore.reset();
        this.publish();
    }

    stop(): void {
        if (!this.active && this.status === "idle") return;
        this.stopInternal();
    }
}

export const viewerManager = new ViewerManager();
