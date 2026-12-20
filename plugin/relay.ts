import { Logger } from "@utils/Logger";
import type { PluginNative } from "@utils/types";

import { DEFAULT_RELAY_URL, SOCKET_URL } from "./protocol";

const logger = new Logger("LookHere");

export const LookHereNative: PluginNative<typeof import("./native")> | null =
    IS_DISCORD_DESKTOP
        ? ((VencordNative.pluginHelpers as Record<string, unknown>).LookHere as PluginNative<typeof import("./native")> | undefined) ?? null
        : null;

export class RelayHttpError extends Error {
    constructor(public readonly status: number, public readonly code: string, message?: string) {
        super(message ?? code);
        this.name = "RelayHttpError";
    }
}

const preparedRelays = new Set<string>();

export function resetRelayPreparationCache(): void {
    preparedRelays.clear();
}

/** Adds the relay origin to Vencord's desktop CSP so fetch and WebSocket are allowed. */
export async function ensureRelayPrepared(): Promise<string> {
    const base = DEFAULT_RELAY_URL;
    if (preparedRelays.has(base)) return base;

    if (LookHereNative?.prepareRelay) {
        try {
            await LookHereNative.prepareRelay(base);
        } catch (error) {
            logger.error("Failed to prepare relay CSP", error);
        }
    }
    preparedRelays.add(base);
    return base;
}

interface RequestOptions {
    timeoutMs?: number;
    signal?: AbortSignal;
}

export async function relayRequest<T>(path: string, body: Record<string, unknown>, options: RequestOptions = {}): Promise<T> {
    const base = await ensureRelayPrepared();
    const controller = new AbortController();
    const timeout = setTimeout(() => controller.abort(), options.timeoutMs ?? 65000);
    const onAbort = () => controller.abort();
    options.signal?.addEventListener("abort", onAbort, { once: true });

    try {
        let response: Response;
        try {
            response = await fetch(base + path, {
                method: "POST", redirect: "error", credentials: "omit", referrerPolicy: "no-referrer",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify(body),
                signal: controller.signal
            });
        } catch (error) {
            if (controller.signal.aborted) throw new RelayHttpError(0, "timeout", "Relay request timed out.");
            throw new RelayHttpError(0, "network", error instanceof Error ? error.message : "Network error.");
        }

        let payload: any = null;
        try {
            payload = await response.json();
        } catch {
            payload = null;
        }
        if (!response.ok) {
            const code = typeof payload?.error === "string" ? payload.error : `http_${response.status}`;
            throw new RelayHttpError(response.status, code, code);
        }
        if (!payload || typeof payload.sessionId !== "string" || !payload.config)
            throw new RelayHttpError(502, "invalid_response");
        // Never send session tokens to a server-selected origin, even on stale-session cleanup.
        payload.wsUrl = SOCKET_URL;
        return payload as T;
    } finally {
        clearTimeout(timeout);
        options.signal?.removeEventListener("abort", onAbort);
    }
}
