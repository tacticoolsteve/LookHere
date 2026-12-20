import relay from "./production.json";

export const LOOKHERE_VERSION = "0.3.0";
export const PROTOCOL_VERSION = 1;
export const DEFAULT_RELAY_URL = relay.origin;
export const SOCKET_URL = relay.origin.replace(/^http/, "ws") + relay.route;
export const INTERPOLATION_DELAY_MS = 50;

export type AccessMode = "open" | "code" | "locked";

export interface SessionConfig {
    enabled: boolean;
    access: AccessMode;
    maxPointers: number;
    cursorTimeoutMs: number;
}

export interface ViewerInfo {
    id: string;
    name: string;
    color: string;
}

export interface PointerInfo {
    id: string;
    x: number;
    y: number;
}

export interface ReadyBase {
    t: "ready";
    v: number;
    role: "host" | "viewer" | "overlay";
    sessionId: string;
    config: SessionConfig;
}

export interface ReadyHost extends ReadyBase {
    role: "host";
    joinCode: string;
    viewers: ViewerInfo[];
    pointers: PointerInfo[];
    pointingCount: number;
    hostConnected: boolean;
}

export interface ReadyViewer extends ReadyBase {
    role: "viewer";
    canPoint: boolean;
    codeRequired: boolean;
    self: ViewerInfo;
    viewers: ViewerInfo[];
    pointers: PointerInfo[];
}

export interface ReadyOverlay extends ReadyBase {
    role: "overlay";
    viewers: ViewerInfo[];
    pointers: PointerInfo[];
}

export interface StateMessage extends SessionConfig {
    t: "state";
    hostConnected: boolean;
    canPoint: boolean;
    codeRequired: boolean;
}

export interface CreateSessionResponse {
    sessionId: string;
    hostToken: string;
    overlayToken: string;
    joinCode: string;
    wsUrl: string;
    config: SessionConfig;
    protocol: number;
}

export interface JoinSessionResponse {
    sessionId: string;
    viewerToken: string;
    wsUrl: string;
    canPoint: boolean;
    codeRequired: boolean;
    config: SessionConfig;
}

export const ACCESS_LABELS: Record<AccessMode, string> = {
    open: "Everyone watching",
    code: "Invite code only",
    locked: "Locked (view only)"
};

export function isAccessMode(value: unknown): value is AccessMode {
    return value === "open" || value === "code" || value === "locked";
}

/** Returns a clean http(s) base URL without a trailing slash. Throws on unsupported input. */
export function normalizeRelayUrl(input: string): string {
    const raw = input.trim();
    let url: URL;
    try {
        url = new URL(raw);
    } catch {
        throw new Error("Relay URL is not a valid URL.");
    }
    if (url.protocol !== "http:" && url.protocol !== "https:") {
        throw new Error("Relay URL must start with http:// or https://.");
    }
    if (!url.hostname || url.username || url.password) {
        throw new Error("Relay URL must not contain credentials.");
    }
    url.search = "";
    url.hash = "";
    return url.toString().replace(/\/+$/, "");
}

export function validateWebSocketUrl(raw: string): string {
    let url: URL;
    try {
        url = new URL(raw);
    } catch {
        throw new Error("Relay returned an invalid WebSocket URL.");
    }
    if (url.protocol !== "ws:" && url.protocol !== "wss:") {
        throw new Error("Relay returned a non-WebSocket URL.");
    }
    if (url.username || url.password) throw new Error("Relay WebSocket URL must not contain credentials.");
    if (url.href !== SOCKET_URL) throw new Error("Unexpected relay destination.");
    return url.toString();
}

export function roundCoordinate(value: number): number {
    return Math.round(Math.max(0, Math.min(1, value)) * 10000) / 10000;
}

// Must match the relay palette (32 colors for up to 32 viewers per session).
export const POINTER_PALETTE = [
    "#5865F2",
    "#EB459E",
    "#57F287",
    "#FEE75C",
    "#00A8FC",
    "#ED4245",
    "#F47FFF",
    "#FAA61A",
    "#3BA55D",
    "#9B84FF",
    "#FF7A59",
    "#1ABC9C",
    "#FFC857",
    "#7CF5A0",
    "#FF9BB3",
    "#8AD8FF",
    "#C4A7FF",
    "#F2F2F2",
    "#B8E986",
    "#FF6B6B",
    "#4DD0E1",
    "#D4A373",
    "#A3D9A5",
    "#FFB4A2",
    "#9D4EDD",
    "#00B8A9",
    "#FFD166",
    "#EF476F",
    "#118AB2",
    "#06D6A0",
    "#E0AAFF",
    "#F4A261"
] as const;

export function paletteColorFor(id: string): string {
    let hash = 0;
    for (let i = 0; i < id.length; i++) hash = (hash * 31 + id.charCodeAt(i)) >>> 0;
    return POINTER_PALETTE[hash % POINTER_PALETTE.length]!;
}
