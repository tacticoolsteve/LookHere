import { contrastTextColor, fitVideoContent, normalizePoint, pointerPixelPosition, type RectLike } from "./geometry";
import { samplePointer } from "./interpolation";
import { INTERPOLATION_DELAY_MS } from "./protocol";
import { remoteStore, type RemotePointer } from "./remote";
import type { ViewerSnapshot } from "./viewer";

interface Layer {
    root: HTMLDivElement;
    video: HTMLVideoElement;
    parent: HTMLElement;
    originalPosition: string;
    changedPosition: boolean;
    hostToken: string;
    localContent: RectLike;
    pointerEls: Map<string, HTMLDivElement>;
    renderedPings: Map<string, HTMLDivElement>;
    gate: HTMLFormElement;
    gateInput: HTMLInputElement;
    gateButton: HTMLButtonElement;
    gateError: HTMLDivElement;
    toast: HTMLDivElement;
    toastTimer: number | null;
    selfEl: HTMLDivElement;
    selfColor: string;
    resizeObserver: ResizeObserver;
    videoListeners: Array<[string, EventListener]>;
    visible: boolean;
}

export interface OverlayActions {
    submitInviteCode(code: string): void | Promise<void>;
}

const SVG_NS = "http://www.w3.org/2000/svg";
const CURSOR_PATH = "M5.2 2.4 L19.1 12.7 L12.5 13.9 L15.8 20.4 L13.1 21.7 L9.9 15.2 L5.2 19.2 Z";

export class DomOverlayEngine {
    private activeOwnerId: string | null = null;
    private layer: Layer | null = null;
    private actions: OverlayActions | null = null;
    private viewerUi: ViewerSnapshot | null = null;
    private lastNoticeSeq = -1;
    private lastErrorShown: string | null = null;
    private started = false;
    private rafId: number | null = null;
    private geometryRafId: number | null = null;
    private refreshTimer: ReturnType<typeof setTimeout> | null = null;
    private hostTokenSeq = 0;
    private unsubscribeStore: (() => void) | null = null;
    private observer: MutationObserver | null = null;

    private readonly onViewportChange = () => this.scheduleGeometry();
    private readonly onScroll = () => this.scheduleGeometry();
    private readonly onMutations = (mutations: MutationRecord[]) => {
        if (!this.activeOwnerId) return;
        const layer = this.layer;
        if (!layer) {
            this.scheduleRefreshTarget(100);
            return;
        }
        for (const mutation of mutations) {
            if (mutation.type !== "childList") continue;
            for (const node of mutation.removedNodes) {
                if (node === layer.video || node === layer.root) {
                    this.scheduleRefreshTarget(60);
                    return;
                }
                if (node instanceof Element && (node.contains(layer.video) || node.contains(layer.root))) {
                    this.scheduleRefreshTarget(60);
                    return;
                }
            }
            // A new video can appear when the stream opens in focus view or a popout. Re-check
            // which video is the largest one for this stream so the pointer layer follows it.
            for (const node of mutation.addedNodes) {
                if (node === layer.root || node === layer.selfEl) continue;
                if (node instanceof Element && (node.tagName === "VIDEO" || node.querySelector("video"))) {
                    this.scheduleRefreshTarget(120);
                    return;
                }
            }
        }
    };

    start(): void {
        if (this.started) return;
        this.started = true;
        this.unsubscribeStore = remoteStore.subscribe(() => this.wake());
        this.observer = new MutationObserver(this.onMutations);
        this.observer.observe(document.body, { childList: true, subtree: true });
        window.addEventListener("resize", this.onViewportChange, { passive: true });
        document.addEventListener("fullscreenchange", this.onViewportChange);
        document.addEventListener("scroll", this.onScroll, { capture: true, passive: true });
    }

    stop(): void {
        if (!this.started) return;
        this.started = false;
        this.unsubscribeStore?.();
        this.unsubscribeStore = null;
        this.observer?.disconnect();
        this.observer = null;
        window.removeEventListener("resize", this.onViewportChange);
        document.removeEventListener("fullscreenchange", this.onViewportChange);
        document.removeEventListener("scroll", this.onScroll, true);
        this.activeOwnerId = null;
        this.viewerUi = null;
        this.disposeLayer();
        if (this.rafId !== null) cancelAnimationFrame(this.rafId);
        if (this.geometryRafId !== null) cancelAnimationFrame(this.geometryRafId);
        if (this.refreshTimer !== null) clearTimeout(this.refreshTimer);
        this.rafId = null;
        this.geometryRafId = null;
        this.refreshTimer = null;
    }

    setActions(actions: OverlayActions): void {
        this.actions = actions;
    }

    /** Sets which stream owner's video tile should receive the pointer layer. Null hides the layer. */
    setContext(ownerId: string | null): void {
        if (this.activeOwnerId === ownerId) return;
        this.activeOwnerId = ownerId;
        this.disposeLayer();
        if (this.refreshTimer !== null) {
            clearTimeout(this.refreshTimer);
            this.refreshTimer = null;
        }
        if (!ownerId) {
            this.lastNoticeSeq = -1;
            this.lastErrorShown = null;
            return;
        }
        this.applyUiState();
        this.refreshTarget();
    }

    updateViewerUi(snapshot: ViewerSnapshot | null): void {
        this.viewerUi = snapshot;
        if (!snapshot) {
            this.syncGate();
            return;
        }
        if (snapshot.noticeSeq !== this.lastNoticeSeq) {
            this.lastNoticeSeq = snapshot.noticeSeq;
            if (snapshot.notice) this.showToast(snapshot.notice, 2200);
        }
        if (snapshot.error) {
            if (snapshot.error !== this.lastErrorShown) {
                this.lastErrorShown = snapshot.error;
                this.showToast(snapshot.error, 3400);
            }
        } else {
            this.lastErrorShown = null;
        }
        this.syncGate();
    }

    /**
     * Shows or hides the local-only ring around the viewer's own cursor while they hold the
     * point hotkey. Other viewers and the streamer never receive this indicator.
     */
    setSelfPointer(clientX: number, clientY: number, visible: boolean): void {
        const layer = this.layer;
        if (!layer) return;
        if (!visible || !layer.visible) {
            layer.selfEl.hidden = true;
            return;
        }
        const rect = layer.video.getBoundingClientRect();
        if (!(rect.width > 2) || !(rect.height > 2)) {
            layer.selfEl.hidden = true;
            return;
        }
        const content: RectLike = {
            left: rect.left + layer.localContent.left,
            top: rect.top + layer.localContent.top,
            width: layer.localContent.width,
            height: layer.localContent.height
        };
        const inside = content.width > 0 && content.height > 0
            && clientX >= content.left && clientX <= content.left + content.width
            && clientY >= content.top && clientY <= content.top + content.height;
        if (!inside) {
            layer.selfEl.hidden = true;
            return;
        }
        const color = this.viewerUi?.self?.color;
        if (color && layer.selfColor !== color) {
            layer.selfColor = color;
            layer.selfEl.style.setProperty("--lh-self-color", color);
        }
        layer.selfEl.style.transform = `translate3d(${(clientX - rect.left).toFixed(2)}px, ${(clientY - rect.top).toFixed(2)}px, 0)`;
        layer.selfEl.hidden = false;
    }

    /** Local toast for viewer-side feedback (for example, why pointing is not active). */
    showLocalToast(text: string, durationMs = 2400): void {
        this.showToast(text, durationMs);
    }

    /** Client-space rectangle of the stream's actual picture, excluding letterbox bars. */
    getContentClientRect(): RectLike | null {
        const layer = this.layer;
        if (!layer || !layer.visible || !layer.video.isConnected || !layer.root.isConnected) return null;
        const rect = layer.video.getBoundingClientRect();
        if (!(rect.width > 2) || !(rect.height > 2)) return null;
        return {
            left: rect.left + layer.localContent.left,
            top: rect.top + layer.localContent.top,
            width: layer.localContent.width,
            height: layer.localContent.height
        };
    }

    normalizeClientPoint(clientX: number, clientY: number): { x: number; y: number; } | null {
        const content = this.getContentClientRect();
        if (!content) return null;
        return normalizePoint(clientX, clientY, content);
    }

    private applyUiState(): void {
        this.syncGate();
    }

    private syncGate(): void {
        const layer = this.layer;
        if (!layer) return;
        const ui = this.viewerUi;
        const show = !!ui?.active && ui.codeRequired && !!this.activeOwnerId;
        layer.gate.hidden = !show;
        if (!show) {
            layer.gateError.textContent = "";
            return;
        }
        const submitting = !!ui.codeSubmitting;
        layer.gateInput.disabled = submitting;
        layer.gateButton.disabled = submitting;
        layer.gateButton.textContent = submitting ? "Checking…" : "Join";
        layer.gateError.textContent = ui.codeError ?? "";
        layer.gateError.hidden = !ui.codeError;
    }

    private showToast(text: string, durationMs: number): void {
        const layer = this.layer;
        if (!layer) return;
        layer.toast.textContent = text;
        layer.toast.hidden = false;
        if (layer.toastTimer !== null) clearTimeout(layer.toastTimer);
        layer.toastTimer = window.setTimeout(() => {
            if (this.layer === layer) layer.toast.hidden = true;
            layer.toastTimer = null;
        }, durationMs);
    }

    private scheduleGeometry(): void {
        if (this.geometryRafId !== null || !this.layer) return;
        this.geometryRafId = requestAnimationFrame(() => {
            this.geometryRafId = null;
            if (!this.layer) return;
            this.updateGeometry();
            this.wake();
        });
    }

    private scheduleRefreshTarget(delay = 80): void {
        if (!this.activeOwnerId || this.refreshTimer !== null) return;
        this.refreshTimer = setTimeout(() => {
            this.refreshTimer = null;
            this.refreshTarget();
        }, delay);
    }

    private isVideoUsable(video: HTMLVideoElement): boolean {
        const rect = video.getBoundingClientRect();
        if (!(rect.width > 32) || !(rect.height > 32)) return false;
        const style = getComputedStyle(video);
        return style.display !== "none" && style.visibility !== "hidden" && style.opacity !== "0";
    }

    private pickLargest(videos: Iterable<HTMLVideoElement>): HTMLVideoElement | null {
        let best: HTMLVideoElement | null = null;
        let bestArea = 0;
        for (const video of videos) {
            if (!this.isVideoUsable(video)) continue;
            const rect = video.getBoundingClientRect();
            const area = rect.width * rect.height;
            if (area > bestArea) {
                best = video;
                bestArea = area;
            }
        }
        return best;
    }

    private findTargetVideo(): HTMLVideoElement | null {
        const ownerId = this.activeOwnerId;
        if (!ownerId) return null;

        const matching: HTMLVideoElement[] = [];
        const tiles = document.querySelectorAll<HTMLElement>("[data-selenium-video-tile]");
        for (const tile of tiles) {
            if (tile.getAttribute("data-selenium-video-tile") !== ownerId) continue;
            matching.push(...tile.querySelectorAll<HTMLVideoElement>("video"));
        }
        const direct = this.pickLargest(matching);
        if (direct) return direct;

        // Fallback for Discord DOM changes: use a call-tile video that is not attributed to another participant.
        const fallback: HTMLVideoElement[] = [];
        for (const tile of document.querySelectorAll<HTMLElement>("[data-call-tile]")) {
            const attributed = tile.getAttribute("data-selenium-video-tile");
            if (attributed && attributed !== "null" && attributed !== ownerId) continue;
            fallback.push(...tile.querySelectorAll<HTMLVideoElement>("video"));
        }
        const tileFallback = this.pickLargest(fallback);
        if (tileFallback) return tileFallback;

        // Last resort for newer Discord layouts (focus view, popouts) that do not mark the stream
        // video as a call tile: use the largest visible video that is not owned by someone else.
        const loose: HTMLVideoElement[] = [];
        for (const video of document.querySelectorAll<HTMLVideoElement>("video")) {
            if (video.closest(".lh-layer")) continue;
            const tile = video.closest<HTMLElement>("[data-selenium-video-tile]");
            const attributed = tile?.getAttribute("data-selenium-video-tile");
            if (attributed && attributed !== "null" && attributed !== ownerId) continue;
            loose.push(video);
        }
        return this.pickLargest(loose);
    }

    private refreshTarget(): void {
        if (!this.activeOwnerId) {
            this.disposeLayer();
            return;
        }
        const video = this.findTargetVideo();
        if (!video) {
            this.disposeLayer();
            return;
        }
        if (this.layer && this.layer.video === video && this.layer.root.isConnected && this.layer.video.isConnected) {
            this.updateGeometry();
            return;
        }
        this.attachLayer(video);
    }

    private disposeLayer(): void {
        const layer = this.layer;
        if (!layer) return;
        this.layer = null;
        layer.resizeObserver.disconnect();
        for (const [event, listener] of layer.videoListeners) layer.video.removeEventListener(event, listener);
        layer.root.remove();
        if (layer.toastTimer !== null) clearTimeout(layer.toastTimer);
        if (layer.changedPosition && layer.parent.dataset.lookhereHost === layer.hostToken) {
            layer.parent.style.position = layer.originalPosition;
        }
        if (layer.parent.dataset.lookhereHost === layer.hostToken) {
            delete layer.parent.dataset.lookhereHost;
        }
    }

    private attachLayer(video: HTMLVideoElement): void {
        this.disposeLayer();
        const parent = video.parentElement;
        if (!parent) return;

        const computed = getComputedStyle(parent);
        const originalPosition = parent.style.position;
        const changedPosition = computed.position === "static";
        if (changedPosition) parent.style.position = "relative";
        const hostToken = `lh-host-${++this.hostTokenSeq}`;
        parent.dataset.lookhereHost = hostToken;

        const root = document.createElement("div");
        root.className = "lh-layer";
        root.dataset.lookhere = "pointer-layer";

        const gate = document.createElement("form");
        gate.className = "lh-gate";
        gate.hidden = true;
        gate.autocomplete = "off";

        const title = document.createElement("span");
        title.className = "lh-gate-title";
        title.textContent = "LookHere";

        const gateInput = document.createElement("input");
        gateInput.className = "lh-gate-input";
        gateInput.type = "text";
        gateInput.placeholder = "Invite code";
        gateInput.maxLength = 9;
        gateInput.autocomplete = "off";
        gateInput.spellcheck = false;
        gateInput.setAttribute("aria-label", "LookHere invite code");

        const gateButton = document.createElement("button");
        gateButton.className = "lh-gate-button";
        gateButton.type = "submit";
        gateButton.textContent = "Join";

        const gateError = document.createElement("div");
        gateError.className = "lh-gate-error";
        gateError.setAttribute("role", "alert");
        gateError.hidden = true;

        gate.append(title, gateInput, gateButton, gateError);
        for (const eventName of ["keydown", "keyup", "keypress"]) {
            gateInput.addEventListener(eventName, event => event.stopPropagation());
        }
        gate.addEventListener("submit", event => {
            event.preventDefault();
            if (gateButton.disabled) return;
            const value = gateInput.value;
            this.syncCodeSubmitting(true);
            try {
                const result = this.actions?.submitInviteCode(value);
                if (result && typeof (result as Promise<void>).catch === "function") {
                    (result as Promise<void>).catch(() => this.syncCodeSubmitting(false));
                }
            } catch {
                this.syncCodeSubmitting(false);
            }
        });

        const toast = document.createElement("div");
        toast.className = "lh-toast";
        toast.setAttribute("role", "status");
        toast.hidden = true;

        // Local-only ring that tells the pointing viewer that the hotkey is active.
        const selfEl = document.createElement("div");
        selfEl.className = "lh-self";
        selfEl.hidden = true;
        const selfRing = document.createElement("div");
        selfRing.className = "lh-self-ring";
        selfEl.append(selfRing);

        root.append(gate, toast, selfEl);
        parent.append(root);

        const resizeObserver = new ResizeObserver(() => this.scheduleGeometry());
        resizeObserver.observe(video);
        resizeObserver.observe(parent);

        const videoListeners: Array<[string, EventListener]> = [];
        const onVideoEvent: EventListener = () => this.scheduleGeometry();
        for (const eventName of ["loadedmetadata", "loadeddata", "resize", "playing", "emptied"]) {
            video.addEventListener(eventName, onVideoEvent);
            videoListeners.push([eventName, onVideoEvent]);
        }

        const layer: Layer = {
            root,
            video,
            parent,
            originalPosition,
            changedPosition,
            hostToken,
            localContent: { left: 0, top: 0, width: 0, height: 0 },
            pointerEls: new Map(),
            renderedPings: new Map(),
            gate,
            gateInput,
            gateButton,
            gateError,
            toast,
            toastTimer: null,
            selfEl,
            selfColor: "",
            resizeObserver,
            videoListeners,
            visible: false
        };
        this.layer = layer;
        this.updateGeometry();
        this.syncGate();
        this.wake();
    }

    private syncCodeSubmitting(submitting: boolean): void {
        const layer = this.layer;
        if (!layer) return;
        layer.gateInput.disabled = submitting;
        layer.gateButton.disabled = submitting;
        layer.gateButton.textContent = submitting ? "Checking…" : "Join";
    }

    private updateGeometry(): void {
        const layer = this.layer;
        if (!layer) return;
        const { video, parent, root } = layer;
        if (!video.isConnected || !parent.isConnected || !root.isConnected) {
            this.scheduleRefreshTarget(50);
            return;
        }
        const rect = video.getBoundingClientRect();
        const parentRect = parent.getBoundingClientRect();
        const style = getComputedStyle(video);
        const visible = rect.width > 2 && rect.height > 2 && style.display !== "none" && style.visibility !== "hidden";
        layer.visible = visible;
        root.style.display = visible ? "block" : "none";
        root.style.left = `${rect.left - (parentRect.left + parent.clientLeft)}px`;
        root.style.top = `${rect.top - (parentRect.top + parent.clientTop)}px`;
        root.style.width = `${Math.max(0, rect.width)}px`;
        root.style.height = `${Math.max(0, rect.height)}px`;
        layer.localContent = fitVideoContent(
            { left: 0, top: 0, width: Math.max(0, rect.width), height: Math.max(0, rect.height) },
            video.videoWidth,
            video.videoHeight,
            style.objectFit
        );
    }

    private createPointerElement(pointer: RemotePointer): HTMLDivElement {
        const element = document.createElement("div");
        element.className = "lh-pointer";
        element.dataset.lookherePointer = pointer.id;
        this.stylePointerElement(element, pointer);
        return element;
    }

    private stylePointerElement(element: HTMLDivElement, pointer: RemotePointer): void {
        const meta = `${pointer.color}\u0000${pointer.name}`;
        if (element.dataset.lookhereMeta === meta) return;
        element.dataset.lookhereMeta = meta;
        element.textContent = "";

        const svg = document.createElementNS(SVG_NS, "svg");
        svg.setAttribute("viewBox", "0 0 24 24");
        svg.setAttribute("width", "22");
        svg.setAttribute("height", "22");
        svg.setAttribute("aria-hidden", "true");
        svg.classList.add("lh-cursor");
        const path = document.createElementNS(SVG_NS, "path");
        path.setAttribute("d", CURSOR_PATH);
        path.setAttribute("fill", pointer.color);
        path.setAttribute("stroke", "#ffffff");
        path.setAttribute("stroke-width", "1.5");
        path.setAttribute("stroke-linejoin", "round");
        svg.append(path);

        const label = document.createElement("span");
        label.className = "lh-label";
        label.textContent = pointer.name;
        label.style.backgroundColor = pointer.color;
        label.style.color = contrastTextColor(pointer.color);

        element.append(svg, label);
    }

    private wake(): void {
        if (this.rafId !== null || !this.started) return;
        this.rafId = requestAnimationFrame(() => this.tick());
    }

    private tick(): void {
        this.rafId = null;
        const now = Date.now();
        remoteStore.prune(now);
        const layer = this.layer;
        if (!layer) return;

        if (!layer.video.isConnected || !layer.root.isConnected) {
            this.scheduleRefreshTarget(40);
            return;
        }
        if (!layer.visible) return;

        const rect = layer.video.getBoundingClientRect();
        const elementRect: RectLike = { left: 0, top: 0, width: rect.width, height: rect.height };
        this.syncPointers(layer, elementRect, now);
        this.syncPings(layer, elementRect);

        if (remoteStore.pointers.size > 0) this.wake();
    }

    private syncPointers(layer: Layer, elementRect: RectLike, now: number): void {
        for (const [id, element] of layer.pointerEls) {
            if (!remoteStore.pointers.has(id)) {
                element.remove();
                layer.pointerEls.delete(id);
            }
        }

        for (const pointer of remoteStore.pointers.values()) {
            let element = layer.pointerEls.get(pointer.id);
            if (!element) {
                element = this.createPointerElement(pointer);
                layer.pointerEls.set(pointer.id, element);
                layer.root.append(element);
            } else {
                this.stylePointerElement(element, pointer);
            }
            const position = samplePointer(pointer.samples, now, INTERPOLATION_DELAY_MS);
            if (!position) continue;
            const px = pointerPixelPosition(position.x, position.y, elementRect, layer.localContent);
            element.style.transform = `translate3d(${px.x.toFixed(2)}px, ${px.y.toFixed(2)}px, 0)`;
        }
    }

    private syncPings(layer: Layer, elementRect: RectLike): void {
        const liveKeys = new Set(remoteStore.pings.map(ping => ping.key));
        for (const [key, element] of layer.renderedPings) {
            if (!liveKeys.has(key)) {
                element.remove();
                layer.renderedPings.delete(key);
            }
        }
        for (const ping of remoteStore.pings) {
            if (layer.renderedPings.has(ping.key)) continue;
            const element = document.createElement("div");
            element.className = "lh-ping";
            element.style.color = ping.color;
            element.style.borderColor = ping.color;
            const px = pointerPixelPosition(ping.x, ping.y, elementRect, layer.localContent);
            element.style.transform = `translate3d(${px.x.toFixed(2)}px, ${px.y.toFixed(2)}px, 0)`;
            layer.root.append(element);
            layer.renderedPings.set(ping.key, element);
            element.addEventListener("animationend", () => {
                element.remove();
                if (layer.renderedPings.get(ping.key) === element) layer.renderedPings.delete(ping.key);
            }, { once: true });
        }
    }
}

export const overlayEngine = new DomOverlayEngine();
