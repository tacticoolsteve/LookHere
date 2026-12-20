import { Logger } from "@utils/Logger";
import { copyWithToast } from "@utils/discord";
import type { ReactNode } from "react";

import { hostManager } from "../host";
import { buildStreamMenuItems } from "./streamMenuItems";

const logger = new Logger("LookHere");

/**
 * Called by the patched self-stream menu as a plain function (not rendered as a component).
 * It returns Discord Menu items/groups directly: Discord's Menu API throws on any other child
 * element type, so there must be no wrapper component around the items.
 */
export function renderLookHereStreamMenu(): ReactNode {
    try {
        // Check on open whether a running overlay process has exited; the next open shows the result.
        void hostManager.refreshOverlayStatus();
        const snapshot = hostManager.getSnapshot();
        return buildStreamMenuItems(snapshot, {
            setEnabled: enabled => hostManager.setEnabled(enabled),
            setAccess: access => hostManager.setAccess(access),
            setMaxPointers: maxPointers => hostManager.setMaxPointers(maxPointers),
            copyJoinCode: code => { void copyWithToast(code, "LookHere invite code copied"); },
            toggleOverlay: () => hostManager.toggleOverlay(),
            clearPointers: () => hostManager.clearPointers(),
            retry: () => hostManager.retry()
        });
    } catch (error) {
        // Never let a LookHere failure break Discord's stream menu.
        logger.error("Failed to build the stream menu", error);
        return null;
    }
}
