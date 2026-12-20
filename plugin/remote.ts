import { pushPointerSample, type PointerSample } from "./interpolation";
import { paletteColorFor, type ViewerInfo } from "./protocol";

export interface RemotePointer {
    id: string;
    name: string;
    color: string;
    samples: PointerSample[];
    lastSeenAt: number;
}

export interface PendingPing {
    key: string;
    id: string;
    x: number;
    y: number;
    at: number;
    color: string;
    name: string;
}

const PING_LIFETIME_MS = 1500;
const MAX_PINGS = 48;

class RemoteStore {
    viewers = new Map<string, ViewerInfo>();
    pointers = new Map<string, RemotePointer>();
    pings: PendingPing[] = [];
    cursorTimeoutMs = 2500;

    private pingSequence = 0;
    private readonly listeners = new Set<() => void>();

    subscribe(listener: () => void): () => void {
        this.listeners.add(listener);
        return () => this.listeners.delete(listener);
    }

    private notify(): void {
        for (const listener of this.listeners) {
            try {
                listener();
            } catch {
                // A broken consumer must not stop pointer updates.
            }
        }
    }

    private metaFor(id: string): ViewerInfo {
        return this.viewers.get(id) ?? { id, name: "Viewer", color: paletteColorFor(id) };
    }

    setViewers(viewers: Iterable<ViewerInfo>): void {
        this.viewers.clear();
        for (const viewer of viewers) this.viewers.set(viewer.id, viewer);
    }

    upsertViewer(viewer: ViewerInfo): void {
        this.viewers.set(viewer.id, viewer);
        for (const pointer of this.pointers.values()) {
            if (pointer.id === viewer.id) {
                pointer.name = viewer.name;
                pointer.color = viewer.color;
            }
        }
        this.notify();
    }

    removeViewer(id: string): void {
        this.viewers.delete(id);
        let changed = this.pointers.delete(id);
        const before = this.pings.length;
        this.pings = this.pings.filter(ping => ping.id !== id);
        if (before !== this.pings.length) changed = true;
        if (changed) this.notify();
    }

    replacePointers(pointers: ReadonlyArray<{ id: string; x: number; y: number; }>, now: number): void {
        this.pointers.clear();
        for (const pointer of pointers) {
            if (typeof pointer?.id !== "string") continue;
            if (!Number.isFinite(pointer.x) || !Number.isFinite(pointer.y)) continue;
            const meta = this.metaFor(pointer.id);
            const samples: PointerSample[] = [];
            pushPointerSample(samples, pointer.x, pointer.y, now);
            this.pointers.set(pointer.id, {
                id: pointer.id,
                name: meta.name,
                color: meta.color,
                samples,
                lastSeenAt: now
            });
        }
        this.notify();
    }

    updatePointer(id: string, x: number, y: number, now: number): void {
        if (!Number.isFinite(x) || !Number.isFinite(y)) return;
        const meta = this.metaFor(id);
        let pointer = this.pointers.get(id);
        if (!pointer) {
            pointer = { id, name: meta.name, color: meta.color, samples: [], lastSeenAt: now };
            this.pointers.set(id, pointer);
        } else {
            pointer.name = meta.name;
            pointer.color = meta.color;
        }
        pointer.lastSeenAt = now;
        pushPointerSample(pointer.samples, x, y, now);
        this.notify();
    }

    hidePointer(id: string): void {
        if (!this.pointers.delete(id)) return;
        this.notify();
    }

    clearPointers(): void {
        const had = this.pointers.size > 0;
        this.pointers.clear();
        if (had) this.notify();
    }

    addPing(id: string, x: number, y: number, _sequence: number, now: number): void {
        if (!Number.isFinite(x) || !Number.isFinite(y)) return;
        this.prunePings(now);
        const meta = this.metaFor(id);
        this.pings.push({
            key: `${id}:${this.pingSequence++}`,
            id,
            x,
            y,
            at: now,
            color: meta.color,
            name: meta.name
        });
        if (this.pings.length > MAX_PINGS) this.pings.shift();
        this.notify();
    }

    private prunePings(now: number): void {
        const cutoff = now - PING_LIFETIME_MS;
        while (this.pings.length > 0 && this.pings[0]!.at < cutoff) this.pings.shift();
    }

    /** Removes pointers that stopped updating and old pings. Returns true when something changed. */
    prune(now: number): boolean {
        let changed = false;
        const ttl = this.cursorTimeoutMs + 600;
        for (const [id, pointer] of this.pointers) {
            if (now - pointer.lastSeenAt > ttl) {
                this.pointers.delete(id);
                changed = true;
            }
        }
        const before = this.pings.length;
        this.prunePings(now);
        if (this.pings.length !== before) changed = true;
        return changed;
    }

    setCursorTimeout(ms: number): void {
        if (Number.isFinite(ms)) this.cursorTimeoutMs = Math.max(1000, Math.min(10000, ms));
    }

    reset(): void {
        const had = this.pointers.size > 0 || this.pings.length > 0 || this.viewers.size > 0;
        this.viewers.clear();
        this.pointers.clear();
        this.pings.length = 0;
        if (had) this.notify();
    }
}

export const hostStore = new RemoteStore();
export const remoteStore = new RemoteStore();
