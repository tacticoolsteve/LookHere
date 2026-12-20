import { PopoutWindowStore } from "@webpack/common";
import { settings } from "./settings";
import { contrastTextColor, fitVideoContent, normalizePoint, pointerPixelPosition, type RectLike } from "./geometry";
import { samplePointer } from "./interpolation";
import { INTERPOLATION_DELAY_MS } from "./protocol";
import { hostStore, remoteStore, type RemotePointer } from "./remote";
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
    styleObserver: MutationObserver;
    videoListeners: Array<[string, EventListener]>;
    visible: boolean;
}

export interface OverlayActions {
    inputWindow(win: Window): void;
    submitInviteCode(code: string): void | Promise<void>;
}

const SVG_NS = "http://www.w3.org/2000/svg";
const CURSOR_PATH = "M5.2 2.4 L19.1 12.7 L12.5 13.9 L15.8 20.4 L13.1 21.7 L9.9 15.2 L5.2 19.2 Z";

export class DomOverlayEngine {
    constructor(private readonly store = remoteStore) {}
    private requireOwner = false;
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

    private windows = new Set<Window>();
    private readonly onFocus = () => this.scheduleRefreshTarget(20);
    private readonly onPopout = (e: MessageEvent) => {
        if (e.data?.discordPopoutEvent) this.scheduleRefreshTarget(120);
    };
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
                if (node.nodeType === 1 && (node.contains(layer.video) || node.contains(layer.root))) {
                    this.scheduleRefreshTarget(60);
                    return;
                }
            }
            // A new video can appear when the stream opens in focus view or a popout. Re-check
            // which video is the largest one for this stream so the pointer layer follows it.
            for (const node of mutation.addedNodes) {
                if (node === layer.root || node === layer.selfEl) continue;
                if (node.nodeType === 1 && ((node as Element).tagName === "VIDEO" || (node as Element).querySelector("video"))) {
                    this.scheduleRefreshTarget(120);
                    return;
                }
            }
        }
    };

    start(): void {
        if (this.started) return;
        this.started = true;
        this.unsubscribeStore = this.store.subscribe(() => this.wake());
        this.observer = new MutationObserver(this.onMutations);
        window.addEventListener("message", this.onPopout);
    }

    private clearWindows(): void {
        this.observer?.disconnect();
        for (const win of this.windows) {
            if (win.closed) continue;
            win.removeEventListener("focus", this.onFocus);
            win.removeEventListener("pagehide", this.onFocus);
            win.removeEventListener("resize", this.onViewportChange);
            win.document?.removeEventListener("fullscreenchange", this.onViewportChange);
            win.document?.removeEventListener("scroll", this.onScroll, true);
        }
        this.windows.clear();
    }

    private watchWindows(): void {
        this.clearWindows();
        for (const key of PopoutWindowStore?.getWindowKeys() ?? []) {
            if (!key.includes("CALL")) continue;
            const win = PopoutWindowStore.getWindow(key);
            if (win && !win.closed && win.document?.body) this.windows.add(win);
        }
        this.windows.add(window);
        for (const win of this.windows) {
            this.observer?.observe(win.document.body, { childList: true, subtree: true });
            win.addEventListener("focus", this.onFocus);
            win.addEventListener("pagehide", this.onFocus);
            win.addEventListener("resize", this.onViewportChange, { passive: true });
            win.document.addEventListener("fullscreenchange", this.onViewportChange);
            win.document.addEventListener("scroll", this.onScroll, { capture: true, passive: true });
        }
    }

    stop(): void {
        if (!this.started) return;
        this.started = false;
        this.unsubscribeStore?.();
        this.unsubscribeStore = null;
        this.clearWindows();
        this.observer = null;
        window.removeEventListener("message", this.onPopout);
        this.activeOwnerId = null;
        this.viewerUi = null;
        this.disposeLayer();
        if (this.refreshTimer !== null) clearTimeout(this.refreshTimer);
        this.rafId = null;
        this.geometryRafId = null;
        this.refreshTimer = null;
    }

    setActions(actions: OverlayActions): void {
        this.actions = actions;
    }

    /** Sets which stream owner's video tile should receive the pointer layer. Null hides the layer. */
    setContext(ownerId: string | null, requireOwner = false): void {
        if (this.activeOwnerId === ownerId && this.requireOwner === requireOwner) return;
        this.requireOwner = requireOwner;
        this.activeOwnerId = ownerId;
        this.disposeLayer();
        if (this.refreshTimer !== null) {
            clearTimeout(this.refreshTimer);
            this.refreshTimer = null;
        }
        if (!ownerId) {
            this.clearWindows();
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
        if (!layer.video.videoWidth || !layer.video.videoHeight) return null;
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
        if (!content || !this.layer) return null;
        const video = this.layer.video;
        // cover and none can extend beyond the visible viewport.
        if (!normalizePoint(clientX, clientY, video.getBoundingClientRect())) return null;
        const hit = video.ownerDocument.elementFromPoint(clientX, clientY);
        if (!hit || !this.layer.parent.contains(hit) && !hit.parentElement?.contains(video)) return null;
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
        this.geometryRafId = (this.layer.video.ownerDocument.defaultView ?? window).requestAnimationFrame(() => {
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

    private findTargetVideo(document: Document): HTMLVideoElement | null {
        const ownerId = this.activeOwnerId;
        if (!ownerId) return null;

        const matching: HTMLVideoElement[] = [];
        const tiles = document.querySelectorAll<HTMLElement>("[data-selenium-video-tile]");
        for (const tile of tiles) {
            if (tile.getAttribute("data-selenium-video-tile") !== ownerId) continue;
            matching.push(...tile.querySelectorAll<HTMLVideoElement>("video"));
        }
        const direct = this.pickLargest(matching);
        if (direct || this.requireOwner) return direct;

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
        this.watchWindows();
        const videos = [...this.windows].map(win => this.findTargetVideo(win.document)).filter((v): v is HTMLVideoElement => !!v);
        const video = videos.find(v => v.ownerDocument.hasFocus()) ?? this.pickLargest(videos);
        if (!video) {
            this.disposeLayer();
            return;
        }
        if (this.layer && this.layer.video === video && this.layer.root.isConnected && this.layer.video.isConnected) {
            this.updateGeometry();
            this.wake();
            return;
        }
        this.attachLayer(video);
    }

    private disposeLayer(): void {
        const layer = this.layer;
        if (!layer) return;
        const win = layer.video.ownerDocument.defaultView;
        if (win && !win.closed) {
            if (this.rafId !== null) win.cancelAnimationFrame(this.rafId);
            if (this.geometryRafId !== null) win.cancelAnimationFrame(this.geometryRafId);
        }
        this.rafId = this.geometryRafId = null;
        this.layer = null;
        this.actions?.inputWindow(window);
        layer.resizeObserver.disconnect();
        layer.styleObserver.disconnect();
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
        const styleObserver = new MutationObserver(() => this.scheduleGeometry());
        for (const target of [parent, video])
            styleObserver.observe(target, { attributes: true, attributeFilter: ["style", "class"] });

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
            styleObserver,
            videoListeners,
            visible: false
        };
        this.layer = layer;
        this.actions?.inputWindow(video.ownerDocument.defaultView ?? window);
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
        const visible = video.videoWidth > 0 && video.videoHeight > 0 && rect.width > 2 && rect.height > 2 && style.display !== "none" && style.visibility !== "hidden";
        layer.visible = visible;
        root.style.display = visible ? "block" : "none";
        root.style.left = `${rect.left - (parentRect.left + parent.clientLeft)}px`;
        root.style.top = `${rect.top - (parentRect.top + parent.clientTop)}px`;
        root.style.width = `${Math.max(0, rect.width)}px`;
        root.style.height = `${Math.max(0, rect.height)}px`;
        const inset = (...values: string[]) => values.reduce((total, v) => total + (parseFloat(v) || 0), 0);
        const left = inset(style.paddingLeft, style.borderLeftWidth);
        const top = inset(style.paddingTop, style.borderTopWidth);
        layer.localContent = fitVideoContent(
            { left, top, width: rect.width - left - inset(style.paddingRight, style.borderRightWidth),
                height: rect.height - top - inset(style.paddingBottom, style.borderBottomWidth) },
            video.videoWidth,
            video.videoHeight,
            style.objectFit, style.objectPosition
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
        const meta = `${settings.store.dot}:${settings.store.showNames}:${pointer.color}\u0000${pointer.name}`;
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

        if (settings.store.dot) path.setAttribute("d", "M 0 2.4 a 5.2 5.2 0 1 0 10.4 0 a 5.2 5.2 0 1 0 -10.4 0");
        element.append(svg);
        if (settings.store.showNames) element.append(label);
    }

    private wake(): void {
        if (this.rafId !== null || !this.started || !this.layer) return;
        this.rafId = (this.layer.video.ownerDocument.defaultView ?? window).requestAnimationFrame(() => this.tick());
    }

    private tick(): void {
        this.rafId = null;
        const now = Date.now();
        this.store.prune(now);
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

        for (const pointer of this.store.pointers.values()) {
            if (now - pointer.lastSeenAt < INTERPOLATION_DELAY_MS) { this.wake(); break; }
        }
    }

    private syncPointers(layer: Layer, elementRect: RectLike, now: number): void {
        for (const [id, element] of layer.pointerEls) {
            if (!this.store.pointers.has(id)) {
                element.remove();
                layer.pointerEls.delete(id);
            }
        }

        for (const pointer of this.store.pointers.values()) {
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
            element.style.transform = `translate3d(${px.x.toFixed(2)}px, ${px.y.toFixed(2)}px, 0) scale(${settings.store.scale})`;
        }
    }

    private syncPings(layer: Layer, elementRect: RectLike): void {
        const liveKeys = new Set(this.store.pings.map(ping => ping.key));
        for (const [key, element] of layer.renderedPings) {
            if (!liveKeys.has(key)) {
                element.remove();
                layer.renderedPings.delete(key);
            }
        }
        for (const ping of this.store.pings) {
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

export const hostLayer = new DomOverlayEngine(hostStore);
export const overlayEngine = new DomOverlayEngine();
