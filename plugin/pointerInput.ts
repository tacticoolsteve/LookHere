import { isEditableTarget, matchesAnyHotkey } from "./hotkeys";
import { overlayEngine } from "./overlayDom";
import { roundCoordinate } from "./protocol";
import { settings } from "./settings";
import { viewerManager, type ViewerSnapshot } from "./viewer";

const SEND_INTERVAL_MS = 38; // ~26 Hz; inside the 20-30 Hz target
const HEARTBEAT_MS = 700;
const RECORDER_SELECTOR = "[data-lookhere-recorder]";
const INTERACTIVE_SELECTOR = "input, textarea, select, button, a, [contenteditable], [role='textbox'], [data-lookhere]";

/**
 * Turns the local mouse and the hold-to-point hotkey into normalized pointer frames.
 * It only sends relay messages. It never moves, clicks, or injects input into any OS cursor.
 */
export class PointerInputController {
    private started = false;
    private viewerState: ViewerSnapshot | null = null;
    private readonly pressed = new Set<string>();
    private hotkeyDown = false;
    private suspendedUntilRelease = false;
    private shown = false;
    private lastClientPos: { x: number; y: number; } | null = null;
    private pendingPos: { x: number; y: number; } | null = null;
    private lastSentPos: { x: number; y: number; } | null = null;
    private lastSentAt = 0;
    private sendTimer: number | null = null;
    private heartbeatTimer: number | null = null;
    private ringTimer: number | null = null;
    private lastDenySeq = 0;

    private readonly onKeyDown = (event: KeyboardEvent) => {
        if (event.repeat) return;
        if (!this.viewerState?.active) return;
        if (this.isIgnoredKeyTarget(event.target)) return;

        this.pressed.add(event.code);
        const wasDown = this.hotkeyDown;
        this.updateHotkeyState(event);
        if (this.hotkeyDown || wasDown) {
            // Keep Space from scrolling and Alt from opening menus while pointing.
            event.preventDefault();
        }
    };

    private readonly onKeyUp = (event: KeyboardEvent) => {
        if (!this.pressed.has(event.code)) return;
        this.pressed.delete(event.code);
        this.updateHotkeyState();
    };

    private readonly onPointerMove = (event: PointerEvent) => {
        this.lastClientPos = { x: event.clientX, y: event.clientY };
        if (!this.hotkeyDown || this.suspendedUntilRelease) return;
        if (!this.viewerState?.active || !this.viewerState.canPoint) return;
        this.queueFromLastPos();
    };

    private readonly onPointerDown = (event: PointerEvent) => {
        if (event.button !== 0 || !this.hotkeyDown || this.suspendedUntilRelease) return;
        if (!this.viewerState?.active || !this.viewerState.canPoint) return;
        if (this.isIgnoredClickTarget(event.target)) return;
        const normalized = overlayEngine.normalizeClientPoint(event.clientX, event.clientY);
        if (!normalized) return;
        viewerManager.sendPing(roundCoordinate(normalized.x), roundCoordinate(normalized.y));
    };

    private readonly onLeave = () => {
        this.lastClientPos = null;
        this.hideShownPointer();
    };
    private readonly onBlur = () => this.resetInput();
    private readonly onVisibility = () => {
        if (this.doc.visibilityState === "hidden") this.resetInput();
    };
    private readonly onFocusIn = (event: FocusEvent) => {
        const target = event.target;
        if (this.isIgnoredKeyTarget(target) || this.isIgnoredClickTarget(target)) this.resetInput();
    };

    private win: Window = window;
    private doc: Document = document;

    useWindow(win: Window): void {
        if (this.win === win && this.doc === win.document) return;
        const active = this.started;
        this.stop();
        this.win = win;
        this.doc = win.document;
        if (active) this.start();
    }

    start(): void {
        if (this.started) return;
        this.started = true;
        this.win.addEventListener("keydown", this.onKeyDown, false);
        this.win.addEventListener("keyup", this.onKeyUp, false);
        this.win.addEventListener("pointermove", this.onPointerMove, { passive: true });
        this.win.addEventListener("pointerdown", this.onPointerDown, { passive: true });
        this.doc.addEventListener("pointerleave", this.onLeave);
        this.win.addEventListener("blur", this.onBlur);
        this.doc.addEventListener("focusin", this.onFocusIn);
        this.doc.addEventListener("visibilitychange", this.onVisibility);
    }

    stop(): void {
        if (!this.started) return;
        this.started = false;
        this.win.removeEventListener("keydown", this.onKeyDown, false);
        this.win.removeEventListener("keyup", this.onKeyUp, false);
        this.win.removeEventListener("pointermove", this.onPointerMove);
        this.win.removeEventListener("pointerdown", this.onPointerDown);
        this.doc.removeEventListener("pointerleave", this.onLeave);
        this.win.removeEventListener("blur", this.onBlur);
        this.doc.removeEventListener("focusin", this.onFocusIn);
        this.doc.removeEventListener("visibilitychange", this.onVisibility);
        this.resetInput();
    }

    updateViewerState(state: ViewerSnapshot): void {
        this.viewerState = state;
        if (!state.active) {
            this.resetInput();
            this.lastDenySeq = state.denySeq;
            return;
        }
        if (state.denySeq !== this.lastDenySeq) {
            this.lastDenySeq = state.denySeq;
            if (this.hotkeyDown) {
                this.suspendedUntilRelease = true;
                this.hideShownPointer();
            }
        }
        if (!state.canPoint || state.status === "reconnecting") {
            this.hideShownPointer();
            return;
        }
        if (this.hotkeyDown && !this.suspendedUntilRelease) {
            this.queueFromLastPos();
        }
    }

    private isIgnoredKeyTarget(target: EventTarget | null): boolean {
        if ((target as Element)?.closest?.(RECORDER_SELECTOR)) return true;
        return isEditableTarget(target);
    }

    private isIgnoredClickTarget(target: EventTarget | null): boolean {
        return !!(target as Element)?.closest?.(INTERACTIVE_SELECTOR);
    }

    private bindings(): [string, string] {
        return [settings.store.holdHotkey || "", settings.store.altHotkey || ""];
    }

    private updateHotkeyState(event?: KeyboardEvent): void {
        const [primary, alternate] = this.bindings();
        const matched = matchesAnyHotkey([primary, alternate], this.pressed);
        if (matched) {
            if (!this.hotkeyDown) {
                this.hotkeyDown = true;
                this.suspendedUntilRelease = false;
                this.lastSentAt = 0;
                this.startHeartbeat();
                this.showCannotPointHint();
                this.queueFromLastPos();
            }
            if (event) event.preventDefault();
            return;
        }
        if (this.hotkeyDown) {
            this.hotkeyDown = false;
            this.suspendedUntilRelease = false;
            this.stopHeartbeat();
            this.hideShownPointer();
        }
    }

    private startHeartbeat(): void {
        this.stopHeartbeat();
        this.heartbeatTimer = this.win.setInterval(() => this.heartbeat(), HEARTBEAT_MS);
    }

    private stopHeartbeat(): void {
        if (this.heartbeatTimer !== null) {
            this.win.clearInterval(this.heartbeatTimer);
            this.heartbeatTimer = null;
        }
    }

    private heartbeat(): void {
        if (!this.hotkeyDown || this.suspendedUntilRelease) return;
        if (!this.viewerState?.active || !this.viewerState.canPoint) {
            this.hideShownPointer();
            return;
        }
        if (this.pendingPos) {
            this.flushSend(true);
            return;
        }
        if (!this.lastClientPos) return;
        const pos = overlayEngine.normalizeClientPoint(this.lastClientPos.x, this.lastClientPos.y);
        if (!pos) {
            this.hideShownPointer();
            return;
        }
        // A window may have resized under a stationary mouse.
        if (this.shown && this.lastSentPos && (this.lastSentPos.x !== roundCoordinate(pos.x)
            || this.lastSentPos.y !== roundCoordinate(pos.y))) this.queueFromLastPos();
        // Do not resend a stationary position. The relay hides pointers that stop moving
        // after the pointer timeout; the next real mouse move sends a fresh frame.
    }

    private queueFromLastPos(): void {
        if (!this.hotkeyDown || this.suspendedUntilRelease) return;
        if (!this.lastClientPos || !this.viewerState?.active || !this.viewerState.canPoint) return;
        const pos = overlayEngine.normalizeClientPoint(this.lastClientPos.x, this.lastClientPos.y);
        if (!pos) {
            this.hideShownPointer();
            return;
        }
        this.pendingPos = { x: roundCoordinate(pos.x), y: roundCoordinate(pos.y) };
        this.flushSend(false);
        if (this.pendingPos) this.scheduleSend();
    }

    /** Local toast that tells a viewer why holding the hotkey does not show a pointer. */
    private showCannotPointHint(): void {
        const state = this.viewerState;
        if (!state?.active || state.canPoint) return;
        let text: string;
        if (!state.config.enabled) text = "Pointers are paused by the streamer.";
        else if (state.config.access === "locked") text = "Pointers are locked by the streamer.";
        else if (!state.hostConnected) text = "Waiting for the streamer's LookHere session…";
        else if (state.codeRequired) text = "Enter the invite code to point.";
        else if (state.status !== "connected") text = state.error ?? "Connecting to LookHere…";
        else text = "Pointing is not available right now.";
        overlayEngine.showLocalToast(text);
    }

    /** Local ring feedback for a frame that was just accepted by the socket. Only the viewer sees it. */
    private markPointerSent(): void {
        if (this.lastClientPos) {
            overlayEngine.setSelfPointer(this.lastClientPos.x, this.lastClientPos.y, true);
        }
        if (this.ringTimer !== null) this.win.clearTimeout(this.ringTimer);
        const timeout = Number(this.viewerState?.config.cursorTimeoutMs);
        const hideAfter = (Number.isFinite(timeout) ? Math.max(1000, Math.min(10000, timeout)) : 2500) + 250;
        // The relay hides a pointer that stops moving after cursorTimeoutMs. Hide the ring at the
        // same time so it never shows "pointing" while other people see no pointer.
        this.ringTimer = this.win.setTimeout(() => {
            this.ringTimer = null;
            overlayEngine.setSelfPointer(0, 0, false);
        }, hideAfter);
    }

    private flushSend(force: boolean): void {
        if (!this.pendingPos) return;
        if (!this.hotkeyDown || this.suspendedUntilRelease || !this.viewerState?.active || !this.viewerState.canPoint) {
            this.pendingPos = null;
            return;
        }
        const now = performance.now();
        if (!force && now - this.lastSentAt < SEND_INTERVAL_MS) return;
        const pos = this.pendingPos;
        this.pendingPos = null;
        if (this.shown && this.lastSentPos && this.lastSentPos.x === pos.x && this.lastSentPos.y === pos.y) return;
        if (viewerManager.sendPointer(pos.x, pos.y)) {
            this.shown = true;
            this.lastSentPos = pos;
            this.lastSentAt = now;
            this.markPointerSent();
        } else {
            overlayEngine.setSelfPointer(0, 0, false);
        }
    }

    private scheduleSend(): void {
        if (this.sendTimer !== null) return;
        const wait = Math.max(0, SEND_INTERVAL_MS - (performance.now() - this.lastSentAt));
        this.sendTimer = this.win.setTimeout(() => {
            this.sendTimer = null;
            this.flushSend(false);
            if (this.pendingPos) this.scheduleSend();
        }, wait);
    }

    private hideShownPointer(): void {
        if (this.sendTimer !== null) {
            this.win.clearTimeout(this.sendTimer);
            this.sendTimer = null;
        }
        if (this.ringTimer !== null) {
            this.win.clearTimeout(this.ringTimer);
            this.ringTimer = null;
        }
        this.pendingPos = null;
        overlayEngine.setSelfPointer(0, 0, false);
        if (this.shown) {
            viewerManager.sendHide();
            this.shown = false;
        }
        this.lastSentPos = null;
    }

    private resetInput(): void {
        this.lastClientPos = null;
        this.pressed.clear();
        this.hotkeyDown = false;
        this.suspendedUntilRelease = false;
        this.stopHeartbeat();
        this.hideShownPointer();
    }
}

export const pointerInput = new PointerInputController();
