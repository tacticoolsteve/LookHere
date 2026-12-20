import { validateWebSocketUrl } from "./protocol";

export interface RoomCloseInfo {
    code: number;
    reason: string;
    wasClean: boolean;
}

export interface RoomSocketHandlers {
    onMessage(message: any): void;
    onClose(info: RoomCloseInfo): void;
}

export interface RoomSocket {
    send(message: Record<string, unknown>): boolean;
    close(): void;
    readonly authed: boolean;
    readonly open: boolean;
}

const AUTH_TIMEOUT_MS = 7000;

/** One authenticated WebSocket connection. Reconnect policy belongs to the caller. */
export function connectRoom(wsUrl: string, auth: Record<string, unknown>, handlers: RoomSocketHandlers): RoomSocket {
    let ws: WebSocket | null = null;
    let authed = false;
    let closed = false;
    let manualClose = false;
    let authTimer: ReturnType<typeof setTimeout> | null = null;

    const clearAuthTimer = () => {
        if (authTimer !== null) {
            clearTimeout(authTimer);
            authTimer = null;
        }
    };

    try {
        const validUrl = validateWebSocketUrl(wsUrl);
        ws = new WebSocket(validUrl);
    } catch (error) {
        queueMicrotask(() => handlers.onClose({
            code: 4000,
            reason: error instanceof Error ? error.message : "Invalid WebSocket URL",
            wasClean: false
        }));
        return {
            send: () => false,
            close: () => { closed = true; manualClose = true; },
            get authed() { return false; },
            get open() { return false; }
        };
    }

    const socket = ws;
    socket.onopen = () => {
        if (closed) return;
        try {
            socket.send(JSON.stringify({ t: "auth", ...auth }));
        } catch {
            socket.close();
            return;
        }
        authTimer = setTimeout(() => {
            authTimer = null;
            if (!authed) socket.close(4007, "auth_timeout");
        }, AUTH_TIMEOUT_MS);
    };
    socket.onmessage = event => {
        if (closed) return;
        if (typeof event.data !== "string" || event.data.length > 65536) return;
        let message: any;
        try {
            message = JSON.parse(String(event.data));
        } catch {
            return;
        }
        if (!message || typeof message !== "object") return;
        if (message.t === "ready") {
            if (message.sessionId !== auth.sessionId || message.role !== auth.role || message.v !== 1) {
                socket.close(4001, "invalid_ready");
                return;
            }
            authed = true;
            clearAuthTimer();
        }
        try {
            if (authed) handlers.onMessage(message);
        } catch {
            // Message handlers must never break the socket loop.
        }
    };
    socket.onerror = () => {
        // onclose always follows and drives reconnect logic.
    };
    socket.onclose = event => {
        clearAuthTimer();
        const wasManual = manualClose;
        closed = true;
        ws = null;
        if (wasManual) return;
        handlers.onClose({ code: event.code, reason: event.reason || "", wasClean: event.wasClean });
    };

    return {
        send(message: Record<string, unknown>): boolean {
            if (!authed || (message.t === "p" && socket.bufferedAmount > 8192)) return false;
            if (!socket || closed || socket.readyState !== WebSocket.OPEN) return false;
            try {
                socket.send(JSON.stringify(message));
                return true;
            } catch {
                return false;
            }
        },
        close(): void {
            if (closed) return;
            manualClose = true;
            closed = true;
            clearAuthTimer();
            try {
                socket.close(1000, "client_close");
            } catch {
                // Ignore close errors during teardown.
            }
            ws = null;
        },
        get authed() { return authed; },
        get open() { return !closed && socket.readyState === WebSocket.OPEN; }
    };
}

/** Exponential backoff with a small deterministic cap; jitter avoids reconnect storms. */
export function retryDelay(attempt: number, baseMs = 500, maxMs = 8000): number {
    const exp = Math.min(maxMs, baseMs * 2 ** Math.min(attempt, 10));
    return Math.round(exp * (0.85 + Math.random() * 0.3));
}
