import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { test } from "node:test";

import {
    SOCKET_URL,
    isAccessMode,
    normalizeRelayUrl,
    paletteColorFor,
    POINTER_PALETTE,
    roundCoordinate,
    validateWebSocketUrl
} from "../../plugin/protocol";
import { remoteStore } from "../../plugin/remote";
import { discoveryKeyFor } from "../../plugin/streamContext";

test("relay URL helpers normalize valid URLs and reject unsafe input", () => {
    assert.equal(normalizeRelayUrl("https://Relay.Example.com/"), "https://relay.example.com");
    assert.equal(normalizeRelayUrl("  http://127.0.0.1:8787/base///  "), "http://127.0.0.1:8787/base");
    assert.throws(() => normalizeRelayUrl("ftp://example.com"));
    assert.throws(() => normalizeRelayUrl("https://user:pass@example.com"));
    assert.throws(() => normalizeRelayUrl("not a url"));

    assert.equal(validateWebSocketUrl(SOCKET_URL), SOCKET_URL);
    assert.throws(() => validateWebSocketUrl("wss://relay.example/ws"));
    assert.throws(() => validateWebSocketUrl(SOCKET_URL.replace("wss:", "ws:")));
    assert.throws(() => validateWebSocketUrl("https://relay.example/ws"));
    assert.throws(() => validateWebSocketUrl("wss://user:pass@relay.example/ws"));
});

test("coordinate and palette helpers stay in range and deterministic", () => {
    assert.equal(roundCoordinate(0.123456), 0.1235);
    assert.equal(roundCoordinate(-5), 0);
    assert.equal(roundCoordinate(5), 1);
    assert.equal(isAccessMode("open"), true);
    assert.equal(isAccessMode("code"), true);
    assert.equal(isAccessMode("locked"), true);
    assert.equal(isAccessMode("admin"), false);

    assert.equal(new Set(POINTER_PALETTE).size, POINTER_PALETTE.length);
    assert.ok(POINTER_PALETTE.length >= 32);
    const color = paletteColorFor("viewer-1");
    assert.ok((POINTER_PALETTE as readonly string[]).includes(color));
    assert.equal(paletteColorFor("viewer-1"), color);
});

test("discoveryKeyFor hashes Discord IDs and never emits raw IDs", async () => {
    const expected = (input: string) =>
        createHash("sha256").update(input, "utf8").digest().subarray(0, 16).toString("base64url");

    assert.equal(await discoveryKeyFor(null, "chan1", "owner1"), expected("lookhere:v1:dm:chan1:owner1"));
    assert.equal(await discoveryKeyFor("guild9", "chan1", "owner1"), expected("lookhere:v1:guild9:chan1:owner1"));

    const a = await discoveryKeyFor("guild9", "chan1", "owner1");
    const b = await discoveryKeyFor("guild9", "chan1", "owner2");
    assert.notEqual(a, b);
    assert.equal(a.length, 22);
    assert.equal(a.includes("owner1") || a.includes("guild9") || a.includes("chan1"), false);
});

test("remoteStore tracks viewers, pointers, pings and pruning", () => {
    remoteStore.reset();
    let notifications = 0;
    const unsubscribe = remoteStore.subscribe(() => notifications++);

    remoteStore.setViewers([{ id: "a", name: "Alice", color: "#EB459E" }]);
    remoteStore.updatePointer("a", 0.25, 0.75, 1000);
    assert.equal(notifications, 1);
    assert.equal(remoteStore.pointers.size, 1);
    const pointer = remoteStore.pointers.get("a")!;
    assert.equal(pointer.name, "Alice");
    assert.equal(pointer.color, "#EB459E");
    assert.deepEqual(pointer.samples[0], { x: 0.25, y: 0.75, at: 1000 });

    remoteStore.upsertViewer({ id: "a", name: "Alice B", color: "#00A8FC" });
    assert.equal(remoteStore.pointers.get("a")!.color, "#00A8FC");
    assert.equal(remoteStore.pointers.get("a")!.name, "Alice B");

    remoteStore.updatePointer("b", 0.1, 0.2, 1000);
    assert.equal(remoteStore.pointers.get("b")!.name, "Viewer");
    assert.ok((POINTER_PALETTE as readonly string[]).includes(remoteStore.pointers.get("b")!.color));

    remoteStore.addPing("a", 0.5, 0.5, 1, 1000);
    assert.equal(remoteStore.pings.length, 1);
    assert.equal(remoteStore.pings[0]!.color, "#00A8FC");

    remoteStore.hidePointer("a");
    assert.equal(remoteStore.pointers.has("a"), false);
    remoteStore.hidePointer("a");
    assert.equal(remoteStore.pointers.has("a"), false);

    // Ping lifetime is 1500 ms; b's pointer TTL is cursorTimeoutMs (2500) + 600 ms.
    assert.equal(remoteStore.prune(2000), false);
    assert.equal(remoteStore.prune(2600), true);
    assert.equal(remoteStore.pings.length, 0);
    assert.equal(remoteStore.pointers.has("b"), true);
    assert.equal(remoteStore.prune(3700), false);
    assert.equal(remoteStore.prune(4200), true);
    assert.equal(remoteStore.pointers.has("b"), false);

    remoteStore.setCursorTimeout(50);
    assert.equal(remoteStore.cursorTimeoutMs, 1000);
    remoteStore.setCursorTimeout(50000);
    assert.equal(remoteStore.cursorTimeoutMs, 10000);

    remoteStore.addPing("a", 0.5, 0.5, 1, 3000);
    remoteStore.removeViewer("a");
    assert.equal(remoteStore.pings.length, 0);

    remoteStore.replacePointers([
        { id: "x", x: 0.4, y: 0.6 },
        { id: "y", x: Number.NaN, y: 0.2 }
    ], 4000);
    assert.equal(remoteStore.pointers.size, 1);
    assert.equal(remoteStore.pointers.get("x")!.name, "Viewer");

    remoteStore.reset();
    assert.equal(remoteStore.pointers.size, 0);
    assert.equal(remoteStore.pings.length, 0);
    unsubscribe();
});
