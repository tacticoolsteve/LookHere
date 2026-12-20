import { ApplicationStreamingStore, ChannelRTCStore, SelectedChannelStore, UserStore } from "@webpack/common";

export interface StreamRef {
    guildId: string | null;
    channelId: string;
    ownerId: string;
}

export interface StreamIdentity extends StreamRef {
    /** Local routing key; never sent to the relay. */
    key: string;
    /** Opaque SHA-256 based lookup key sent to the relay instead of Discord IDs. */
    discoveryKey: string;
}

export interface StreamTargetInfo {
    pid: number | null;
    sourceName: string | null;
    sourceId?: string;
}

export function toBase64Url(bytes: Uint8Array): string {
    let binary = "";
    for (const byte of bytes) binary += String.fromCharCode(byte);
    return btoa(binary).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/g, "");
}

/** Hashes stream IDs before they leave the client. Both streamer and viewers derive the same key. */
export async function discoveryKeyFor(guildId: string | null, channelId: string, ownerId: string): Promise<string> {
    const input = `lookhere:v1:${guildId ?? "dm"}:${channelId}:${ownerId}`;
    const subtle = globalThis.crypto?.subtle;
    if (!subtle) throw new Error("Web Crypto is not available in this client.");
    const digest = await subtle.digest("SHA-256", new TextEncoder().encode(input));
    return toBase64Url(new Uint8Array(digest).slice(0, 16));
}

export function streamKeyFor(ref: StreamRef): string {
    return `${ref.guildId ?? "dm"}:${ref.channelId}:${ref.ownerId}`;
}

export async function toStreamIdentity(ref: StreamRef): Promise<StreamIdentity> {
    return {
        ...ref,
        key: streamKeyFor(ref),
        discoveryKey: await discoveryKeyFor(ref.guildId, ref.channelId, ref.ownerId)
    };
}

export function getSelfStreamRef(): StreamRef | null {
    try {
        const stream = ApplicationStreamingStore?.getCurrentUserActiveStream?.();
        if (!stream?.channelId || !stream.ownerId) return null;
        return {
            guildId: stream.guildId ?? null,
            channelId: String(stream.channelId),
            ownerId: String(stream.ownerId)
        };
    } catch {
        return null;
    }
}

export function getViewerStreamRef(): StreamRef | null {
    try {
        const selfId = UserStore.getCurrentUser()?.id;
        if (!selfId) return null;

        const channelIds = new Set<string>();
        const voiceChannelId = SelectedChannelStore.getVoiceChannelId?.();
        if (voiceChannelId) channelIds.add(String(voiceChannelId));
        const selectedChannelId = SelectedChannelStore.getChannelId?.();
        if (selectedChannelId) channelIds.add(String(selectedChannelId));

        for (const channelId of channelIds) {
            const all = ApplicationStreamingStore.getAllActiveStreamsForChannel?.(channelId);
            if (!all?.length) continue;
            const candidates = all.filter(stream => stream.ownerId && String(stream.ownerId) !== String(selfId));
            if (candidates.length === 0) continue;

            let selectedOwner: string | null = null;
            try {
                const selected = ChannelRTCStore.getSelectedParticipant?.(channelId) as any;
                const owner = selected?.stream?.ownerId ?? selected?.user?.id;
                if (owner) selectedOwner = String(owner);
            } catch { /* optional store */ }

            const watched = candidates.filter(s => {
                try {
                    const ids = ApplicationStreamingStore.getViewerIds?.(s);
                    return !Array.isArray(ids) || ids.includes(selfId);
                } catch { return true; }
            });
            const picked = candidates.find(s => String(s.ownerId) === selectedOwner) ?? watched[0];
            if (!picked) continue;
            return {
                guildId: picked.guildId ?? null,
                channelId: String(picked.channelId ?? channelId),
                ownerId: String(picked.ownerId)
            };
        }
    } catch {
        return null;
    }
    return null;
}

/** Best-effort info about the window/screen the local user is sharing, used by the Windows overlay. */
export function getSelfStreamTarget(): StreamTargetInfo {
    try {
        const meta = ApplicationStreamingStore.getStreamerActiveStreamMetadata?.();
        const pid = typeof meta?.pid === "number" && Number.isInteger(meta.pid) && meta.pid > 0 ? meta.pid : null;
        const sourceName = typeof meta?.sourceName === "string" ? meta.sourceName.slice(0, 200) : null;
        const sourceId = [meta?.sourceId, meta?.id].find(id => typeof id === "string" && /^(screen|window):\d+:\d+$/.test(id));
        return { pid, sourceName, sourceId: sourceId ?? undefined };
    } catch {
        return { pid: null, sourceName: null };
    }
}
