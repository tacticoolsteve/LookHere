import { createHash, randomBytes, randomInt, timingSafeEqual } from "node:crypto";
import { createServer, type IncomingMessage, type Server, type ServerResponse } from "node:http";
import { Duplex } from "node:stream";
import { WebSocket, WebSocketServer, type RawData } from "ws";

import type { DiscordDirectory } from "./discord.js";
import {
    clamp01,
    createJoinCode,
    DEFAULT_CONFIG,
    isNormalizedCoordinate,
    isValidDiscoveryKey,
    LIMITS,
    normalizeConfigPatch,
    normalizeJoinCode,
    PALETTE,
    PROTOCOL_VERSION,
    sanitizeName,
    SERVICE_VERSION,
    WS_PATH,
    CARRIER_PATH,
    type AccessMode,
    type SessionConfig
} from "./protocol.js";

export interface LookHereServerOptions {
    hostGraceMs?: number;
    viewerGraceMs?: number;
    botGraceMs?: number;
    hostProbeMs?: number;
    voiceSweepMs?: number;
    authTimeoutMs?: number;
    heartbeatMs?: number;
    pointerSweepMs?: number;
    drawFadeMs?: number;
    drawSweepMs?: number;
    sessionMaxAgeMs?: number;
    maxSessions?: number;
    maxViewersPerSession?: number;
    maxConnectionsPerIp?: number;
    trustProxy?: boolean;
    log?: (line: string) => void;
    /** Optional Discord bot + OAuth integration. Missing means manual lobby codes only. */
    discord?: DiscordDirectory;
}

export interface LookHereServer {
    server: Server;
    wss: WebSocketServer;
    listen(port: number, host?: string): Promise<number>;
    close(): Promise<void>;
    sessionCount(): number;
    connectionCount(): number;
    drawingPointCount(): number;
}

interface TokenBucket {
    tokens: number;
    updatedAt: number;
    readonly capacity: number;
    readonly refillPerSecond: number;
}

interface RateEntry {
    bucket: TokenBucket;
    lastSeen: number;
}

interface Grant {
    userId: string;
    guildId: string;
    channelId: string;
    role: "host" | "viewer";
    expires: number;
}

interface Viewer {
    voiceUser?: string;
    presenceId?: string;
    avatarUrl?: string;
    id: string;
    tokenHash: string;
    name: string;
    color: string;
    codeVerified: boolean;
    connectedOnce: boolean;
    socket: WebSocket | null;
    disconnectTimer: NodeJS.Timeout | null;
    pointer: { x: number; y: number; lastSeen: number; } | null;
    pingSeq: number;
    lastDenyAt: number;
    lastDenyReason: string;
}

interface DrawStroke {
    viewerId: string;
    sid: number;
    color: string;
    points: Array<{ x: number; y: number; at: number; }>;
    lastAt: number;
}

interface Session {
    hostOnly: boolean;
    voiceHost?: string;
    voiceGuild?: string;
    /** Set while the bot cannot see the voice channel, so membership is unknown rather than lost. */
    unseenSince: number | null;
    id: string;
    discoveryKey: string;
    hostTokenHash: string;
    overlayTokenHash: string;
    joinCode: string;
    config: SessionConfig;
    createdAt: number;
    hostSocket: WebSocket | null;
    hostConnected: boolean;
    hostTimer: NodeJS.Timeout | null;
    overlaySockets: Set<WebSocket>;
    /** Aspect ratio (width / height) of the shared capture area, reported by the host. */
    aspect: number | null;
    viewers: Map<string, Viewer>;
    viewersByToken: Map<string, string>;
    pointers: Map<string, { x: number; y: number; lastSeen: number; }>;
    pointerSweepTimer: NodeJS.Timeout | null;
    strokes: Map<string, DrawStroke>;
    drawSweepTimer: NodeJS.Timeout | null;
    maxAgeTimer: NodeJS.Timeout | null;
    codeFailures: Map<string, { attempts: number; windowStart: number; }>;
    ended: boolean;
}

interface SocketState {
    ip: string;
    bucket: TokenBucket;
    /** Allowance for frames over the normal rate, such as the backlog of a connection that froze. */
    excess: TokenBucket;
    authTimer: NodeJS.Timeout | null;
    authed: boolean;
    role: "host" | "viewer" | "overlay" | null;
    sessionId: string | null;
    viewerId: string | null;
    alive: boolean;
    /** The app answers our "alive" messages. Render answers WebSocket pings itself, even for a computer that is gone. */
    answers: boolean;
}

const ALIVE = JSON.stringify({ t: "alive" });

function sha256(value: string): string {
    return createHash("sha256").update(value, "utf8").digest("hex");
}

function safeHashEqual(actualHex: string, expectedHex: string): boolean {
    const a = Buffer.from(actualHex, "hex");
    const b = Buffer.from(expectedHex, "hex");
    return a.length === b.length && timingSafeEqual(a, b);
}

function makeBucket(capacity: number, refillPerSecond: number, now = Date.now()): TokenBucket {
    return { tokens: capacity, updatedAt: now, capacity, refillPerSecond };
}

function takeToken(bucket: TokenBucket, now = Date.now(), cost = 1): boolean {
    const elapsed = Math.max(0, now - bucket.updatedAt) / 1000;
    bucket.tokens = Math.min(bucket.capacity, bucket.tokens + elapsed * bucket.refillPerSecond);
    bucket.updatedAt = now;
    if (bucket.tokens < cost) return false;
    bucket.tokens -= cost;
    return true;
}

function parseToken(value: unknown): value is string {
    return typeof value === "string" && value.length >= 24 && value.length <= 128;
}

function jsonString(value: unknown): string | null {
    return JSON.stringify(value);
}

class RateLimiter {
    private readonly entries = new Map<string, RateEntry>();

    consume(key: string, capacity: number, refillPerSecond: number, now = Date.now()): boolean {
        let entry = this.entries.get(key);
        if (!entry) {
            entry = { bucket: makeBucket(capacity, refillPerSecond, now), lastSeen: now };
            this.entries.set(key, entry);
        }
        entry.lastSeen = now;
        return takeToken(entry.bucket, now);
    }

    prune(now = Date.now(), maxIdleMs = 10 * 60 * 1000): void {
        for (const [key, entry] of this.entries) {
            if (now - entry.lastSeen > maxIdleMs) this.entries.delete(key);
        }
    }

    clear(): void {
        this.entries.clear();
    }
}

export function createLookHereServer(options: LookHereServerOptions = {}): LookHereServer {
    const opts = {
        hostGraceMs: options.hostGraceMs ?? LIMITS.hostGraceMs,
        viewerGraceMs: options.viewerGraceMs ?? LIMITS.viewerGraceMs,
        botGraceMs: options.botGraceMs ?? LIMITS.botGraceMs,
        hostProbeMs: options.hostProbeMs ?? LIMITS.hostProbeMs,
        voiceSweepMs: options.voiceSweepMs ?? 5000,
        authTimeoutMs: options.authTimeoutMs ?? LIMITS.authTimeoutMs,
        heartbeatMs: options.heartbeatMs ?? 15000,
        pointerSweepMs: options.pointerSweepMs ?? 500,
        drawFadeMs: options.drawFadeMs ?? LIMITS.drawFadeMs,
        drawSweepMs: options.drawSweepMs ?? 500,
        sessionMaxAgeMs: options.sessionMaxAgeMs ?? LIMITS.sessionMaxAgeMs,
        maxSessions: options.maxSessions ?? LIMITS.maxSessions,
        maxViewersPerSession: options.maxViewersPerSession ?? LIMITS.maxViewersPerSession,
        maxConnectionsPerIp: options.maxConnectionsPerIp ?? LIMITS.maxConnectionsPerIp,
        trustProxy: options.trustProxy ?? process.env.TRUST_PROXY === "1",
        log: options.log ?? (() => { }),
        discord: options.discord
    };

    const sessions = new Map<string, Session>();
    const sessionsByDiscovery = new Map<string, string>();
    const sockets = new Map<WebSocket, SocketState>();
    const httpLimiter = new RateLimiter();
    const openByIp = new Map<string, number>();
    const startedAt = Date.now();
    let connectionCount = 0;
    let closed = false;

    const wss = new WebSocketServer({
        noServer: true,
        perMessageDeflate: false,
        maxPayload: LIMITS.wsPayloadBytes
    });

    /** Connections to Discord that apps provide. Each carries one sign-in check. */
    const carriers = new WebSocketServer({ noServer: true, perMessageDeflate: false, maxPayload: 65536 });

    const hostIpOf = (req: IncomingMessage): string => {
        if (opts.trustProxy) {
            const forwarded = req.headers["x-forwarded-for"];
            const raw = Array.isArray(forwarded) ? forwarded[0] : forwarded;
            const first = raw?.split(",")[0]?.trim();
            if (first) return first;
        }
        return req.socket.remoteAddress ?? "unknown";
    };

    const publicWsUrl = (req: IncomingMessage): string => {
        const forwarded = req.headers["x-forwarded-proto"];
        const protoRaw = Array.isArray(forwarded) ? forwarded[0] : forwarded;
        const proto = protoRaw?.split(",")[0]?.trim() || ((req.socket as { encrypted?: boolean; }).encrypted ? "https" : "http");
        const host = req.headers.host || "127.0.0.1";
        return `${proto === "https" ? "wss" : "ws"}://${host}${WS_PATH}`;
    };

    function sendRaw(ws: WebSocket | null, payload: string, droppable = false): void {
        if (!ws || ws.readyState !== WebSocket.OPEN) return;
        // Pointer frames are disposable. Never queue stale positions for slow clients.
        if (droppable && ws.bufferedAmount > 32768) return;
        if (!droppable && ws.bufferedAmount > 262144) {
            ws.terminate();
            return;
        }
        ws.send(payload, err => {
            if (err) opts.log("ws send failed");
        });
    }

    function send(ws: WebSocket | null, message: unknown, droppable = false): void {
        const payload = jsonString(message);
        if (payload) sendRaw(ws, payload, droppable);
    }

    /**
     * Disconnects an app and says why. Render does not pass close codes on and leaves the app waiting for 20 seconds,
     * so the reason also goes out as an ordinary message.
     */
    function closeSocket(ws: WebSocket | null, code: number, reason: string): void {
        if (!ws || ws.readyState === WebSocket.CLOSED) return;
        if (ws.readyState !== WebSocket.OPEN) {
            ws.terminate();
            return;
        }
        reason = reason.slice(0, 100);
        send(ws, { t: "closed", code, reason });
        ws.close(code, reason);
    }

    function statePayload(session: Session, canPoint: boolean, codeRequired: boolean): string {
        return JSON.stringify({
            t: "state",
            enabled: session.config.enabled,
            access: session.config.access,
            maxPointers: session.config.maxPointers,
            cursorTimeoutMs: session.config.cursorTimeoutMs,
            hostConnected: session.hostConnected,
            canPoint,
            codeRequired
        });
    }

    function broadcastState(session: Session): void {
        if (session.ended) return;
        const hostCanPoint = false;
        sendRaw(session.hostSocket, statePayload(session, hostCanPoint, false));
        const overlayPayload = statePayload(session, false, false);
        for (const ws of session.overlaySockets) sendRaw(ws, overlayPayload);
        for (const viewer of session.viewers.values()) {
            if (!viewer.socket) continue;
            const canPoint = canViewerPoint(session, viewer);
            const codeRequired = session.config.access === "code" && !viewer.codeVerified;
            sendRaw(viewer.socket, statePayload(session, canPoint, codeRequired));
        }
    }

    function viewerPayload(viewer: Viewer) {
        return { id: viewer.id, name: viewer.name, color: viewer.color, avatarUrl: viewer.avatarUrl, presenceId: viewer.presenceId };
    }

    function pointersPayload(session: Session): Array<{ id: string; x: number; y: number; }> {
        return [...session.pointers.entries()].map(([id, p]) => ({ id, x: p.x, y: p.y }));
    }

    function viewersPayload(session: Session): Array<{ id: string; name: string; color: string; }> {
        return [...session.viewers.values()].filter(v => v.socket).map(viewerPayload);
    }

    function broadcastPeers(session: Session, payload: string, exclude?: WebSocket, droppable = false, coordinates = false): void {
        if (session.ended) return;
        if (session.hostSocket && session.hostSocket !== exclude) sendRaw(session.hostSocket, payload, droppable);
        for (const ws of session.overlaySockets) {
            if (ws !== exclude) sendRaw(ws, payload, droppable);
        }
        if (coordinates && session.hostOnly) return;
        for (const viewer of session.viewers.values()) {
            if (viewer.socket && viewer.socket !== exclude) sendRaw(viewer.socket, payload, droppable);
        }
    }

    function canViewerPoint(session: Session, viewer: Viewer): boolean {
        if (!session.hostConnected || !session.config.enabled) return false;
        switch (session.config.access) {
            case "open": return true;
            case "code": return viewer.codeVerified;
            case "locked": return false;
        }
    }

    function stopPointerSweep(session: Session): void {
        if (session.pointerSweepTimer) {
            clearInterval(session.pointerSweepTimer);
            session.pointerSweepTimer = null;
        }
    }

    function clearPointers(session: Session): void {
        stopPointerSweep(session);
        for (const viewer of session.viewers.values()) viewer.pointer = null;
        session.pointers.clear();
        stopDrawSweep(session);
        session.strokes.clear();
        broadcastPeers(session, JSON.stringify({ t: "clear" }));
    }

    function stopDrawSweep(session: Session): void {
        if (session.drawSweepTimer) {
            clearInterval(session.drawSweepTimer);
            session.drawSweepTimer = null;
        }
    }

    function totalDrawingPoints(session: Session): number {
        let total = 0;
        for (const stroke of session.strokes.values()) total += stroke.points.length;
        return total;
    }

    function pruneDrawings(session: Session, now: number): void {
        const cutoff = now - opts.drawFadeMs;
        for (const [key, stroke] of session.strokes) {
            let keep = 0;
            for (const point of stroke.points) {
                if (point.at > cutoff) stroke.points[keep++] = point;
            }
            stroke.points.length = keep;
            if (keep === 0) session.strokes.delete(key);
        }
        if (session.strokes.size === 0) stopDrawSweep(session);
    }

    function ensureDrawSweep(session: Session): void {
        if (session.drawSweepTimer) return;
        session.drawSweepTimer = setInterval(() => {
            if (session.ended) return;
            pruneDrawings(session, Date.now());
        }, Math.max(10, opts.drawSweepMs));
        session.drawSweepTimer.unref?.();
    }

    function removeViewerDrawings(session: Session, viewerId: string): void {
        for (const [key, stroke] of session.strokes) {
            if (stroke.viewerId === viewerId) session.strokes.delete(key);
        }
        if (session.strokes.size === 0) stopDrawSweep(session);
    }

    function removeActivePointer(session: Session, viewer: Viewer, notify: boolean): void {
        if (!viewer.pointer) return;
        viewer.pointer = null;
        session.pointers.delete(viewer.id);
        if (notify) {
            broadcastPeers(session, JSON.stringify({ t: "h", id: viewer.id }));
            broadcastPeers(session, JSON.stringify({ t: "count", pointing: session.pointers.size }));
        }
        if (session.pointers.size === 0) stopPointerSweep(session);
    }

    function sweepPointers(session: Session): void {
        if (session.ended) return;
        const now = Date.now();
        const ttl = session.config.cursorTimeoutMs + 250;
        let removed = false;
        for (const [id, pointer] of session.pointers) {
            if (now - pointer.lastSeen <= ttl) continue;
            const viewer = session.viewers.get(id);
            if (viewer) viewer.pointer = null;
            session.pointers.delete(id);
            removed = true;
            broadcastPeers(session, JSON.stringify({ t: "h", id }));
        }
        if (removed) {
            broadcastPeers(session, JSON.stringify({ t: "count", pointing: session.pointers.size }));
        }
        if (session.pointers.size === 0) stopPointerSweep(session);
    }

    function ensurePointerSweep(session: Session): void {
        if (session.pointerSweepTimer) return;
        session.pointerSweepTimer = setInterval(() => sweepPointers(session), opts.pointerSweepMs);
        session.pointerSweepTimer.unref?.();
    }

    function clearTimer(timer: NodeJS.Timeout | null): null {
        if (timer) clearTimeout(timer);
        return null;
    }

    function endSession(session: Session, reason: string): void {
        if (session.ended) return;
        session.ended = true;
        stopPointerSweep(session);
        stopDrawSweep(session);
        session.hostTimer = clearTimer(session.hostTimer);
        session.maxAgeTimer = clearTimer(session.maxAgeTimer);
        sessions.delete(session.id);
        if (sessionsByDiscovery.get(session.discoveryKey) === session.id) {
            sessionsByDiscovery.delete(session.discoveryKey);
        }

        const payload = JSON.stringify({ t: "end", reason });
        const allSockets: WebSocket[] = [];
        if (session.hostSocket) allSockets.push(session.hostSocket);
        allSockets.push(...session.overlaySockets);
        for (const viewer of session.viewers.values()) {
            viewer.disconnectTimer = clearTimer(viewer.disconnectTimer);
            if (viewer.socket) allSockets.push(viewer.socket);
        }
        for (const ws of allSockets) {
            sendRaw(ws, payload);
            closeSocket(ws, 4004, reason);
        }
        session.hostSocket = null;
        session.overlaySockets.clear();
        session.viewers.clear();
        session.viewersByToken.clear();
        session.pointers.clear();
        session.strokes.clear();
        opts.log(`session ended (${reason})`);
    }

    function armHostExpiry(session: Session): void {
        session.hostTimer = clearTimer(session.hostTimer);
        session.hostTimer = setTimeout(() => {
            session.hostTimer = null;
            if (!session.ended && !session.hostConnected) endSession(session, "host_timeout");
        }, opts.hostGraceMs);
        session.hostTimer.unref?.();
    }

    function removeViewer(session: Session, viewerId: string, broadcastLeave: boolean): void {
        if (session.ended) return;
        const viewer = session.viewers.get(viewerId);
        if (!viewer || viewer.socket) return;
        viewer.disconnectTimer = clearTimer(viewer.disconnectTimer);
        session.viewers.delete(viewerId);
        session.viewersByToken.delete(viewer.tokenHash);
        session.pointers.delete(viewerId);
        removeViewerDrawings(session, viewerId);
        if (broadcastLeave) {
            broadcastPeers(session, JSON.stringify({ t: "leave", id: viewerId }));
            broadcastPeers(session, JSON.stringify({ t: "count", pointing: session.pointers.size }));
        }
        if (session.pointers.size === 0) stopPointerSweep(session);
    }

    function detachViewerSocket(session: Session, viewer: Viewer, ws: WebSocket): void {
        if (viewer.socket !== ws) return;
        viewer.socket = null;
        removeActivePointer(session, viewer, true);
        removeViewerDrawings(session, viewer.id);
        // Keep the token available for reconnects, but only show live connections.
        broadcastPeers(session, JSON.stringify({ t: "leave", id: viewer.id }));
        viewer.disconnectTimer = clearTimer(viewer.disconnectTimer);
        viewer.disconnectTimer = setTimeout(() => {
            viewer.disconnectTimer = null;
            removeViewer(session, viewer.id, false);
        }, opts.viewerGraceMs);
        viewer.disconnectTimer.unref?.();
    }

    function detachHostSocket(session: Session, ws: WebSocket): void {
        if (session.hostSocket !== ws) return;
        session.hostSocket = null;
        session.hostConnected = false;
        clearPointers(session);
        broadcastState(session);
        armHostExpiry(session);
    }

    function pickColor(session: Session): string {
        const used = new Set([...session.viewers.values()].map(v => v.color));
        for (const color of PALETTE) {
            if (!used.has(color)) return color;
        }
        return PALETTE[randomInt(PALETTE.length)]!;
    }

    function newViewerId(session: Session): string {
        for (let i = 0; i < 10; i++) {
            const id = randomBytes(5).toString("base64url");
            if (!session.viewers.has(id)) return id;
        }
        return randomBytes(8).toString("base64url");
    }

    function denyViewer(viewer: Viewer, reason: string, now: number): void {
        if (viewer.lastDenyReason === reason && now - viewer.lastDenyAt <= 1000) return;
        viewer.lastDenyAt = now;
        viewer.lastDenyReason = reason;
        send(viewer.socket, { t: "deny", reason });
    }

    function handlePointer(session: Session, viewer: Viewer, msg: Record<string, unknown>): void {
        if (!isNormalizedCoordinate(msg.x) || !isNormalizedCoordinate(msg.y)) return;
        const now = Date.now();
        const allowed = canViewerPoint(session, viewer);
        if (!allowed) {
            removeActivePointer(session, viewer, true);
            denyViewer(viewer, "not_allowed", now);
            return;
        }

        const active = viewer.pointer !== null;
        if (!active && session.pointers.size >= session.config.maxPointers) {
            denyViewer(viewer, "max_pointers", now);
            return;
        }

        const x = Math.round(clamp01(msg.x) * 10000) / 10000;
        const y = Math.round(clamp01(msg.y) * 10000) / 10000;
        const entry = { x, y, lastSeen: now };
        viewer.pointer = entry;
        session.pointers.set(viewer.id, entry);
        ensurePointerSweep(session);
        if (!active) {
            broadcastPeers(session, JSON.stringify({ t: "count", pointing: session.pointers.size }));
        }
        broadcastPeers(
            session,
            JSON.stringify({ t: "p", id: viewer.id, x, y }),
            viewer.socket ?? undefined,
            true, true
        );
    }

    function handleDraw(session: Session, viewer: Viewer, msg: Record<string, unknown>): void {
        if (!isNormalizedCoordinate(msg.x) || !isNormalizedCoordinate(msg.y)) return;
        const strokeId = msg.s;
        if (typeof strokeId !== "number" || !Number.isInteger(strokeId) || strokeId < 0 || strokeId > LIMITS.maxDrawId) return;
        const now = Date.now();
        if (!canViewerPoint(session, viewer)) {
            removeActivePointer(session, viewer, true);
            denyViewer(viewer, "not_allowed", now);
            return;
        }

        // Only one frame per tick is sent while drawing, so the drawing frame also moves the pointer.
        const active = viewer.pointer !== null;
        if (!active && session.pointers.size >= session.config.maxPointers) {
            denyViewer(viewer, "max_pointers", now);
            return;
        }

        pruneDrawings(session, now);
        const key = viewer.id + ":" + strokeId;
        let stroke = session.strokes.get(key);
        if (!stroke) {
            const drawers = new Set<string>();
            let ownStrokes = 0;
            let oldestOwnKey: string | null = null;
            let oldestOwnAt = Infinity;
            for (const [candidateKey, candidate] of session.strokes) {
                drawers.add(candidate.viewerId);
                if (candidate.viewerId !== viewer.id) continue;
                ownStrokes++;
                if (candidate.lastAt < oldestOwnAt) { oldestOwnAt = candidate.lastAt; oldestOwnKey = candidateKey; }
            }
            if (!drawers.has(viewer.id) && drawers.size >= LIMITS.maxDrawingViewers) {
                // Too many simultaneous drawers: keep pointing and pointer movement, store no more strokes.
                const capX = Math.round(clamp01(msg.x) * 10000) / 10000;
                const capY = Math.round(clamp01(msg.y) * 10000) / 10000;
                const capEntry = { x: capX, y: capY, lastSeen: now };
                viewer.pointer = capEntry;
                session.pointers.set(viewer.id, capEntry);
                ensurePointerSweep(session);
                if (!active) {
                    broadcastPeers(session, JSON.stringify({ t: "count", pointing: session.pointers.size }));
                }
                broadcastPeers(
                    session,
                    JSON.stringify({ t: "p", id: viewer.id, x: capX, y: capY }),
                    viewer.socket ?? undefined,
                    true, true
                );
                return;
            }
            if (ownStrokes >= LIMITS.maxStrokesPerViewer && oldestOwnKey) session.strokes.delete(oldestOwnKey);
            if (session.strokes.size >= LIMITS.maxDrawStrokes) {
                let oldestKey: string | null = null;
                let oldestAt = Infinity;
                for (const [candidateKey, candidate] of session.strokes) {
                    if (candidate.lastAt < oldestAt) { oldestAt = candidate.lastAt; oldestKey = candidateKey; }
                }
                if (oldestKey) session.strokes.delete(oldestKey);
            }
            stroke = { viewerId: viewer.id, sid: strokeId, color: viewer.color, points: [], lastAt: now };
            session.strokes.set(key, stroke);
        }

        const x = Math.round(clamp01(msg.x) * 10000) / 10000;
        const y = Math.round(clamp01(msg.y) * 10000) / 10000;
        const last = stroke.points[stroke.points.length - 1];
        const duplicate = last !== undefined && last.x === x && last.y === y;
        let accepted = false;
        if (!duplicate) {
            // Sliding point window: drop the oldest point of a long stroke, and the oldest other stroke if the session is full.
            if (stroke.points.length >= LIMITS.maxDrawPointsPerStroke) stroke.points.shift();
            if (totalDrawingPoints(session) >= LIMITS.maxDrawPoints) {
                let oldestKey: string | null = null;
                let oldestAt = Infinity;
                for (const [candidateKey, candidate] of session.strokes) {
                    if (candidateKey === key || candidate.points.length === 0) continue;
                    if (candidate.lastAt < oldestAt) { oldestAt = candidate.lastAt; oldestKey = candidateKey; }
                }
                if (oldestKey) session.strokes.delete(oldestKey);
            }
            if (totalDrawingPoints(session) < LIMITS.maxDrawPoints) {
                stroke.points.push({ x, y, at: now });
                accepted = true;
            }
        }
        stroke.lastAt = now;
        if (accepted) ensureDrawSweep(session);
        else if (stroke.points.length === 0) session.strokes.delete(key);

        const entry = { x, y, lastSeen: now };
        viewer.pointer = entry;
        session.pointers.set(viewer.id, entry);
        ensurePointerSweep(session);
        if (!active) {
            broadcastPeers(session, JSON.stringify({ t: "count", pointing: session.pointers.size }));
        }
        if (accepted) {
            broadcastPeers(
                session,
                JSON.stringify({ t: "d", id: viewer.id, s: strokeId, x, y, c: viewer.color }),
                viewer.socket ?? undefined,
                true, true
            );
        }
    }

    function handleHostMessage(session: Session, msg: Record<string, unknown>): void {
        switch (msg.t) {
            case "config": {
                const next = normalizeConfigPatch(msg, session.config);
                if (!next) return;
                const changed = (Object.keys(next) as Array<keyof SessionConfig>).some(k => next[k] !== session.config[k]);
                if (!changed) {
                    broadcastState(session);
                    return;
                }
                clearPointers(session);
                for (const viewer of session.viewers.values()) viewer.lastDenyReason = "";
                session.config = next;
                broadcastState(session);
                return;
            }
            case "clear": {
                clearPointers(session);
                return;
            }
            case "end": {
                endSession(session, "host_ended");
                return;
            }
            case "meta": {
                // Optional drawing metadata. Older relays ignore it; newer ones share the stream aspect
                // with viewers and overlays so letterboxed videos map pointers correctly.
                const raw = msg.aspect;
                if (typeof raw !== "number" || !Number.isFinite(raw) || raw < LIMITS.aspectMin || raw > LIMITS.aspectMax) return;
                const aspect = Math.round(raw * 10000) / 10000;
                if (session.aspect === aspect) return;
                session.aspect = aspect;
                const payload = JSON.stringify({ t: "meta", aspect });
                for (const ws of session.overlaySockets) sendRaw(ws, payload);
                for (const viewer of session.viewers.values()) {
                    if (viewer.socket) sendRaw(viewer.socket, payload);
                }
                return;
            }
            default:
                return;
        }
    }

    function handleViewerMessage(session: Session, viewer: Viewer, state: SocketState, msg: Record<string, unknown>): void {
        switch (msg.t) {
            case "p":
                handlePointer(session, viewer, msg);
                return;
            case "d":
                handleDraw(session, viewer, msg);
                return;
            case "h":
                removeActivePointer(session, viewer, true);
                return;
            case "ping": {
                if (!isNormalizedCoordinate(msg.x) || !isNormalizedCoordinate(msg.y)) return;
                if (!canViewerPoint(session, viewer)) return;
                const x = Math.round(clamp01(msg.x) * 10000) / 10000;
                const y = Math.round(clamp01(msg.y) * 10000) / 10000;
                viewer.pingSeq = (viewer.pingSeq + 1) % 1_000_000;
                broadcastPeers(
                    session,
                    JSON.stringify({ t: "ping", id: viewer.id, x, y, n: viewer.pingSeq }),
                    viewer.socket ?? undefined, false, true
                );
                return;
            }
            default:
                return;
        }
    }

    function handleAuth(ws: WebSocket, state: SocketState, msg: Record<string, unknown>): void {
        if (state.authed) {
            closeSocket(ws, 4001, "already_authenticated");
            return;
        }
        const { role, sessionId, token } = msg;
        if ((role !== "host" && role !== "viewer" && role !== "overlay") || typeof sessionId !== "string" || !parseToken(token)) {
            closeSocket(ws, 4001, "bad_auth");
            return;
        }
        const session = sessions.get(sessionId);
        if (!session || session.ended) {
            closeSocket(ws, 4004, "session_ended");
            return;
        }
        const tokenHash = sha256(token);
        state.authTimer = clearTimer(state.authTimer);
        state.answers = msg.alive === true;

        if (role === "host") {
            if (!safeHashEqual(tokenHash, session.hostTokenHash)) {
                closeSocket(ws, 4001, "bad_auth");
                return;
            }
            if (session.hostSocket && session.hostSocket !== ws) {
                closeSocket(session.hostSocket, 4001, "replaced");
            }
            session.hostSocket = ws;
            session.hostConnected = true;
            session.hostTimer = clearTimer(session.hostTimer);
            state.authed = true;
            state.role = "host";
            state.sessionId = session.id;
            send(ws, {
                t: "ready",
                v: PROTOCOL_VERSION,
                role: "host",
                sessionId: session.id,
                config: session.config,
                joinCode: session.joinCode,
                viewers: viewersPayload(session),
                pointers: pointersPayload(session),
                pointingCount: session.pointers.size,
                hostConnected: true,
                aspect: session.aspect
            });
            broadcastState(session);
            return;
        }

        if (role === "overlay") {
            if (!safeHashEqual(tokenHash, session.overlayTokenHash)) {
                closeSocket(ws, 4001, "bad_auth");
                return;
            }
            session.overlaySockets.add(ws);
            state.authed = true;
            state.role = "overlay";
            state.sessionId = session.id;
            send(ws, {
                t: "ready",
                v: PROTOCOL_VERSION,
                role: "overlay",
                sessionId: session.id,
                config: session.config,
                viewers: viewersPayload(session),
                pointers: pointersPayload(session),
                aspect: session.aspect
            });
            return;
        }

        const viewerId = session.viewersByToken.get(tokenHash);
        const viewer = viewerId ? session.viewers.get(viewerId) : undefined;
        if (!viewer || !safeHashEqual(tokenHash, viewer.tokenHash)) {
            closeSocket(ws, 4001, "bad_auth");
            return;
        }
        if (viewer.socket && viewer.socket !== ws) {
            closeSocket(viewer.socket, 4001, "replaced");
        }
        if (typeof msg.cursorColor === "string" && /^#[0-9a-f]{6}$/i.test(msg.cursorColor)) {
            viewer.color = msg.cursorColor.toUpperCase();
        }
        viewer.socket = ws;
        viewer.connectedOnce = true;
        viewer.disconnectTimer = clearTimer(viewer.disconnectTimer);
        state.authed = true;
        state.role = "viewer";
        state.sessionId = session.id;
        state.viewerId = viewer.id;

        const others = viewersPayload(session).filter(v => v.id !== viewer.id);
        send(ws, {
            t: "ready",
            v: PROTOCOL_VERSION,
            role: "viewer",
            sessionId: session.id,
            config: session.config,
            canPoint: canViewerPoint(session, viewer),
            codeRequired: session.config.access === "code" && !viewer.codeVerified,
            drawing: true,
            self: viewerPayload(viewer),
            viewers: others,
            pointers: session.hostOnly ? [] : pointersPayload(session),
            aspect: session.aspect
        });
        broadcastPeers(session, JSON.stringify({ t: "join", viewer: viewerPayload(viewer) }), ws);
    }

    function handleMessage(ws: WebSocket, raw: RawData): void {
        const state = sockets.get(ws);
        if (!state || ws.readyState !== WebSocket.OPEN) return;
        const now = Date.now();
        // A connection that froze for a moment delivers its backlog all at once. Skip those frames instead of
        // disconnecting the person, and only cut off senders that keep flooding.
        const over = !takeToken(state.bucket, now);
        if (over && (!state.authed || !takeToken(state.excess, now))) {
            closeSocket(ws, 4002, "rate_limited");
            return;
        }
        let parsed: unknown;
        try {
            parsed = JSON.parse(raw.toString());
        } catch {
            return;
        }
        if (parsed === null || typeof parsed !== "object" || Array.isArray(parsed)) return;
        const msg = parsed as Record<string, unknown>;
        if (over && (msg.t === "p" || msg.t === "d" || msg.t === "ping")) return;

        if (!state.authed) {
            if (msg.t === "auth") handleAuth(ws, state, msg);
            return;
        }
        const session = state.sessionId ? sessions.get(state.sessionId) : undefined;
        if (!session || session.ended) {
            closeSocket(ws, 4004, "session_ended");
            return;
        }
        if (state.role === "host" && session.hostSocket === ws) {
            handleHostMessage(session, msg);
        } else if (state.role === "viewer" && state.viewerId) {
            const viewer = session.viewers.get(state.viewerId);
            if (viewer && viewer.socket === ws) handleViewerMessage(session, viewer, state, msg);
        }
    }

    function cleanupSocket(ws: WebSocket): void {
        const state = sockets.get(ws);
        if (!state) return;
        sockets.delete(ws);
        connectionCount = Math.max(0, connectionCount - 1);
        const remaining = (openByIp.get(state.ip) ?? 1) - 1;
        if (remaining <= 0) openByIp.delete(state.ip);
        else openByIp.set(state.ip, remaining);
        if (state.authTimer) clearTimeout(state.authTimer);

        if (!state.authed || !state.sessionId || !state.role) return;
        const session = sessions.get(state.sessionId);
        if (!session || session.ended) return;
        if (state.role === "host") detachHostSocket(session, ws);
        else if (state.role === "overlay") session.overlaySockets.delete(ws);
        else if (state.role === "viewer" && state.viewerId) {
            const viewer = session.viewers.get(state.viewerId);
            if (viewer) detachViewerSocket(session, viewer, ws);
        }
    }

    wss.on("connection", (ws: WebSocket, req: IncomingMessage) => {
        const ip = hostIpOf(req);
        const state: SocketState = {
            ip,
            bucket: makeBucket(48, 36),
            excess: makeBucket(600, 36),
            authTimer: null,
            authed: false,
            role: null,
            sessionId: null,
            viewerId: null,
            alive: true,
            answers: false
        };
        sockets.set(ws, state);
        connectionCount++;
        openByIp.set(ip, (openByIp.get(ip) ?? 0) + 1);

        state.authTimer = setTimeout(() => {
            if (!state.authed) closeSocket(ws, 4008, "auth_timeout");
        }, opts.authTimeoutMs);
        state.authTimer.unref?.();

        ws.on("message", (data, binary) => {
            state.alive = true;
            if (binary) { closeSocket(ws, 1003, "text_only"); return; }
            try {
                handleMessage(ws, data);
            } catch (error) {
                opts.log(`message handler error: ${error instanceof Error ? error.message : "unknown"}`);
            }
        });
        ws.on("pong", () => { if (!state.answers) state.alive = true; });
        ws.on("close", () => cleanupSocket(ws));
        ws.on("error", () => cleanupSocket(ws));
    });

    function readJson(req: IncomingMessage): Promise<{ ok: true; value: Record<string, unknown>; } | { ok: false; status: number; error: string; }> {
        return new Promise(resolve => {
            const chunks: Buffer[] = [];
            let size = 0;
            let done = false;
            req.on("data", (chunk: Buffer) => {
                if (done) return;
                size += chunk.length;
                if (size > LIMITS.bodyBytes) {
                    done = true;
                    resolve({ ok: false, status: 413, error: "body_too_large" });
                    req.resume();
                    return;
                }
                chunks.push(chunk);
            });
            req.on("end", () => {
                if (done) return;
                done = true;
                try {
                    const text = Buffer.concat(chunks).toString("utf8");
                    const value = text ? JSON.parse(text) : {};
                    if (value === null || typeof value !== "object" || Array.isArray(value)) {
                        resolve({ ok: false, status: 400, error: "invalid_body" });
                    } else {
                        resolve({ ok: true, value: value as Record<string, unknown> });
                    }
                } catch {
                    resolve({ ok: false, status: 400, error: "invalid_json" });
                }
            });
            req.on("error", () => {
                if (done) return;
                done = true;
                resolve({ ok: false, status: 400, error: "request_error" });
            });
        });
    }

    function baseHeaders(res: ServerResponse): void {
        res.setHeader("Access-Control-Allow-Origin", "*");
        res.setHeader("Access-Control-Allow-Headers", "content-type, authorization");
        res.setHeader("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
        res.setHeader("Cache-Control", "no-store");
        res.setHeader("X-Content-Type-Options", "nosniff");
        res.setHeader("Referrer-Policy", "no-referrer");
    }

    function respond(res: ServerResponse, status: number, body?: Record<string, unknown>): void {
        baseHeaders(res);
        if (body === undefined) {
            res.writeHead(status);
            res.end();
            return;
        }
        const payload = JSON.stringify(body);
        res.writeHead(status, {
            "Content-Type": "application/json; charset=utf-8",
            "Content-Length": Buffer.byteLength(payload)
        });
        res.end(payload);
    }

    // Automatic streams use a reserved namespace. Legacy plugin keys and manual codes
    // have no access to these sessions, even when all Discord IDs are known.
    const grants = new Map<string, Grant>();
    const leases = new Map<string, number>();
    const profiles = new Map<string, { handle?: string; name: string; avatarUrl?: string }>();
    function displayName(guildId: string, id: string): string {
        return sanitizeName(opts.discord?.nicknameFor?.(guildId, id) || profiles.get(id)?.name || profiles.get(id)?.handle);
    }
    function avatarUrl(user: { id: string; avatar?: string }): string | undefined {
        if (!/^\d{5,32}$/.test(user.id)) return undefined;
        if (user.avatar && /^(a_)?[a-f0-9]{32}$/.test(user.avatar))
            return "https://cdn.discordapp.com/avatars/" + user.id + "/" + user.avatar + ".png?size=64";
        return "https://cdn.discordapp.com/embed/avatars/" + (BigInt(user.id) >> 22n) % 6n + ".png";
    }
    function issueGrant(grant: Grant): string {
        const token = randomBytes(32).toString("base64url");
        if (grants.size >= 4096) grants.delete(grants.keys().next().value!);
        grants.set(sha256(token), grant);
        return token;
    }

    function voiceDiscovery(guild: string, channel: string, owner: string): string {
        const input = ["lookhere", "v1", guild, channel, owner].join(":");
        return "vc1_" + createHash("sha256").update(input).digest().subarray(0, 16).toString("base64url");
    }

    /** A lease is renewed by each verified lobby request. New access needs one. Running streams rely on the bot. */
    const signedIn = (userId: string) => (leases.get(userId) ?? 0) > Date.now();

    function matchingLobby(userId: string, key: string, host: boolean, grant?: Grant) {
        if (!opts.discord?.botReady()) return false;
        const lobby = opts.discord.lobbyFor(userId);
        if (!lobby || (grant && (grant.guildId !== lobby.guildId || grant.channelId !== lobby.channelId))) return false;
        const matched = lobby.streams.some(stream => {
            if (host !== (stream.userId === userId)) return false;
            return key === voiceDiscovery(lobby.guildId, lobby.channelId, stream.userId);
        });
        return matched && lobby;
    }

    const voiceKey = /^vc1_[A-Za-z0-9_-]{22}$/;
    function authorize(req: IncomingMessage, key: string, role: Grant["role"]) {
        const header = req.headers.authorization ?? "";
        if (!/^Bearer [A-Za-z0-9_-]{43}$/.test(header)) return;
        const hash = sha256(header.slice(7));
        const grant = grants.get(hash);
        if (!grant || grant.role !== role || grant.expires <= Date.now() || !signedIn(grant.userId)
            || !matchingLobby(grant.userId, key, role === "host", grant)) return;
        // Consumption is synchronous with creation. A host which hasn't connected
        // yet must not burn a waiting viewer's permission on every 404.
        return { guildId: grant.guildId, userId: grant.userId, consume: () => grants.delete(hash) };
    }

    /** Whether the bot currently receives voice states for this server. */
    function canSee(guildId: string | undefined): boolean {
        return opts.discord?.botReady() === true && (!guildId || opts.discord.guildReady?.(guildId) !== false);
    }

    function reconcileVoice(): void {
        const now = Date.now();
        for (const session of sessions.values()) {
            if (!session.voiceHost) continue;
            if (!canSee(session.voiceGuild)) {
                // Discord closes bot connections as a matter of routine. Nobody has left the call, so keep the
                // stream running and check again once the bot is back. New access still needs a working bot.
                session.unseenSince ??= now;
                if (now - session.unseenSince < opts.botGraceMs) continue;
            } else session.unseenSince = null;
            if (!matchingLobby(session.voiceHost, session.discoveryKey, true)) {
                endSession(session, "voice_ended");
                continue;
            }
            for (const viewer of session.viewers.values()) {
                const lobby = viewer.voiceUser && matchingLobby(viewer.voiceUser, session.discoveryKey, false);
                if (lobby && viewer.voiceUser) {
                    const name = displayName(lobby.guildId, viewer.voiceUser);
                    if (viewer.name !== name) {
                        viewer.name = name;
                        if (viewer.socket) broadcastPeers(session, JSON.stringify({ t: "join", viewer: viewerPayload(viewer) }), viewer.socket);
                    }
                    continue;
                }
                const connected = viewer.socket !== null;
                closeSocket(viewer.socket, 4004, "voice_left");
                viewer.socket = null;
                removeViewer(session, viewer.id, connected);
            }
        }
    }
    /** People in a running stream keep their name and picture even when their sign-in could not be renewed. */
    function inSession(userId: string): boolean {
        for (const session of sessions.values()) {
            if (session.voiceHost === userId) return true;
            for (const viewer of session.viewers.values()) if (viewer.voiceUser === userId) return true;
        }
        return false;
    }
    opts.discord?.onChange?.(() => {
        if (!opts.discord?.botReady()) grants.clear();
        reconcileVoice();
    });
    const voiceSweep = setInterval(() => {
        const now = Date.now();
        for (const [key, grant] of grants) if (grant.expires <= now) grants.delete(key);
        for (const [id, expires] of leases) if (expires <= now) leases.delete(id);
        reconcileVoice();
        for (const id of profiles.keys()) if (!leases.has(id) && !inSession(id)) profiles.delete(id);
    }, opts.voiceSweepMs);
    voiceSweep.unref();

    /** After sleep or a network change the old connection can look open for a while, so ask it for an answer. */
    function hostResponds(session: Session): Promise<boolean> {
        const ws = session.hostSocket;
        if (!ws || ws.readyState !== WebSocket.OPEN) return Promise.resolve(false);
        const answer = sockets.get(ws)?.answers ? "message" : "pong";
        return new Promise(resolve => {
            const finish = (alive: boolean) => {
                clearTimeout(timer);
                ws.off(answer, answered);
                ws.off("close", gone);
                // The host may have reconnected with its own token in the meantime.
                resolve(alive || (session.hostConnected && session.hostSocket !== ws));
            };
            const answered = () => finish(true);
            const gone = () => finish(false);
            const timer = setTimeout(gone, opts.hostProbeMs);
            ws.on(answer, answered);
            ws.on("close", gone);
            try {
                if (answer === "message") sendRaw(ws, ALIVE);
                else ws.ping();
            } catch { finish(false); }
        });
    }

    async function createSession(req: IncomingMessage, res: ServerResponse, body: Record<string, unknown>): Promise<void> {
        if (!httpLimiter.consume(`create:${hostIpOf(req)}`, 12, 0.2)) {
            respond(res, 429, { error: "rate_limited" });
            return;
        }
        if (!isValidDiscoveryKey(body.discoveryKey)) {
            respond(res, 400, { error: "invalid_discovery_key" });
            return;
        }
        const protectedStream = voiceKey.test(body.discoveryKey);
        let grant = protectedStream ? authorize(req, body.discoveryKey, "host") : undefined;
        if (protectedStream && !grant) {
            respond(res, 403, { error: "membership_required" });
            return;
        }
        const existing = sessions.get(sessionsByDiscovery.get(body.discoveryKey) ?? "");
        if (existing) {
            // Only the verified owner can replace a stream, and only when its old connection no longer answers.
            if (!grant || grant.userId !== existing.voiceHost || await hostResponds(existing)) {
                respond(res, 409, { error: "session_exists" });
                return;
            }
            // The wait can outlast the request, the permission or the owner's place in the call.
            if (res.destroyed) return;
            grant = authorize(req, body.discoveryKey, "host");
            if (!grant) {
                respond(res, 403, { error: "membership_required" });
                return;
            }
            endSession(existing, "replaced");
            if (sessionsByDiscovery.has(body.discoveryKey)) {
                respond(res, 409, { error: "session_exists" });
                return;
            }
        }
        if (sessions.size >= opts.maxSessions) {
            respond(res, 503, { error: "server_busy" });
            return;
        }
        let config: SessionConfig = { ...DEFAULT_CONFIG };
        if (body.config !== undefined) {
            const next = normalizeConfigPatch(body.config, config);
            if (!next) {
                respond(res, 400, { error: "invalid_config" });
                return;
            }
            config = next;
        }

        const id = randomBytes(12).toString("base64url");
        const hostToken = randomBytes(32).toString("base64url");
        const overlayToken = randomBytes(32).toString("base64url");
        const now = Date.now();
        const session: Session = {
            hostOnly: protectedStream || body.hostOnly === true,
            voiceHost: grant?.userId,
            voiceGuild: grant?.guildId,
            unseenSince: null,
            id,
            discoveryKey: body.discoveryKey,
            hostTokenHash: sha256(hostToken),
            overlayTokenHash: sha256(overlayToken),
            // A host that restarts a stream sends its previous code, so invited viewers keep their access.
            joinCode: normalizeJoinCode(body.joinCode) ?? createJoinCode(max => randomInt(max)),
            config,
            createdAt: now,
            hostSocket: null,
            hostConnected: false,
            hostTimer: null,
            overlaySockets: new Set(),
            viewers: new Map(),
            viewersByToken: new Map(),
            pointers: new Map(),
            pointerSweepTimer: null,
            strokes: new Map(),
            drawSweepTimer: null,
            maxAgeTimer: null,
            codeFailures: new Map(),
            ended: false,
            aspect: null
        };
        grant?.consume();
        sessions.set(id, session);
        sessionsByDiscovery.set(session.discoveryKey, id);
        armHostExpiry(session);
        session.maxAgeTimer = setTimeout(() => endSession(session, "max_age"), opts.sessionMaxAgeMs);
        session.maxAgeTimer.unref?.();
        opts.log("session created");

        respond(res, 201, {
            sessionId: id,
            hostToken,
            overlayToken,
            joinCode: session.joinCode,
            wsUrl: publicWsUrl(req),
            config: session.config,
            protocol: PROTOCOL_VERSION
        });
    }

    function joinSession(req: IncomingMessage, res: ServerResponse, body: Record<string, unknown>): void {
        if (!httpLimiter.consume(`join:${hostIpOf(req)}`, 40, 0.75)) {
            respond(res, 429, { error: "rate_limited" });
            return;
        }
        if (!isValidDiscoveryKey(body.discoveryKey)) {
            respond(res, 400, { error: "invalid_discovery_key" });
            return;
        }
        const protectedStream = voiceKey.test(body.discoveryKey);
        const grant = protectedStream ? authorize(req, body.discoveryKey, "viewer") : undefined;
        if (protectedStream && !grant) {
            respond(res, 403, { error: "membership_required" });
            return;
        }
        const sessionId = sessionsByDiscovery.get(body.discoveryKey);
        const session = sessionId ? sessions.get(sessionId) : undefined;
        if (!session || session.ended || !session.hostConnected) {
            respond(res, 404, { error: "session_not_found" });
            return;
        }
        const now = Date.now();
        const codeProvided = body.code !== undefined && body.code !== null && body.code !== "";
        let codeVerified = false;
        if (session.config.access === "code" && codeProvided) {
            const ip = hostIpOf(req);
            let failure = session.codeFailures.get(ip);
            if (failure && now - failure.windowStart > LIMITS.failedCodeWindowMs) {
                session.codeFailures.delete(ip);
                failure = undefined;
            }
            if (failure && failure.attempts >= LIMITS.failedCodeLimit) {
                respond(res, 429, {
                    error: "too_many_attempts",
                    retryAfterMs: Math.max(0, failure.windowStart + LIMITS.failedCodeWindowMs - now)
                });
                return;
            }
            const normalized = normalizeJoinCode(body.code);
            if (!normalized || normalized !== session.joinCode) {
                if (!failure) {
                    failure = { attempts: 0, windowStart: now };
                    session.codeFailures.set(ip, failure);
                }
                failure.attempts++;
                respond(res, 403, { error: "invalid_code" });
                return;
            }
            codeVerified = true;
            session.codeFailures.delete(ip);
        } else if (codeProvided) {
            // Codes are only required in invite-code mode. A valid code sent early is remembered.
            const normalized = normalizeJoinCode(body.code);
            if (normalized && normalized === session.joinCode) codeVerified = true;
        }
        // Wrong codes and lockouts only affect coded attempts in invite-code mode.
        // Code-less joins always proceed as read-only viewers.

        const connectedCount = [...session.viewers.values()].filter(viewer => viewer.socket !== null).length;
        if (connectedCount >= opts.maxViewersPerSession) {
            respond(res, 429, { error: "session_full" });
            return;
        }
        if (session.viewers.size >= opts.maxViewersPerSession) {
            // Pending records that never opened a WebSocket must not hold session slots.
            let stale: Viewer | undefined;
            for (const candidate of session.viewers.values()) {
                if (!candidate.socket && !candidate.connectedOnce) {
                    stale = candidate;
                    break;
                }
            }
            if (!stale) {
                respond(res, 429, { error: "session_full" });
                return;
            }
            removeViewer(session, stale.id, false);
        }

        const viewerId = newViewerId(session);
        const viewerToken = randomBytes(32).toString("base64url");
        const tokenHash = sha256(viewerToken);
        // Group overlapping sockets only within this session, using verified voice membership.
        const presenceId = grant
            ? [...session.viewers.values()].find(v => v.voiceUser === grant.userId)?.presenceId ?? viewerId
            : undefined;
        const viewer: Viewer = {
            voiceUser: grant?.userId,
            presenceId,
            avatarUrl: grant ? profiles.get(grant.userId)?.avatarUrl : undefined,
            id: viewerId,
            tokenHash,
            name: grant ? displayName(grant.guildId, grant.userId) : sanitizeName(body.name),
            color: pickColor(session),
            codeVerified,
            connectedOnce: false,
            socket: null,
            disconnectTimer: null,
            pointer: null,
            pingSeq: 0,
            lastDenyAt: 0,
            lastDenyReason: ""
        };
        grant?.consume();
        session.viewers.set(viewerId, viewer);
        session.viewersByToken.set(tokenHash, viewerId);
        viewer.disconnectTimer = setTimeout(() => {
            viewer.disconnectTimer = null;
            removeViewer(session, viewerId, false);
        }, opts.viewerGraceMs);
        viewer.disconnectTimer.unref?.();

        respond(res, 200, {
            sessionId: session.id,
            viewerToken,
            wsUrl: publicWsUrl(req),
            canPoint: canViewerPoint(session, viewer),
            codeRequired: session.config.access === "code" && !viewer.codeVerified,
            config: session.config
        });
    }

    const server = createServer((req, res) => {
        void handleHttp(req, res).catch(() => {
            if (!res.headersSent) respond(res, 500, { error: "internal_error" });
            else res.end();
        });
    });

    // Outlast the proxy's idle connections. Otherwise it can reuse one that is just closing and a request fails.
    server.keepAliveTimeout = 120000;
    server.headersTimeout = 125000;

    function bearerOf(req: IncomingMessage): string | null {
        const header = req.headers.authorization;
        const raw = Array.isArray(header) ? header[0] : header;
        return (typeof raw === "string" ? /^Bearer ([^\s]{20,256})$/.exec(raw.trim())?.[1] : null) ?? null;
    }

    /** Checks a sign-in over a connection to Discord that this person's app has opened, and tells the app the result. */
    async function checkThroughApp(ws: WebSocket, token: string): Promise<void> {
        let size = 0;
        const carrier = new Duplex({
            read() { },
            write(part, _encoding, done) { ws.send(part, { binary: true }, error => done(error ?? null)); }
        });
        carrier.on("error", () => { });
        ws.on("error", () => ws.terminate());
        ws.on("close", () => carrier.destroy());
        ws.on("message", (data: Buffer, binary) => {
            size += data.length;
            if (!binary || size > 262144) ws.terminate();
            else if (!carrier.destroyed) carrier.push(data);
        });
        const limit = setTimeout(() => ws.terminate(), 10000);
        limit.unref();
        let result: string;
        try {
            result = await opts.discord!.verifyThrough!(token, carrier) ? "ok" : "invalid_token";
        } catch {
            result = "discord_unavailable";
        }
        if (ws.readyState !== WebSocket.OPEN) return;
        ws.send(JSON.stringify({ t: "checked", result }));
        ws.close(1000);
    }

    // Discord OAuth access tokens arrive only in the Authorization header over HTTPS. They are
    // checked against /oauth2/@me with a short cache and are never stored, echoed or logged.
    async function handleDiscordLobby(req: IncomingMessage, res: ServerResponse): Promise<void> {
        const discord = opts.discord;
        if (!discord?.configured) {
            req.resume();
            respond(res, 200, { configured: false, botReady: false, lobby: null });
            return;
        }
        if (!httpLimiter.consume(`discord:${hostIpOf(req)}`, 40, 1.0)) {
            req.resume();
            respond(res, 429, { error: "rate_limited" });
            return;
        }
        const token = bearerOf(req);
        req.resume();
        if (!token) {
            respond(res, 401, { error: "unauthorized" });
            return;
        }
        let user: { id: string; username: string; handle?: string; avatar?: string; } | null = null;
        try {
            user = await discord.verifyUser(token);
        } catch {
            respond(res, 503, { error: "discord_unavailable", carry: discord.verifyThrough !== undefined });
            return;
        }
        if (!user) {
            respond(res, 401, { error: "invalid_token" });
            return;
        }
        if (req.headers["x-lookhere-lobby"] !== "1") {
            respond(res, 426, { error: "update_required" });
            return;
        }
        const userId = user.id;
        const now = Date.now();
        leases.set(userId, now + 30000);
        profiles.set(userId, { name: user.username, handle: user.handle, avatarUrl: avatarUrl(user) });
        let lobby = discord.botReady() ? discord.lobbyFor(userId) : null;
        // Right after the bot returns, a missing lobby can simply mean Discord has not sent that server yet.
        const botReady = discord.botReady() && (lobby !== null || discord.syncing?.() !== true);
        let hostGrant, viewerGrant;
        if (lobby) {
            // Filter only the response. Keep the gateway directory intact for authorization.
            // Include self immediately so the first poll can start automatic hosting.
            const live = (id: string) => sessions.get(sessionsByDiscovery.get(voiceDiscovery(lobby!.guildId, lobby!.channelId, id)) ?? "")?.hostConnected === true;
            const streams = lobby.streams
                .filter(s => s.userId === userId || (profiles.get(s.userId)?.handle && (signedIn(s.userId) || live(s.userId))))
                .map(s => {
                    const handle = profiles.get(s.userId)?.handle;
                    const name = displayName(lobby!.guildId, s.userId);
                    if (!handle || s.userId === userId) return handle ? { ...s, handle, name } : s;
                    return { ...s, handle, name, avatarUrl: profiles.get(s.userId)?.avatarUrl, ready: live(s.userId) };
                });
            lobby = { ...lobby, streams };
            const base = { userId: user.id, guildId: lobby.guildId, channelId: lobby.channelId, expires: now + 15000 };
            if (lobby.streams.some(s => s.userId === userId)) hostGrant = issueGrant({ ...base, role: "host" });
            viewerGrant = issueGrant({ ...base, role: "viewer" });
        }
        respond(res, 200, {
            hostGrant, viewerGrant,
            configured: true,
            botReady,
            carry: discord.needsCarrier?.(token) || undefined,
            user: { id: user.id, username: user.username, avatarUrl: avatarUrl(user) },
            lobby
        });
    }

    async function handleHttp(req: IncomingMessage, res: ServerResponse): Promise<void> {
        baseHeaders(res);
        if (req.method === "OPTIONS") {
            respond(res, 204);
            return;
        }
        const url = new URL(req.url ?? "/", "http://localhost");
        const configured = opts.discord?.configured === true;
        const botReady = opts.discord?.botReady() === true;
        if (req.method === "GET" && url.pathname === "/ready") {
            const ready = !closed && (!configured || botReady);
            respond(res, ready ? 200 : 503, { ready, version: SERVICE_VERSION, configured, botReady });
            return;
        }
        if (req.method === "GET" && url.pathname === "/health") {
            respond(res, 200, {
                status: "ok",
                service: "lookhere-relay",
                version: SERVICE_VERSION,
                configured, botReady,
                uptimeSeconds: Math.floor((Date.now() - startedAt) / 1000),
                sessions: sessions.size,
                connections: connectionCount,
                time: new Date().toISOString()
            });
            return;
        }
        if (req.method === "GET" && url.pathname === "/") {
            respond(res, 200, {
                name: "LookHere relay",
                version: SERVICE_VERSION,
                protocol: PROTOCOL_VERSION,
                health: "/health",
                websocket: WS_PATH,
                discord: opts.discord?.configured === true
            });
            return;
        }
        if (req.method === "GET" && url.pathname === "/api/discord/config") {
            const discord = opts.discord;
            respond(res, 200, {
                configured: discord?.configured === true,
                clientId: discord?.configured ? discord.clientId : null,
                botReady: discord?.botReady() === true
            });
            return;
        }
        if (req.method === "POST" && url.pathname === "/api/discord/lobby") {
            await handleDiscordLobby(req, res);
            return;
        }
        if (req.method !== "POST") {
            respond(res, 404, { error: "not_found" });
            return;
        }
        if (url.pathname !== "/api/sessions" && url.pathname !== "/api/sessions/join") {
            respond(res, 404, { error: "not_found" });
            return;
        }
        const contentType = String(req.headers["content-type"] ?? "");
        if (!contentType.toLowerCase().startsWith("application/json")) {
            respond(res, 415, { error: "json_required" });
            return;
        }
        if (!httpLimiter.consume(`http:${hostIpOf(req)}`, 80, 1.0)) {
            respond(res, 429, { error: "rate_limited" });
            return;
        }
        const parsed = await readJson(req);
        if (!parsed.ok) {
            respond(res, parsed.status, { error: parsed.error });
            return;
        }
        if (url.pathname === "/api/sessions") await createSession(req, res, parsed.value);
        else joinSession(req, res, parsed.value);
    }

    server.on("upgrade", (req, socket: Duplex, head) => {
        let url: URL;
        try {
            url = new URL(req.url ?? "/", "http://localhost");
        } catch {
            if (socket.writable) socket.write("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
            socket.destroy();
            return;
        }
        const ip = hostIpOf(req);
        const token = url.pathname === CARRIER_PATH && opts.discord?.verifyThrough ? bearerOf(req) : null;
        if (url.pathname !== WS_PATH && !token) {
            socket.write("HTTP/1.1 404 Not Found\r\nConnection: close\r\n\r\n");
            socket.destroy();
            return;
        }
        if (token) {
            if (carriers.clients.size >= 50 || !httpLimiter.consume(`carrier:${ip}`, 20, 0.2)) {
                socket.write("HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n");
                socket.destroy();
                return;
            }
            carriers.handleUpgrade(req, socket, head, ws => void checkThroughApp(ws, token));
            return;
        }
        if ((openByIp.get(ip) ?? 0) >= opts.maxConnectionsPerIp) {
            socket.write("HTTP/1.1 429 Too Many Requests\r\nConnection: close\r\n\r\n");
            socket.destroy();
            return;
        }
        try {
            wss.handleUpgrade(req, socket, head, ws => wss.emit("connection", ws, req));
        } catch {
            if (socket.writable) socket.write("HTTP/1.1 400 Bad Request\r\nConnection: close\r\n\r\n");
            socket.destroy();
        }
    });

    const maintenance = setInterval(() => {
        const now = Date.now();
        httpLimiter.prune(now);
        for (const [ws, state] of sockets) {
            if (!state.alive) {
                ws.terminate();
                continue;
            }
            state.alive = false;
            try {
                if (state.answers) sendRaw(ws, ALIVE);
                else ws.ping();
            } catch {
                ws.terminate();
            }
        }
        for (const session of [...sessions.values()]) {
            if (session.ended) continue;
            for (const [ip, failure] of session.codeFailures) {
                if (now - failure.windowStart > LIMITS.failedCodeWindowMs) session.codeFailures.delete(ip);
            }
            if (now - session.createdAt > opts.sessionMaxAgeMs) endSession(session, "max_age");
            else if (!session.hostConnected && !session.hostTimer) endSession(session, "host_timeout");
        }
    }, Math.max(50, opts.heartbeatMs));
    maintenance.unref?.();

    server.on("clientError", (_err, socket) => {
        if (socket.writable) socket.end("HTTP/1.1 400 Bad Request\r\n\r\n");
    });

    return {
        server,
        wss,
        listen(port: number, host = "127.0.0.1"): Promise<number> {
            return new Promise((resolve, reject) => {
                const onError = (err: Error) => reject(err);
                server.once("error", onError);
                server.listen(port, host, () => {
                    server.off("error", onError);
                    const address = server.address();
                    resolve(typeof address === "object" && address ? address.port : port);
                });
            });
        },
        close(): Promise<void> {
            if (closed) return Promise.resolve();
            closed = true;
            clearInterval(maintenance);
            clearInterval(voiceSweep);
            grants.clear();
            leases.clear();
            profiles.clear();
            try { void opts.discord?.close(); } catch { /* ignore */ }
            for (const session of [...sessions.values()]) endSession(session, "server_shutdown");
            for (const ws of [...sockets.keys(), ...carriers.clients]) ws.terminate();
            sockets.clear();
            openByIp.clear();
            httpLimiter.clear();
            return new Promise(resolve => {
                wss.close(() => {
                    if (!server.listening) {
                        resolve();
                        return;
                    }
                    server.close(() => resolve());
                    // Requests get a moment to finish. A connection that stays open would otherwise hold up the
                    // shutdown for minutes, while its app keeps asking a relay that is gone.
                    setTimeout(() => server.closeAllConnections(), 1000).unref();
                });
            });
        },
        sessionCount: () => sessions.size,
        connectionCount: () => connectionCount,
        drawingPointCount: () => {
            let total = 0;
            for (const session of sessions.values()) total += totalDrawingPoints(session);
            return total;
        }
    };
}
