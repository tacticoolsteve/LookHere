import assert from "node:assert/strict";
import { test } from "node:test";
import { Menu } from "@webpack/common";

import type { HostSnapshot } from "../../plugin/host";
import { buildStreamMenuItems, type StreamMenuActions } from "../../plugin/ui/streamMenuItems";

const ELEMENT = Symbol.for("react.element");
const FRAGMENT = Symbol.for("react.fragment");

interface MenuElement {
    type: any;
    props: Record<string, any>;
}

// Mirrors Discord's Menu API: only its own item/group components may appear as children.
const ALLOWED_TYPES = new Set<any>([
    Menu.MenuGroup,
    Menu.MenuItem,
    Menu.MenuCheckboxItem,
    Menu.MenuRadioItem,
    Menu.MenuSeparator
]);

function flatten(value: any): any[] {
    // React.Children.toArray drops null, undefined and booleans before Discord validates the children.
    if (value == null || typeof value === "boolean") return [];
    if (Array.isArray(value)) return value.flatMap(flatten);
    assert.equal(typeof value, "object", "menu children must be React elements");
    assert.equal(value.$$typeof, ELEMENT, "menu children must be React elements");
    if (value.type === FRAGMENT) return flatten(value.props.children);
    return [value];
}

function collectMenuElements(value: any, out: MenuElement[] = []): MenuElement[] {
    for (const el of flatten(value)) {
        assert.ok(
            ALLOWED_TYPES.has(el.type),
            `Discord's Menu API would reject child type: ${el.type?.name ?? String(el.type)}`
        );
        out.push(el);
        if ((el.type === Menu.MenuGroup || el.type === Menu.MenuItem) && el.props.children !== undefined) {
            collectMenuElements(el.props.children, out);
        }
    }
    return out;
}

function makeSnapshot(overrides: Partial<HostSnapshot> = {}): HostSnapshot {
    return {
        active: true,
        status: "connected",
        streamKey: "guild1:chan1:owner1",
        config: { enabled: true, access: "code", maxPointers: 4, cursorTimeoutMs: 2500 },
        joinCode: "ABCD1234",
        viewers: new Map([["v1", {}], ["v2", {}]]),
        pointingCount: 1,
        error: null,
        overlayActive: false,
        overlayError: null,
        nativeAvailable: true,
        ...overrides
    } as HostSnapshot;
}

function makeActions(calls: string[]): StreamMenuActions {
    return {
        setEnabled: enabled => calls.push(`enabled:${enabled}`),
        setAccess: access => calls.push(`access:${access}`),
        setMaxPointers: maxPointers => calls.push(`max-pointers:${maxPointers}`),
        copyJoinCode: code => calls.push(`copy:${code}`),
        toggleOverlay: () => calls.push("toggle-overlay"),
        clearPointers: () => calls.push("clear-pointers"),
        retry: () => calls.push("retry")
    };
}

test("stream menu contains only Discord Menu elements and wires actions", () => {
    const calls: string[] = [];
    const items = collectMenuElements(buildStreamMenuItems(makeSnapshot(), makeActions(calls)));
    const byId = (id: string) => {
        const matches = items.filter(item => item.props.id === id);
        assert.equal(matches.length, 1, `expected exactly one menu item with id ${id}`);
        return matches[0]!;
    };

    assert.equal(byId("lh-header").props.hint, "Live · 2 watching");
    assert.equal(items.some(item => "dontCloseOnAction" in item.props), false);

    const enabled = byId("lh-enabled");
    assert.equal(enabled.props.checked, true);
    enabled.props.action();
    assert.equal(calls.at(-1), "enabled:false");

    assert.equal(byId("lh-access-code").props.checked, true);
    byId("lh-access-open").props.action();
    assert.equal(calls.at(-1), "access:open");
    assert.equal(byId("lh-access-locked").props.checked, false);

    assert.equal(byId("lh-max-4").props.checked, true);
    byId("lh-max-16").props.action();
    assert.equal(calls.at(-1), "max-pointers:16");

    const copy = byId("lh-copy-code");
    assert.equal(copy.props.hint, "ABCD1234");
    copy.props.action();
    assert.equal(calls.at(-1), "copy:ABCD1234");

    const overlay = byId("lh-overlay");
    assert.equal(overlay.props.checked, false);
    assert.equal(overlay.props.hint, "Show pointers over your shared screen or app");
    overlay.props.action();
    assert.equal(calls.at(-1), "toggle-overlay");

    const clear = byId("lh-clear");
    assert.equal(clear.props.hint, "1 pointing");
    clear.props.action();
    assert.equal(calls.at(-1), "clear-pointers");

    assert.equal(items.some(item => item.props.id === "lh-retry"), false);
});

test("stream menu returns nothing until Discord's menu components are registered", () => {
    const calls: string[] = [];
    const saved = Menu.MenuGroup;
    delete (Menu as any).MenuGroup;
    try {
        assert.equal(buildStreamMenuItems(makeSnapshot(), makeActions(calls)), null);
    } finally {
        Menu.MenuGroup = saved;
    }
});

test("stream menu shows the connection error and retry action when no session is active", () => {
    const calls: string[] = [];
    const snapshot = makeSnapshot({
        active: false,
        status: "error",
        config: { enabled: true, access: "open", maxPointers: 8, cursorTimeoutMs: 2500 },
        joinCode: "",
        viewers: new Map(),
        pointingCount: 0,
        error: "Cannot reach the LookHere relay. Retrying…"
    });
    const items = collectMenuElements(buildStreamMenuItems(snapshot, makeActions(calls)));
    const retry = items.find(item => item.props.id === "lh-retry");
    assert.ok(retry, "retry item must be present in the error state");
    assert.equal(items.find(item => item.props.id === "lh-header")!.props.hint, "Cannot reach the LookHere relay. Retrying…");
    assert.equal(retry.props.disabled, false);
    retry.props.action();
    assert.deepEqual(calls, ["retry"]);
    assert.equal(items.some(item => item.props.id === "lh-enabled"), false);
    assert.equal(items.some(item => item.props.id === "lh-copy-code"), false);
});
