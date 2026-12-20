import ErrorBoundary from "@components/ErrorBoundary";
import { copyWithToast } from "@utils/discord";
import type { AccessMode, SessionConfig } from "../protocol";
import { useEffect, useState } from "@webpack/common";
import { Menu } from "@webpack/common";

import { requestRuntimeResync } from "../bus";
import { hostManager, type HostSnapshot } from "../host";
import { LookHereIcon } from "./Icons";

interface StreamMenuProps {
    stream?: { channelId?: string; ownerId?: string; };
}

const MAX_POINTER_OPTIONS = [1, 2, 4, 8, 16] as const;

function statusText(snapshot: HostSnapshot): string {
    switch (snapshot.status) {
        case "starting":
            return "Starting LookHere session…";
        case "connected":
            return snapshot.config.enabled
                ? `Live · ${snapshot.viewers.size} watching`
                : "Paused (read-only)";
        case "reconnecting":
            return snapshot.error ?? "Reconnecting to relay…";
        case "error":
            return snapshot.error ?? "LookHere connection error";
        default:
            return "Not connected";
    }
}

function overlayHint(snapshot: HostSnapshot): string | undefined {
    if (!snapshot.nativeAvailable) return "Windows desktop app only";
    if (snapshot.overlayError) return snapshot.overlayError;
    return "Show pointers over your shared screen or app";
}

export const LookHereStreamMenu = ErrorBoundary.wrap((_props: StreamMenuProps) => {
    const [snapshot, setSnapshot] = useState<HostSnapshot>(() => hostManager.getSnapshot());

    useEffect(() => {
        const update = () => setSnapshot(hostManager.getSnapshot());
        update();
        const unsubscribe = hostManager.subscribe(update);
        requestRuntimeResync();
        void hostManager.refreshOverlayStatus();
        return unsubscribe;
    }, []);

    const config: SessionConfig = snapshot.config;
    const connected = snapshot.status === "connected";
    const canEdit = connected && snapshot.active;
    const setAccess = (access: AccessMode) => hostManager.setAccess(access);

    const accessItem = (access: AccessMode, label: string) => (
        <Menu.MenuRadioItem
            key={`lh-access-${access}`}
            id={`lh-access-${access}`}
            group="lh-access"
            label={label}
            checked={config.access === access}
            action={() => setAccess(access)}
            disabled={!canEdit}
            dontCloseOnAction
        />
    );

    return (
        <Menu.MenuGroup>
            <Menu.MenuItem
                id="lh-header"
                label="LookHere"
                hint={statusText(snapshot)}
                icon={LookHereIcon}
                disabled
            />
            {snapshot.active ? (
                <>
                    <Menu.MenuCheckboxItem
                        id="lh-enabled"
                        label="Enable pointers"
                        checked={config.enabled}
                        action={() => hostManager.setEnabled(!config.enabled)}
                        disabled={!canEdit}
                        dontCloseOnAction
                    />
                    <Menu.MenuItem id="lh-access" label="Who can point" disabled={!canEdit}>
                        {accessItem("open", "Everyone watching")}
                        {accessItem("code", "Invite code only")}
                        {accessItem("locked", "Locked (view only)")}
                    </Menu.MenuItem>
                    <Menu.MenuItem id="lh-max-pointers" label="Max pointers">
                        {MAX_POINTER_OPTIONS.map(max => (
                            <Menu.MenuRadioItem
                                key={`lh-max-${max}`}
                                id={`lh-max-${max}`}
                                group="lh-max"
                                label={max === 1 ? "1 pointer" : `${max} pointers`}
                                checked={config.maxPointers === max}
                                action={() => hostManager.setMaxPointers(max)}
                                disabled={!canEdit}
                                dontCloseOnAction
                            />
                        ))}
                    </Menu.MenuItem>
                    <Menu.MenuItem
                        id="lh-copy-code"
                        label="Copy invite code"
                        hint={snapshot.joinCode || "—"}
                        action={() => snapshot.joinCode && copyWithToast(snapshot.joinCode, "LookHere invite code copied")}
                        disabled={!snapshot.joinCode}
                        dontCloseOnAction
                    />
                    <Menu.MenuCheckboxItem
                        id="lh-overlay"
                        label="Desktop overlay"
                        hint={overlayHint(snapshot)}
                        checked={snapshot.overlayActive}
                        action={() => hostManager.toggleOverlay()}
                        disabled={!canEdit}
                        dontCloseOnAction
                    />
                    <Menu.MenuItem
                        id="lh-clear"
                        label="Clear pointers"
                        hint={snapshot.pointingCount > 0 ? `${snapshot.pointingCount} pointing` : undefined}
                        action={() => hostManager.clearPointers()}
                        disabled={!canEdit}
                        dontCloseOnAction
                    />
                    {snapshot.status === "error" && (
                        <Menu.MenuItem
                            id="lh-retry"
                            label="Retry connection"
                            action={() => hostManager.retry()}
                            dontCloseOnAction
                        />
                    )}
                </>
            ) : (
                <Menu.MenuItem
                    id="lh-retry"
                    label="Retry connection"
                    action={() => hostManager.retry()}
                    disabled={!snapshot.error}
                    dontCloseOnAction
                />
            )}
        </Menu.MenuGroup>
    );
}, { noop: true });
