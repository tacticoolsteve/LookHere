type Listener = () => void;

let resyncListener: Listener | null = null;

export function setRuntimeResyncListener(listener: Listener | null): void {
    resyncListener = listener;
}

/** Called by settings when a change affects the active session (relay URL, permissions, overlay). */
export function requestRuntimeResync(): void {
    resyncListener?.();
}
