export const PROTOCOL_VERSION = 1;
export const SERVICE_VERSION = "0.6.10";

export const ACCESS_MODES = ["open", "code", "locked"] as const;
export type AccessMode = typeof ACCESS_MODES[number];

export interface SessionConfig {
    enabled: boolean;
    access: AccessMode;
    maxPointers: number;
    cursorTimeoutMs: number;
}

export const DEFAULT_CONFIG: SessionConfig = {
    enabled: true,
    access: "open",
    maxPointers: 8,
    cursorTimeoutMs: 2500
};

export const LIMITS = {
    discoveryKeyMin: 16,
    discoveryKeyMax: 64,
    nameMax: 32,
    maxViewersPerSession: 32,
    maxSessions: 500,
    maxConnectionsPerIp: 24,
    maxPointersCap: 16,
    drawFadeMs: 3000,
    maxDrawingViewers: 8,
    maxStrokesPerViewer: 16,
    maxDrawStrokes: 128,
    maxDrawPointsPerStroke: 160,
    maxDrawPoints: 2048,
    maxDrawId: 2147483647,
    minCursorTimeoutMs: 1000,
    maxCursorTimeoutMs: 10000,
    bodyBytes: 4096,
    wsPayloadBytes: 2048,
    aspectMin: 0.05,
    aspectMax: 20,
    authTimeoutMs: 5000,
    hostGraceMs: 20000,
    viewerGraceMs: 15000,
    /** How long streams keep running while the Discord bot reconnects and voice membership cannot be checked. */
    botGraceMs: 60000,
    /** How long a silent host connection gets to answer before its owner may start a new session. */
    hostProbeMs: 3000,
    sessionMaxAgeMs: 12 * 60 * 60 * 1000,
    failedCodeLimit: 10,
    failedCodeWindowMs: 5 * 60 * 1000
} as const;

// 32 distinct colors so every viewer in a full session (32 viewers) gets a unique color.
export const PALETTE = [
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

const DISCOVERY_KEY_RE = /^[A-Za-z0-9_-]{16,64}$/;
const JOIN_CODE_ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";

export function isValidDiscoveryKey(value: unknown): value is string {
    return typeof value === "string" && DISCOVERY_KEY_RE.test(value);
}

export function sanitizeName(value: unknown): string {
    if (typeof value !== "string") return "Viewer";
    // Remove control characters, collapse whitespace, and cap the length.
    const cleaned = value.replace(/[\u0000-\u001f\u007f]/g, " ").replace(/\s+/g, " ").trim().slice(0, LIMITS.nameMax);
    return cleaned || "Viewer";
}

export function normalizeJoinCode(value: unknown): string | null {
    if (typeof value !== "string") return null;
    const compact = value.toUpperCase().replace(/[^A-Z0-9]/g, "");
    if (compact.length !== 8) return null;
    for (const ch of compact) {
        if (!JOIN_CODE_ALPHABET.includes(ch)) return null;
    }
    return `${compact.slice(0, 4)}-${compact.slice(4)}`;
}

export function createJoinCode(randomIndex: (max: number) => number): string {
    let compact = "";
    for (let i = 0; i < 8; i++) {
        compact += JOIN_CODE_ALPHABET[randomIndex(JOIN_CODE_ALPHABET.length)];
    }
    return `${compact.slice(0, 4)}-${compact.slice(4)}`;
}

export function isAccessMode(value: unknown): value is AccessMode {
    return value === "open" || value === "code" || value === "locked";
}

export function normalizeConfigPatch(input: unknown, base: SessionConfig): SessionConfig | null {
    if (input === null || typeof input !== "object" || Array.isArray(input)) return null;
    const raw = input as Record<string, unknown>;
    const next: SessionConfig = { ...base };

    if ("enabled" in raw) {
        if (typeof raw.enabled !== "boolean") return null;
        next.enabled = raw.enabled;
    }
    if ("access" in raw) {
        if (!isAccessMode(raw.access)) return null;
        next.access = raw.access;
    }
    if ("maxPointers" in raw) {
        if (typeof raw.maxPointers !== "number" || !Number.isFinite(raw.maxPointers)) return null;
        next.maxPointers = Math.max(1, Math.min(LIMITS.maxPointersCap, Math.floor(raw.maxPointers)));
    }
    if ("cursorTimeoutMs" in raw) {
        if (typeof raw.cursorTimeoutMs !== "number" || !Number.isFinite(raw.cursorTimeoutMs)) return null;
        next.cursorTimeoutMs = Math.max(
            LIMITS.minCursorTimeoutMs,
            Math.min(LIMITS.maxCursorTimeoutMs, Math.floor(raw.cursorTimeoutMs))
        );
    }
    return next;
}

export function clamp01(value: number): number {
    return value < 0 ? 0 : value > 1 ? 1 : value;
}

/** Coordinates use 4 decimals (~0.1 px on a 1080p source) to keep frames small. */
export function isNormalizedCoordinate(value: unknown): value is number {
    return typeof value === "number" && Number.isFinite(value) && value >= 0 && value <= 1;
}

export type CloseCode =
    | 4001 // bad auth or replaced
    | 4002 // rate limited
    | 4004 // session ended or not found
    | 4008; // auth timeout

export const WS_PATH = "/ws";
/** Here an app provides a connection to Discord for the check of its own sign-in. */
export const CARRIER_PATH = "/discord";
