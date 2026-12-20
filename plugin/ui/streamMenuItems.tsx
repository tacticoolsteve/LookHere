import type { ReactNode } from "react";
import { Menu } from "@webpack/common";

import type { HostSnapshot } from "../host";
import type { AccessMode } from "../protocol";
import { LookHereIcon } from "./Icons";

export interface StreamMenuActions {
    setEnabled(enabled: boolean): void;
    setAccess(access: AccessMode): void;
    setMaxPointers(maxPointers: number): void;
    copyJoinCode(code: string): void;
    toggleOverlay(): void;
    clearPointers(): void;
    retry(): void;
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

/**
 * Builds the LookHere entries for Discord's self-stream menu.
 *
 * Discord's Menu API only accepts its own item and group elements as children and throws on any
 * other element type (which crashes the client). Therefore this function must return Menu.*
 * elements directly, never a wrapper component. Actions close the menu; the next open rebuilds
 * the items from a fresh snapshot.
 */
export function buildStreamMenuItems(snapshot: HostSnapshot, actions: StreamMenuActions): ReactNode {
    // ContextMenuAPI registers Discord's menu components asynchronously. Until then, emitting an
    // element with an undefined type would make Discord's Menu API throw and crash the client.
    if (!Menu.MenuGroup || !Menu.MenuItem || !Menu.MenuCheckboxItem || !Menu.MenuRadioItem) return null;

    const config = snapshot.config;
    const connected = snapshot.status === "connected";
    const canEdit = connected && snapshot.active;

    const accessItem = (access: AccessMode, label: string) => (
        <Menu.MenuRadioItem
            key={`lh-access-${access}`}
            id={`lh-access-${access}`}
            group="lh-access"
            label={label}
            checked={config.access === access}
            action={() => actions.setAccess(access)}
            disabled={!canEdit}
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
                        action={() => actions.setEnabled(!config.enabled)}
                        disabled={!canEdit}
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
                                action={() => actions.setMaxPointers(max)}
                                disabled={!canEdit}
                            />
                        ))}
                    </Menu.MenuItem>
                    <Menu.MenuItem
                        id="lh-copy-code"
                        label="Copy invite code"
                        hint={snapshot.joinCode || "—"}
                        action={() => snapshot.joinCode && actions.copyJoinCode(snapshot.joinCode)}
                        disabled={!snapshot.joinCode}
                    />
                    <Menu.MenuCheckboxItem
                        id="lh-overlay"
                        label="Desktop overlay"
                        hint={overlayHint(snapshot)}
                        checked={snapshot.overlayActive}
                        action={() => actions.toggleOverlay()}
                        disabled={!canEdit}
                    />
                    <Menu.MenuItem
                        id="lh-clear"
                        label="Clear pointers"
                        hint={snapshot.pointingCount > 0 ? `${snapshot.pointingCount} pointing` : undefined}
                        action={() => actions.clearPointers()}
                        disabled={!canEdit}
                    />
                    {snapshot.status === "error" && (
                        <Menu.MenuItem
                            id="lh-retry"
                            label="Retry connection"
                            action={() => actions.retry()}
                        />
                    )}
                </>
            ) : (
                <Menu.MenuItem
                    id="lh-retry"
                    label="Retry connection"
                    action={() => actions.retry()}
                    disabled={!snapshot.error}
                />
            )}
        </Menu.MenuGroup>
    );
}
