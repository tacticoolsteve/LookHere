import ErrorBoundary from "@components/ErrorBoundary";
import { Logger } from "@utils/Logger";
import definePlugin from "@utils/types";

import { setRuntimeResyncListener } from "./bus";
import { hostManager } from "./host";
import { overlayEngine } from "./overlayDom";
import { pointerInput } from "./pointerInput";
import { resetRelayPreparationCache } from "./relay";
import { remoteStore } from "./remote";
import { settings, settingsAboutComponent } from "./settings";
import { getSelfStreamRef, getViewerStreamRef, getSelfStreamTarget, toStreamIdentity } from "./streamContext";
import { LookHereStreamMenu } from "./ui/LookHereMenu";
import { viewerManager } from "./viewer";
import managedStyle from "./styles.css?managed";

const logger = new Logger("LookHere");

let stopped = true;
let syncTimer: ReturnType<typeof setTimeout> | null = null;
let syncSeq = 0;
let lastRelayUrl: string | null = null;
let unsubscribeViewer: (() => void) | null = null;

function applyViewerSnapshot(): void {
    const snapshot = viewerManager.getSnapshot();
    overlayEngine.updateViewerUi(snapshot);
    pointerInput.updateViewerState(snapshot);
}

function scheduleSync(delay = 100): void {
    if (stopped || syncTimer !== null) return;
    syncTimer = setTimeout(() => {
        syncTimer = null;
        void syncNow();
    }, delay);
}

async function syncNow(): Promise<void> {
    if (stopped) return;
    const seq = ++syncSeq;
    if (syncTimer !== null) {
        clearTimeout(syncTimer);
        syncTimer = null;
    }

    try {
        const relayUrl = settings.store.relayUrl;
        const relayChanged = lastRelayUrl !== null && relayUrl !== lastRelayUrl;
        lastRelayUrl = relayUrl;
        if (relayChanged) {
            hostManager.stop();
            viewerManager.stop();
        }

        const selfRef = getSelfStreamRef();
        if (selfRef) {
            const identity = await toStreamIdentity(selfRef);
            if (stopped || seq !== syncSeq) return;
            if (viewerManager.getSnapshot().active) viewerManager.stop();
            overlayEngine.setContext(identity.ownerId);
            hostManager.sync(identity, getSelfStreamTarget());
            hostManager.applySettingsChanged();
            return;
        }

        if (hostManager.getSnapshot().active) hostManager.stop();

        if (!settings.store.allowViewerPointers) {
            viewerManager.stop();
            overlayEngine.setContext(null);
            return;
        }

        const viewerRef = getViewerStreamRef();
        if (!viewerRef) {
            viewerManager.stop();
            overlayEngine.setContext(null);
            return;
        }

        const identity = await toStreamIdentity(viewerRef);
        if (stopped || seq !== syncSeq) return;
        overlayEngine.setContext(identity.ownerId);
        viewerManager.sync(identity);
    } catch (error) {
        if (seq !== syncSeq) return;
        logger.error("Failed to update the LookHere stream session", error);
        hostManager.stop();
        viewerManager.stop();
        overlayEngine.setContext(null);
    }
}

const onFluxEvent = () => scheduleSync(100);

export default definePlugin({
    name: "LookHere",
    description: "Stop explaining. Start pointing. Viewers point at live streams with colored cursors and click pings.",
    tags: ["Voice", "Utility"],
    authors: [{ name: "LookHere contributors", id: 0n }],
    settings,
    settingsAboutComponent,
    managedStyle,

    start() {
        stopped = false;
        lastRelayUrl = settings.store.relayUrl;
        overlayEngine.setActions({
            submitInviteCode: code => viewerManager.submitInviteCode(code)
        });
        overlayEngine.start();
        pointerInput.start();
        unsubscribeViewer = viewerManager.subscribe(applyViewerSnapshot);
        applyViewerSnapshot();
        setRuntimeResyncListener(() => scheduleSync(20));
        scheduleSync(0);
    },

    stop() {
        stopped = true;
        if (syncTimer !== null) {
            clearTimeout(syncTimer);
            syncTimer = null;
        }
        syncSeq++;
        setRuntimeResyncListener(null);
        unsubscribeViewer?.();
        unsubscribeViewer = null;
        pointerInput.stop();
        overlayEngine.stop();
        hostManager.stop();
        viewerManager.stop();
        remoteStore.reset();
        resetRelayPreparationCache();
        lastRelayUrl = null;
    },

    flux: {
        STREAM_CREATE: onFluxEvent,
        STREAM_DELETE: onFluxEvent,
        STREAM_CLOSE: onFluxEvent,
        STREAM_UPDATE: onFluxEvent,
        CHANNEL_RTC_SELECT_PARTICIPANT: onFluxEvent,
        CHANNEL_RTC_UPDATE: onFluxEvent,
        VOICE_STATE_UPDATES: onFluxEvent,
        VOICE_CHANNEL_SELECT: onFluxEvent
    },

    patches: [
        {
            find: '"stream-settings-audio-enable"',
            replacement: [
                {
                    // Non-minimal self-stream context menu: inject LookHere items into the first Fragment's children.
                    match: /(return \i\?\(0,\i\.jsxs\)\(\i\.Fragment,\{children:\[)(?=[^\]]+\]\}\):\(0,\i\.jsxs\)\(\i\.Fragment,\{children:\[)/,
                    replace: "$1$self.renderStreamMenu(arguments[0]),"
                },
                {
                    // Minimal mode branch: inject into the second Fragment's children.
                    match: /(\):\(0,\i\.jsxs\)\(\i\.Fragment,\{children:\[)(?=[^\]]+\]\}\))/,
                    replace: "$1$self.renderStreamMenu(arguments[0]),"
                }
            ]
        }
    ],

    renderStreamMenu: ErrorBoundary.wrap((props: { stream?: { channelId?: string; ownerId?: string; }; }) => (
        <LookHereStreamMenu {...props} />
    ), { noop: true })
});
