import assert from "node:assert/strict";
import { randomBytes } from "node:crypto";
import { connect } from "node:net";
import test, { type TestContext } from "node:test";
import { WebSocket, WebSocketServer } from "ws";

import { createDiscordIntegration, DiscordBot, verifyDiscordToken, VoiceDirectory } from "../src/discord.js";
import { LIMITS, PALETTE } from "../src/protocol.js";
import { createLookHereServer, type LookHereServer, type LookHereServerOptions } from "../src/server.js";

interface Started {
    relay: LookHereServer;
    base: string;
    wsUrl: string;
    port: number;
}

async function startRelay(t: TestContext, options: LookHereServerOptions = {}): Promise<Started> {
    const relay = createLookHereServer({ heartbeatMs: 10000, ...options });
    const port = await relay.listen(0, "127.0.0.1");
    t.after(async () => { await relay.close(); });
    return { relay, base: `http://127.0.0.1:${port}`, wsUrl: `ws://127.0.0.1:${port}/ws`, port };
}

async function post(base: string, path: string, body: unknown, headers: Record<string, string> = {}): Promise<{ status: number; json: any; }> {
    const res = await fetch(base + path, {
        method: "POST",
        headers: { "content-type": "application/json", ...headers },
        body: typeof body === "string" ? body : JSON.stringify(body)
    });
    const text = await res.text();
    let json: any = null;
    try { json = text ? JSON.parse(text) : null; } catch { json = text; }
    return { status: res.status, json };
}

function discoveryKey(): string {
    return randomBytes(18).toString("base64url");
}

interface Waiter {
    predicate: (msg: any) => boolean;
    resolve: (msg: any) => void;
    reject: (err: Error) => void;
    timer: NodeJS.Timeout;
    where: string;
}

class Client {
    readonly ws: WebSocket;
    ready: any = null;
    closeInfo: { code: number; reason: string; } | null = null;
    private readonly queue: any[] = [];
    private readonly waiters: Waiter[] = [];
    private readonly all: any[] = [];

    private constructor(ws: WebSocket) {
        this.ws = ws;
        ws.on("message", raw => {
            const msg = JSON.parse(raw.toString());
            this.all.push(msg);
            const index = this.waiters.findIndex(w => w.predicate(msg));
            if (index >= 0) {
                const [waiter] = this.waiters.splice(index, 1);
                if (waiter) {
                    clearTimeout(waiter.timer);
                    waiter.resolve(msg);
                }
            } else {
                this.queue.push(msg);
            }
        });
        ws.on("close", (code, reason) => {
            this.closeInfo = { code, reason: reason.toString() };
            for (const waiter of this.waiters.splice(0)) {
                clearTimeout(waiter.timer);
                waiter.reject(new Error(`socket closed before matching message: ${code} ${reason.toString()}`));
            }
        });
    }

    static async open(url: string): Promise<Client> {
        const ws = new WebSocket(url);
        const client = new Client(ws);
        await new Promise<void>((resolve, reject) => {
            ws.once("open", () => resolve());
            ws.once("error", reject);
        });
        return client;
    }

    static async authed(url: string, auth: Record<string, unknown>): Promise<Client> {
        const client = await Client.open(url);
        client.send({ t: "auth", ...auth });
        client.ready = await client.waitFor("ready");
        return client;
    }

    send(message: Record<string, unknown>): void {
        this.ws.send(JSON.stringify(message));
    }

    waitFor<T = any>(predicate: string | ((msg: any) => boolean), timeoutMs = 1500): Promise<T> {
        const fn = typeof predicate === "string" ? (m: any) => m.t === predicate : predicate;
        const index = this.queue.findIndex(fn);
        if (index >= 0) {
            const [msg] = this.queue.splice(index, 1);
            return Promise.resolve(msg);
        }
        if (this.closeInfo) return Promise.reject(new Error(`socket already closed: ${this.closeInfo.code}`));
        const where = new Error().stack ?? "";
        return new Promise<T>((resolve, reject) => {
            const timer = setTimeout(() => {
                const i = this.waiters.findIndex(w => w.timer === timer);
                if (i >= 0) this.waiters.splice(i, 1);
                reject(new Error(`timed out waiting for websocket message; queued=${JSON.stringify(this.queue)}\n${where}`));
            }, timeoutMs);
            this.waiters.push({ predicate: fn, resolve, reject, timer, where });
        });
    }

    async expectNo(predicate: string | ((msg: any) => boolean), waitMs = 120): Promise<void> {
        const fn = typeof predicate === "string" ? (m: any) => m.t === predicate : predicate;
        await new Promise(resolve => setTimeout(resolve, waitMs));
        assert.equal(this.queue.some(fn), false, `unexpected message in queue: ${JSON.stringify(this.queue)}`);
    }

    received(predicate: string | ((msg: any) => boolean)): boolean {
        const fn = typeof predicate === "string" ? (m: any) => m.t === predicate : predicate;
        return this.all.some(fn);
    }

    async waitClosed(timeoutMs = 1500): Promise<{ code: number; reason: string; }> {
        if (this.closeInfo) return this.closeInfo;
        return new Promise((resolve, reject) => {
            const timer = setTimeout(() => reject(new Error("timed out waiting for close")), timeoutMs);
            this.ws.once("close", (code, reason) => {
                clearTimeout(timer);
                resolve({ code, reason: reason.toString() });
            });
        });
    }

    close(): void {
        if (this.ws.readyState === WebSocket.OPEN || this.ws.readyState === WebSocket.CONNECTING) this.ws.close();
    }

    terminate(): void {
        this.ws.terminate();
    }
}

test("health and service endpoints are UptimeRobot compatible", async t => {
    const { relay, base } = await startRelay(t);
    const health = await fetch(`${base}/health`);
    assert.equal(health.status, 200);
    assert.match(health.headers.get("content-type") ?? "", /application\/json/);
    assert.equal(health.headers.get("cache-control"), "no-store");
    const body = await health.json();
    assert.equal(body.status, "ok");
    assert.equal(body.service, "lookhere-relay");
    assert.equal(body.version, "0.6.2");
    assert.equal(body.sessions, 0);
    assert.equal(body.connections, 0);

    const root = await fetch(`${base}/`);
    assert.equal(root.status, 200);
    assert.equal((await root.json()).websocket, "/ws");
    assert.equal(relay.sessionCount(), 0);
});

test("relays pointers, hides, pings and overlay state", async t => {
    const { base, wsUrl, relay } = await startRelay(t);
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", {
        discoveryKey: key,
        config: { maxPointers: 4, cursorTimeoutMs: 1500 }
    });
    assert.equal(created.status, 201);
    assert.match(created.json.joinCode, /^[A-Z2-9]{4}-[A-Z2-9]{4}$/);
    assert.ok(created.json.hostToken.length >= 40);
    assert.ok(created.json.overlayToken.length >= 40);
    assert.equal(created.json.wsUrl, wsUrl);
    assert.equal(created.json.config.maxPointers, 4);

    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });
    assert.equal(host.ready.role, "host");
    assert.equal(host.ready.joinCode, created.json.joinCode);
    assert.equal(host.ready.config.cursorTimeoutMs, 1500);
    assert.equal(relay.sessionCount(), 1);

    const joined1 = await post(base, "/api/sessions/join", { discoveryKey: key, name: "  Alice\u0000  " });
    const joined2 = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Bob" });
    assert.equal(joined1.status, 200);
    assert.equal(joined2.status, 200);
    assert.equal(joined1.json.canPoint, true);
    assert.equal(joined1.json.codeRequired, false);
    assert.notEqual(joined1.json.viewerToken, joined2.json.viewerToken);

    const v1 = await Client.authed(wsUrl, { role: "viewer", sessionId: joined1.json.sessionId, token: joined1.json.viewerToken });
    const v2 = await Client.authed(wsUrl, { role: "viewer", sessionId: joined2.json.sessionId, token: joined2.json.viewerToken, cursorColor: "#FF63B4" });
    assert.equal(v1.ready.self.name, "Alice");
    assert.equal(v2.ready.self.name, "Bob");
    assert.equal(v2.ready.self.color, "#FF63B4");
    assert.notEqual(v1.ready.self.color, v2.ready.self.color);
    assert.ok(PALETTE.includes(v1.ready.self.color));
    assert.equal(v1.ready.canPoint, true);
    assert.equal(v1.ready.pointers.length, 0);
    const v1Id = v1.ready.self.id;
    const v2Id = v2.ready.self.id;

    const join1 = await host.waitFor("join");
    assert.equal(join1.viewer.name, "Alice");
    const bob = await host.waitFor(m => m.t === "join" && m.viewer.name === "Bob");
    assert.equal(bob.viewer.color, "#FF63B4");

    const overlay = await Client.authed(wsUrl, { role: "overlay", sessionId: created.json.sessionId, token: created.json.overlayToken });
    assert.equal(overlay.ready.role, "overlay");
    assert.equal(overlay.ready.viewers.length, 2);
    assert.equal(overlay.ready.viewers.find((v: { id: string }) => v.id === v2Id).color, "#FF63B4");

    v1.send({ t: "p", x: 0.123456, y: 0.98765 });
    const pointer = await host.waitFor("p");
    assert.equal(pointer.id, v1Id);
    assert.equal(pointer.x, 0.1235);
    assert.equal(pointer.y, 0.9877);
    await v2.waitFor("p");
    await overlay.waitFor("p");
    await v1.expectNo("p");
    const count = await host.waitFor("count");
    assert.equal(count.pointing, 1);

    // Out-of-range coordinates are ignored.
    v1.send({ t: "p", x: 1.2, y: -0.2 });
    await host.expectNo(m => m.t === "p" && m.x > 1);

    v1.send({ t: "h" });
    assert.equal((await host.waitFor("h")).id, v1Id);
    await host.waitFor(m => m.t === "count" && m.pointing === 0);

    v1.send({ t: "ping", x: 0.5, y: 0.25 });
    const ping = await host.waitFor("ping");
    assert.equal(ping.x, 0.5);
    assert.equal(ping.y, 0.25);
    assert.equal(ping.n, 1);
    await v2.waitFor("ping");
    await overlay.waitFor("ping");

    // Overlay tokens are receive-only.
    overlay.send({ t: "config", enabled: false });
    overlay.send({ t: "p", x: 0.5, y: 0.5 });
    await host.expectNo(m => m.t === "p" && m.x === 0.5);
    const stillEnabled = await v1.waitFor(m => m.t === "state" && m.enabled !== undefined).catch(() => null);
    assert.equal(stillEnabled, null);

    // Host clears all pointers.
    v2.send({ t: "p", x: 0.2, y: 0.2 });
    await host.waitFor(m => m.t === "p" && m.id === v2Id);
    host.send({ t: "clear" });
    await v2.waitFor("clear");
    await overlay.waitFor("clear");

    // A viewer that joins later gets active pointers in the ready snapshot.
    v2.send({ t: "p", x: 0.33, y: 0.66 });
    await host.waitFor(m => m.t === "p" && m.id === v2Id && m.x === 0.33);
    const joined3 = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Carol" });
    const v3 = await Client.authed(wsUrl, { role: "viewer", sessionId: joined3.json.sessionId, token: joined3.json.viewerToken });
    assert.equal(v3.ready.pointers.length, 1);
    assert.equal(v3.ready.pointers[0].id, v2Id);

    host.close();
    v1.close();
    v2.close();
    v3.close();
    overlay.close();
});

test("enforces pause, lock, invite code and pointer limits", async t => {
    const { base, wsUrl } = await startRelay(t);
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", {
        discoveryKey: key,
        config: { enabled: true, access: "open", maxPointers: 1, cursorTimeoutMs: 1500 }
    });
    assert.equal(created.status, 201);
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });

    const joinA = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Alice" });
    assert.equal(joinA.status, 200);
    const a = await Client.authed(wsUrl, { role: "viewer", sessionId: joinA.json.sessionId, token: joinA.json.viewerToken });
    assert.equal(a.ready.canPoint, true);
    assert.equal(a.ready.codeRequired, false);
    const aId = a.ready.self.id;
    await host.waitFor(m => m.t === "join" && m.viewer.name === "Alice");

    // Pause: existing viewers stay connected and become read-only.
    host.send({ t: "config", enabled: false });
    const paused = await a.waitFor(m => m.t === "state" && m.enabled === false);
    assert.equal(paused.canPoint, false);
    a.send({ t: "p", x: 0.5, y: 0.5 });
    assert.equal((await a.waitFor("deny")).reason, "not_allowed");
    await host.expectNo("p");

    // Enable + lock: connected viewers are still read-only.
    host.send({ t: "config", enabled: true, access: "locked" });
    const lockedState = await a.waitFor(m => m.t === "state" && m.access === "locked");
    assert.equal(lockedState.canPoint, false);
    a.send({ t: "p", x: 0.4, y: 0.4 });
    assert.equal((await a.waitFor("deny")).reason, "not_allowed");
    await host.expectNo("p");

    // Invite-code mode: omitted code gives a read-only connection; wrong code is 403.
    host.send({ t: "config", access: "code" });
    const codeState = await a.waitFor(m => m.t === "state" && m.access === "code");
    assert.equal(codeState.canPoint, false);
    assert.equal(codeState.codeRequired, true);

    const joinNoCode = await post(base, "/api/sessions/join", { discoveryKey: key, name: "NoCode" });
    assert.equal(joinNoCode.status, 200);
    assert.equal(joinNoCode.json.canPoint, false);
    assert.equal(joinNoCode.json.codeRequired, true);
    const noCode = await Client.authed(wsUrl, { role: "viewer", sessionId: joinNoCode.json.sessionId, token: joinNoCode.json.viewerToken });
    assert.equal(noCode.ready.canPoint, false);
    assert.equal(noCode.ready.codeRequired, true);

    const wrong = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Wrong", code: "AAAA-AAAA" });
    assert.equal(wrong.status, 403);
    assert.equal(wrong.json.error, "invalid_code");

    const joinCoded = await post(base, "/api/sessions/join", {
        discoveryKey: key,
        name: "Coded",
        code: created.json.joinCode.toLowerCase().replace("-", " ")
    });
    assert.equal(joinCoded.status, 200, JSON.stringify(joinCoded.json));
    assert.equal(joinCoded.json.canPoint, true);
    assert.equal(joinCoded.json.codeRequired, false);
    const coded = await Client.authed(wsUrl, { role: "viewer", sessionId: joinCoded.json.sessionId, token: joinCoded.json.viewerToken });
    const codedId = coded.ready.self.id;
    assert.equal(coded.ready.canPoint, true);

    // Unverified viewers remain read-only in invite-code mode.
    a.send({ t: "p", x: 0.6, y: 0.6 });
    assert.equal((await a.waitFor("deny")).reason, "not_allowed");
    await host.expectNo(m => m.t === "p" && m.id === aId);

    // Pointer limit: maxPointers is 1, so the first active pointer wins.
    coded.send({ t: "p", x: 0.3, y: 0.3 });
    assert.equal((await host.waitFor(m => m.t === "p" && m.id === codedId)).x, 0.3);
    const joinLimit = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Second", code: created.json.joinCode });
    assert.equal(joinLimit.status, 200);
    assert.equal(joinLimit.json.canPoint, true);
    const second = await Client.authed(wsUrl, { role: "viewer", sessionId: joinLimit.json.sessionId, token: joinLimit.json.viewerToken });
    second.send({ t: "p", x: 0.7, y: 0.7 });
    assert.equal((await second.waitFor("deny")).reason, "max_pointers");
    await host.expectNo(m => m.t === "p" && m.id === second.ready.self.id);

    // After the active pointer hides, the second viewer can take the slot.
    coded.send({ t: "h" });
    await host.waitFor(m => m.t === "h" && m.id === codedId);
    second.send({ t: "p", x: 0.7, y: 0.7 });
    await host.waitFor(m => m.t === "p" && m.id === second.ready.self.id && m.x === 0.7);

    // Opening access upgrades unverified viewers on the existing connection.
    host.send({ t: "config", access: "open", maxPointers: 2 });
    await coded.waitFor(m => m.t === "state" && m.access === "open" && m.maxPointers === 2);
    await host.waitFor("clear");
    const reopened = await noCode.waitFor(m => m.t === "state" && m.access === "open" && m.codeRequired === false);
    assert.equal(reopened.canPoint, true);
    const noCodeId = noCode.ready.self.id;
    coded.send({ t: "p", x: 0.2, y: 0.2 });
    await host.waitFor(m => m.t === "p" && m.id === codedId && m.x === 0.2);
    noCode.send({ t: "p", x: 0.8, y: 0.8 });
    await host.waitFor(m => m.t === "p" && m.id === noCodeId && m.x === 0.8);

    host.close();
    a.close();
    noCode.close();
    coded.close();
    second.close();
});

test("viewer grace keeps identity for reconnects and removes stale viewers", async t => {
    const { base, wsUrl } = await startRelay(t, { viewerGraceMs: 90 });
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key });
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });

    const joined = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Reconnector" });
    const v1 = await Client.authed(wsUrl, { role: "viewer", sessionId: joined.json.sessionId, token: joined.json.viewerToken });
    const firstJoin = await host.waitFor("join");
    assert.equal(firstJoin.viewer.name, "Reconnector");
    v1.send({ t: "p", x: 0.25, y: 0.75 });
    await host.waitFor("p");

    v1.terminate();
    await host.waitFor("h");
    assert.equal((await host.waitFor("leave")).id, v1.ready.self.id);
    const v2 = await Client.authed(wsUrl, { role: "viewer", sessionId: joined.json.sessionId, token: joined.json.viewerToken });
    await host.waitFor("join");
    // Reconnect within the grace window; viewer must not be dropped afterwards.
    await new Promise(resolve => setTimeout(resolve, 140));
    assert.equal(v2.ready.self.id, v1.ready.self.id);
    await host.expectNo("leave");

    // Disconnect for real and wait past the grace window.
    v2.terminate();
    const leave = await host.waitFor("leave", 1000);
    assert.equal(leave.id, v1.ready.self.id);
    host.close();
});

test("host grace allows reconnect and ends the session when the host stays gone", async t => {
    const { relay, base, wsUrl } = await startRelay(t, { hostGraceMs: 100, viewerGraceMs: 80 });
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key });
    const host1 = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });

    const joined = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Viewer" });
    const viewer = await Client.authed(wsUrl, { role: "viewer", sessionId: joined.json.sessionId, token: joined.json.viewerToken });
    assert.equal(viewer.ready.canPoint, true);

    host1.terminate();
    const paused = await viewer.waitFor(m => m.t === "state" && m.hostConnected === false);
    assert.equal(paused.canPoint, false);
    await viewer.waitFor("clear");

    // Reconnect before the grace timer expires.
    const host2 = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });
    const resumed = await viewer.waitFor(m => m.t === "state" && m.hostConnected === true);
    assert.equal(resumed.canPoint, true);
    await new Promise(resolve => setTimeout(resolve, 150));
    assert.equal(relay.sessionCount(), 1);

    host2.terminate();
    const end = await viewer.waitFor("end", 1000);
    assert.equal(end.reason, "host_timeout");
    assert.equal((await viewer.waitClosed()).code, 4004);
    assert.equal(relay.sessionCount(), 0);
    const gone = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Late" });
    assert.equal(gone.status, 404);
});

test("ending a session closes peers and rejects stale tokens", async t => {
    const { relay, base, wsUrl } = await startRelay(t);
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key });
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });
    const joined = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Viewer" });
    const viewer = await Client.authed(wsUrl, { role: "viewer", sessionId: joined.json.sessionId, token: joined.json.viewerToken });
    const overlay = await Client.authed(wsUrl, { role: "overlay", sessionId: created.json.sessionId, token: created.json.overlayToken });

    host.send({ t: "end" });
    assert.equal((await viewer.waitFor("end")).reason, "host_ended");
    assert.equal((await overlay.waitFor("end")).reason, "host_ended");
    assert.equal((await viewer.waitClosed()).code, 4004);
    assert.equal((await overlay.waitClosed()).code, 4004);
    assert.equal((await host.waitClosed()).code, 4004);
    assert.equal(relay.sessionCount(), 0);

    const stale = await Client.open(wsUrl);
    stale.send({ t: "auth", role: "viewer", sessionId: created.json.sessionId, token: joined.json.viewerToken });
    assert.equal((await stale.waitClosed()).code, 4004);
    const late = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Late" });
    assert.equal(late.status, 404);
});

test("authenticates tokens, rejects bad input and locks out code guessing", async t => {
    const { relay, base, wsUrl } = await startRelay(t, { authTimeoutMs: 80 });
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key });
    assert.equal(created.status, 201);

    assert.equal((await post(base, "/api/sessions", { discoveryKey: key })).status, 409);
    assert.equal((await post(base, "/api/sessions", { discoveryKey: "short" })).status, 400);
    assert.equal((await post(base, "/api/sessions", { discoveryKey: discoveryKey(), config: { access: "everyone" } })).status, 400);

    const wrongType = await fetch(`${base}/api/sessions`, { method: "POST", headers: { "content-type": "text/plain" }, body: "{}" });
    assert.equal(wrongType.status, 415);
    const tooBig = await post(base, "/api/sessions", { discoveryKey: discoveryKey(), pad: "x".repeat(5000) });
    assert.equal(tooBig.status, 413);
    const badJson = await post(base, "/api/sessions", "{");
    assert.equal(badJson.status, 400);

    const beforeHost = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Early" });
    assert.equal(beforeHost.status, 404);

    const badHost = await Client.open(wsUrl);
    badHost.send({ t: "auth", role: "host", sessionId: created.json.sessionId, token: "x".repeat(43) });
    assert.equal((await badHost.waitClosed()).code, 4001);

    const noAuth = await Client.open(wsUrl);
    assert.equal((await noAuth.waitClosed()).code, 4008);

    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });
    host.send({ t: "config", access: "code" });
    await host.waitFor(m => m.t === "state" && m.access === "code");
    for (let i = 0; i < LIMITS.failedCodeLimit; i++) {
        const wrong = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Guess", code: "AAAA-AAAA" });
        assert.equal(wrong.status, 403);
    }
    const blocked = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Guess", code: created.json.joinCode });
    assert.equal(blocked.status, 429);
    assert.equal(blocked.json.error, "too_many_attempts");

    const port = (relay.server.address() as { port: number; }).port;
    const otherPath = new WebSocket(`ws://127.0.0.1:${port}/nope`);
    const err = await new Promise<Error>(resolve => otherPath.once("error", resolve));
    assert.match(String(err), /404|Unexpected server response/);

    host.close();
});

test("closes flooding sockets with the rate limit code", async t => {
    const { base, wsUrl } = await startRelay(t);
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key });
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });
    const joined = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Flood" });
    const viewer = await Client.authed(wsUrl, { role: "viewer", sessionId: joined.json.sessionId, token: joined.json.viewerToken });

    for (let i = 0; i < 100; i++) viewer.send({ t: "ping", x: 0.5, y: 0.5 });
    const closed = await viewer.waitClosed(1500);
    assert.equal(closed.code, 4002);
    host.close();
});

test("palette has enough unique colors for a full session", () => {
    assert.equal(new Set(PALETTE).size, PALETTE.length);
    assert.ok(PALETTE.length >= LIMITS.maxViewersPerSession);
});

test("rejects a malformed WebSocket upgrade target without crashing", async t => {
    const { relay, base, wsUrl } = await startRelay(t);
    const port = (relay.server.address() as { port: number; }).port;
    const reply = await new Promise<string>((resolve, reject) => {
        const socket = connect(port, "127.0.0.1", () => {
            socket.write(
                "GET // HTTP/1.1\r\n" +
                "Host: localhost\r\n" +
                "Connection: Upgrade\r\n" +
                "Upgrade: websocket\r\n" +
                "Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n" +
                "Sec-WebSocket-Version: 13\r\n\r\n"
            );
        });
        let data = "";
        socket.setEncoding("utf8");
        socket.on("data", chunk => { data += chunk; });
        socket.on("close", () => resolve(data));
        socket.on("error", reject);
        const timer = setTimeout(() => {
            socket.destroy();
            resolve(data);
        }, 1500);
        timer.unref?.();
    });
    assert.match(reply, /^HTTP\/1\.1 400 /);

    const health = await fetch(`${base}/health`);
    assert.equal(health.status, 200);
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key });
    assert.equal(created.status, 201);
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });
    host.close();
});

test("scopes invite-code lockout per client and keeps read-only joins available", async t => {
    const { base, wsUrl } = await startRelay(t, { trustProxy: true });
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key, config: { access: "code" } });
    assert.equal(created.status, 201);
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });

    const guesser = { "x-forwarded-for": "203.0.113.7" };
    for (let i = 0; i < LIMITS.failedCodeLimit; i++) {
        const wrong = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Guess", code: "AAAA-AAAA" }, guesser);
        assert.equal(wrong.status, 403);
    }
    const locked = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Guess", code: created.json.joinCode }, guesser);
    assert.equal(locked.status, 429);
    assert.equal(locked.json.error, "too_many_attempts");

    const readOnly = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Watching" }, guesser);
    assert.equal(readOnly.status, 200);
    assert.equal(readOnly.json.canPoint, false);
    assert.equal(readOnly.json.codeRequired, true);

    const otherClient = { "x-forwarded-for": "198.51.100.9" };
    const allowed = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Allowed", code: created.json.joinCode }, otherClient);
    assert.equal(allowed.status, 200);
    assert.equal(allowed.json.canPoint, true);
    const viewer = await Client.authed(wsUrl, { role: "viewer", sessionId: allowed.json.sessionId, token: allowed.json.viewerToken });
    assert.equal(viewer.ready.canPoint, true);

    host.close();
    viewer.close();
});

test("unconnected join placeholders do not consume session capacity", async t => {
    const { base, wsUrl } = await startRelay(t, { maxViewersPerSession: 2, viewerGraceMs: 2000 });
    const key = discoveryKey();
    const created = await post(base, "/api/sessions", { discoveryKey: key });
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken });

    const pending1 = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Pending1" });
    const pending2 = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Pending2" });
    assert.equal(pending1.status, 200);
    assert.equal(pending2.status, 200);

    const real = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Real" });
    assert.equal(real.status, 200);
    const viewer = await Client.authed(wsUrl, { role: "viewer", sessionId: real.json.sessionId, token: real.json.viewerToken });
    assert.equal(viewer.ready.self.name, "Real");

    const stale = await Client.open(wsUrl);
    stale.send({ t: "auth", role: "viewer", sessionId: pending1.json.sessionId, token: pending1.json.viewerToken });
    assert.equal((await stale.waitClosed()).code, 4001);

    const second = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Second" });
    assert.equal(second.status, 200);
    const viewer2 = await Client.authed(wsUrl, { role: "viewer", sessionId: second.json.sessionId, token: second.json.viewerToken });
    assert.equal(viewer2.ready.self.name, "Second");
    assert.notEqual(viewer.ready.self.color, viewer2.ready.self.color);

    const full = await post(base, "/api/sessions/join", { discoveryKey: key, name: "Overflow" });
    assert.equal(full.status, 429);
    assert.equal(full.json.error, "session_full");

    host.close();
    viewer.close();
    viewer2.close();
});

test("isolates simultaneous sessions, rejects cross-room tokens, oversized frames and overlay writes", async t => {
    const {base, wsUrl} = await startRelay(t);
    async function room() {
        const key = discoveryKey();
        const s = (await post(base, "/api/sessions", {discoveryKey:key})).json;
        const host = await Client.authed(wsUrl,{role:"host",sessionId:s.sessionId,token:s.hostToken});
        const j = (await post(base,"/api/sessions/join",{discoveryKey:key})).json;
        return {host,s,j};
    }
    const a=await room(), b=await room();
    const wrong=await Client.open(wsUrl);
    wrong.send({t:"auth",role:"viewer",sessionId:b.s.sessionId,token:a.j.viewerToken});
    assert.equal((await wrong.waitClosed()).code,4001);
    const overlay=await Client.authed(wsUrl,{role:"overlay",sessionId:a.s.sessionId,token:a.s.overlayToken});
    overlay.send({t:"p",x:.2,y:.3});
    const viewer=await Client.authed(wsUrl,{role:"viewer",sessionId:a.s.sessionId,token:a.j.viewerToken});
    viewer.ws.send("{bad");
    viewer.send({t:"p",x:2,y:0});
    await a.host.expectNo("p");
    viewer.send({t:"p",x:.1,y:0});
    assert.equal((await a.host.waitFor("p")).x,.1);
    await b.host.expectNo("p");
    viewer.ws.send("a".repeat(LIMITS.wsPayloadBytes+1));
    assert.equal((await viewer.waitClosed()).code,1009);
    await a.host.waitFor("h");
});

test("shares host stream aspect metadata with viewers, overlays and late joiners", async t => {
    const { base, wsUrl } = await startRelay(t);
    const key = discoveryKey();
    const created = (await post(base, "/api/sessions", { discoveryKey: key })).json;
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.sessionId, token: created.hostToken });
    assert.equal(host.ready.aspect, null);

    const joined = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "Late" })).json;
    const viewer = await Client.authed(wsUrl, { role: "viewer", sessionId: created.sessionId, token: joined.viewerToken });
    assert.equal(viewer.ready.aspect, null);
    const overlay = await Client.authed(wsUrl, { role: "overlay", sessionId: created.sessionId, token: created.overlayToken });
    assert.equal(overlay.ready.aspect, null);

    // Invalid values are ignored and never reach peers.
    host.send({ t: "meta", aspect: 0 });
    host.send({ t: "meta", aspect: "1.5" });
    host.send({ t: "meta", aspect: 99 });
    await viewer.expectNo("meta");

    host.send({ t: "meta", aspect: 1.777777 });
    assert.equal((await viewer.waitFor("meta")).aspect, 1.7778);
    assert.equal((await overlay.waitFor("meta")).aspect, 1.7778);
    await host.expectNo("meta");

    // Repeating the same value is a no-op.
    host.send({ t: "meta", aspect: 1.7778 });
    await viewer.expectNo("meta");

    const lateJoin = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "Later" })).json;
    const late = await Client.authed(wsUrl, { role: "viewer", sessionId: created.sessionId, token: lateJoin.viewerToken });
    assert.equal(late.ready.aspect, 1.7778);

    // Viewers cannot set session metadata.
    viewer.send({ t: "meta", aspect: 0.5 });
    await late.expectNo("meta");
});

test("relays temporary drawing, clears it and validates drawing permissions", async t => {
    const { relay, base, wsUrl } = await startRelay(t, { drawFadeMs: 700, drawSweepMs: 20 });
    const key = discoveryKey();
    const created = (await post(base, "/api/sessions", { discoveryKey: key, config: { maxPointers: 2, cursorTimeoutMs: 1500 } })).json;
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.sessionId, token: created.hostToken });
    const overlay = await Client.authed(wsUrl, { role: "overlay", sessionId: created.sessionId, token: created.overlayToken });
    const other = (await post(base, "/api/sessions", { discoveryKey: discoveryKey() })).json;
    const otherHost = await Client.authed(wsUrl, { role: "host", sessionId: other.sessionId, token: other.hostToken });

    const joinA = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "Alice" })).json;
    const joinB = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "Bob" })).json;
    const a = await Client.authed(wsUrl, { role: "viewer", sessionId: joinA.sessionId, token: joinA.viewerToken, cursorColor: "#25D9BE" });
    const b = await Client.authed(wsUrl, { role: "viewer", sessionId: joinB.sessionId, token: joinB.viewerToken, cursorColor: "#FF63B4" });
    const aId = a.ready.self.id;
    const bId = b.ready.self.id;

    // Drawing reaches the streamer host, the host overlay and other viewers, but not the sender.
    a.send({ t: "d", s: 7, x: 0.123456, y: 0.5 });
    assert.deepEqual(await host.waitFor("d"), { t: "d", id: aId, s: 7, x: 0.1235, y: 0.5, c: "#25D9BE" });
    assert.equal((await overlay.waitFor("d")).c, "#25D9BE");
    assert.equal((await b.waitFor("d")).id, aId);
    assert.equal(relay.drawingPointCount(), 1);
    await a.expectNo("d");
    await otherHost.expectNo("d");
    assert.equal((await host.waitFor("count")).pointing, 1);

    // Drawing frames also move the viewer's pointer, so a late viewer sees the pointer snapshot.
    const lateJoin = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "Carol" })).json;
    const carol = await Client.authed(wsUrl, { role: "viewer", sessionId: lateJoin.sessionId, token: lateJoin.viewerToken });
    assert.equal(carol.ready.pointers.some((p: { id: string; }) => p.id === aId), true);

    // Duplicate consecutive points do not create duplicate frames.
    a.send({ t: "d", s: 7, x: 0.1235, y: 0.5 });
    await host.expectNo("d");
    a.send({ t: "d", s: 7, x: 0.25, y: 0.5 });
    assert.equal((await host.waitFor("d")).x, 0.25);
    await b.waitFor(m => m.t === "d" && m.x === 0.25);
    assert.equal(relay.drawingPointCount(), 2);

    // Invalid frames are ignored and hosts or overlays cannot draw.
    a.send({ t: "d", s: -1, x: 0.3, y: 0.3 });
    a.send({ t: "d", s: 7.5, x: 0.3, y: 0.3 });
    a.send({ t: "d", s: 8, x: 1.4, y: 0.3 });
    a.send({ t: "d", s: "9", x: 0.3, y: 0.3 });
    overlay.send({ t: "d", s: 1, x: 0.3, y: 0.3 });
    host.send({ t: "d", s: 1, x: 0.3, y: 0.3 });
    await host.expectNo("d");

    // A second viewer draws at the same time with an independent stroke and color.
    b.send({ t: "d", s: 0, x: 0.7, y: 0.7 });
    assert.equal((await host.waitFor(m => m.t === "d" && m.id === bId)).c, "#FF63B4");
    assert.equal((await overlay.waitFor(m => m.t === "d" && m.id === bId)).s, 0);
    assert.equal((await a.waitFor(m => m.t === "d" && m.id === bId)).s, 0);

    // Expired drawing data is removed automatically on the relay.
    await new Promise(resolve => setTimeout(resolve, 1000));
    assert.equal(relay.drawingPointCount(), 0);

    // Clear Pointers removes drawing data and tells every client to clear.
    a.send({ t: "d", s: 9, x: 0.4, y: 0.4 });
    await host.waitFor(m => m.t === "d" && m.s === 9);
    host.send({ t: "clear" });
    assert.equal((await host.waitFor("clear")).t, "clear");
    assert.equal((await overlay.waitFor("clear")).t, "clear");
    assert.equal((await a.waitFor("clear")).t, "clear");
    assert.equal((await b.waitFor("clear")).t, "clear");
    assert.equal(relay.drawingPointCount(), 0);

    // Read-only viewers cannot draw while access is locked.
    host.send({ t: "config", access: "locked" });
    await a.waitFor(m => m.t === "state" && m.access === "locked");
    a.send({ t: "d", s: 10, x: 0.5, y: 0.5 });
    assert.equal((await a.waitFor("deny")).reason, "not_allowed");
    await host.expectNo(m => m.t === "d");

    // Drawing uses the existing pointer slot limit.
    host.send({ t: "config", access: "open", maxPointers: 1 });
    await b.waitFor(m => m.t === "state" && m.access === "open" && m.maxPointers === 1);
    b.send({ t: "d", s: 1, x: 0.6, y: 0.6 });
    await host.waitFor(m => m.t === "d" && m.id === bId && m.s === 1);
    a.send({ t: "d", s: 11, x: 0.2, y: 0.2 });
    assert.equal((await a.waitFor("deny")).reason, "max_pointers");
    await host.expectNo(m => m.t === "d" && m.id === aId);

    // Disconnect cleanup removes the viewer's drawing data.
    b.terminate();
    assert.equal((await host.waitFor(m => m.t === "leave" && m.id === bId)).id, bId);
    assert.equal(relay.drawingPointCount(), 0);

    host.close();
    overlay.close();
    a.close();
    carol.close();
    otherHost.close();
});

test("host-only sessions keep drawing private to the host and overlay", async t => {
    const { base, wsUrl } = await startRelay(t);
    const key = discoveryKey();
    const created = (await post(base, "/api/sessions", { discoveryKey: key, hostOnly: true })).json;
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.sessionId, token: created.hostToken });
    const overlay = await Client.authed(wsUrl, { role: "overlay", sessionId: created.sessionId, token: created.overlayToken });
    const joinA = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "A" })).json;
    const joinB = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "B" })).json;
    const a = await Client.authed(wsUrl, { role: "viewer", sessionId: created.sessionId, token: joinA.viewerToken });
    const b = await Client.authed(wsUrl, { role: "viewer", sessionId: created.sessionId, token: joinB.viewerToken });
    a.send({ t: "d", s: 1, x: 0.25, y: 0.25 });
    assert.equal((await host.waitFor("d")).id, a.ready.self.id);
    assert.equal((await overlay.waitFor("d")).id, a.ready.self.id);
    await b.expectNo("d");
    await a.expectNo("d");
    host.close();
    overlay.close();
    a.close();
    b.close();
});

test("sustained drawing rates stay under the flood limit", async t => {
    const { base, wsUrl } = await startRelay(t);
    const key = discoveryKey();
    const created = (await post(base, "/api/sessions", { discoveryKey: key })).json;
    const host = await Client.authed(wsUrl, { role: "host", sessionId: created.sessionId, token: created.hostToken });
    const join = (await post(base, "/api/sessions/join", { discoveryKey: key, name: "Drawer" })).json;
    const viewer = await Client.authed(wsUrl, { role: "viewer", sessionId: join.sessionId, token: join.viewerToken });
    for (let i = 0; i < 96; i++) {
        viewer.send({ t: "d", s: 1, x: Math.min(1, i / 95), y: 0.5 });
        await new Promise(resolve => setTimeout(resolve, 33));
    }
    let frames = 0;
    while (frames < 96) {
        const frame = await host.waitFor("d");
        assert.equal(frame.id, viewer.ready.self.id);
        frames++;
    }
    assert.equal(viewer.closeInfo, null);
    host.close();
    viewer.close();
});

test("Discord endpoints stay off and safe without configuration", async t => {
    const { base } = await startRelay(t);
    const config = await (await fetch(`${base}/api/discord/config`)).json();
    assert.deepEqual(config, { configured: false, clientId: null, botReady: false });
    const lobby = await post(base, "/api/discord/lobby", {});
    assert.equal(lobby.status, 200);
    assert.deepEqual(lobby.json, { configured: false, botReady: false, lobby: null });
    const root = await (await fetch(`${base}/`)).json();
    assert.equal(root.discord, false);
    assert.equal(root.version, "0.6.2");
});

test("Discord lobby matches users with a verified OAuth token", async t => {
    const seenTokens: string[] = [];
    const valid = "valid-token-123456789012345678901234";
    const lobby = {
        guildId: "100", guildName: "Friends", channelId: "200", channelName: "Game night",
        members: [{ id: "42", name: "Alice", streaming: true }],
        streams: [{ userId: "42", name: "Alice" }]
    };
    const discord = {
        configured: true,
        clientId: "123456789012345678",
        botReady: () => true,
        verifyUser: async (token: string) => { seenTokens.push(token); return token === valid ? { id: "42", username: "Alice" } : null; },
        lobbyFor: (userId: string) => userId === "42" ? lobby : null,
        close: async () => { }
    };
    const { base } = await startRelay(t, { discord });

    const configRes = await fetch(`${base}/api/discord/config`);
    assert.equal(configRes.headers.get("access-control-allow-headers"), "content-type, authorization");
    assert.deepEqual(await configRes.json(), { configured: true, clientId: "123456789012345678", botReady: true });

    const missing = await post(base, "/api/discord/lobby", {});
    assert.equal(missing.status, 401);
    assert.equal(missing.json.error, "unauthorized");

    const bad = await post(base, "/api/discord/lobby", {}, { authorization: "Bearer wrong-token-12345678901234567890" });
    assert.equal(bad.status, 401);
    assert.equal(bad.json.error, "invalid_token");

    const good = await post(base, "/api/discord/lobby", {}, { "x-lookhere-lobby": "1", authorization: `Bearer ${valid}` });
    assert.equal(good.status, 200);
    assert.equal(good.json.hostGrant.length, 43);
    assert.equal(good.json.viewerGrant.length, 43);
    delete good.json.hostGrant;
    delete good.json.viewerGrant;
    assert.deepEqual(good.json, { configured: true, botReady: true, user: { id: "42", username: "Alice" }, lobby });
    assert.deepEqual(seenTokens, ["wrong-token-12345678901234567890", valid]);

    // The OAuth token never grants relay session control.
    const cross = await post(base, "/api/sessions", { discoveryKey: discoveryKey() }, { authorization: `Bearer ${valid}` });
    assert.equal(cross.status, 201);
    assert.equal(cross.json.lobby, undefined);
});

test("voice directory tracks channels and live streams from gateway events", () => {
    const directory = new VoiceDirectory();
    directory.apply({
        t: "GUILD_CREATE",
        d: {
            id: "g1", name: "Friends", channels: [
                { id: "c1", name: "Game night", type: 2 },
                { id: "c2", name: "Other", type: 2 },
                { id: "t1", name: "text", type: 0 }
            ],
            voice_states: [
                { user_id: "u1", channel_id: "c1", self_stream: false, member: { nick: "Alice", user: { id: "u1", username: "alice", global_name: "Alice G" } } },
                { user_id: "u2", channel_id: "c1", self_stream: false, member: { user: { id: "u2", username: "bob", global_name: "Bob" } } }
            ]
        }
    });
    directory.apply({
        t: "GUILD_CREATE",
        d: { id: "g2", name: "Other guild", channels: [{ id: "c9", name: "Elsewhere", type: 2 }], voice_states: [] }
    });
    assert.equal(directory.lobbyFor("u3"), null);

    const before = directory.lobbyFor("u2")!;
    assert.equal(before.guildId, "g1");
    assert.equal(before.guildName, "Friends");
    assert.equal(before.channelId, "c1");
    assert.equal(before.channelName, "Game night");
    assert.deepEqual(before.members, [
        { id: "u1", name: "Alice", streaming: false },
        { id: "u2", name: "Bob", streaming: false }
    ]);
    assert.deepEqual(before.streams, []);

    directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "g1", user_id: "u1", channel_id: "c1", self_stream: true } });
    assert.deepEqual(directory.lobbyFor("u2")!.streams, [{ userId: "u1", name: "Alice" }]);
    assert.equal(directory.lobbyFor("u1")!.members[0]!.streaming, true);

    directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "g1", user_id: "u2", channel_id: "c2", self_stream: false } });
    const alice = directory.lobbyFor("u1")!;
    assert.equal(alice.channelId, "c1");
    assert.deepEqual(alice.members.map(m => m.id), ["u1"]);
    const bob = directory.lobbyFor("u2")!;
    assert.equal(bob.channelId, "c2");
    assert.deepEqual(bob.streams, []);

    directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "g2", user_id: "u9", channel_id: "c9", self_stream: true, member: { user: { id: "u9", username: "zed" } } } });
    assert.equal(directory.lobbyFor("u9")!.channelName, "Elsewhere");
    assert.equal(directory.lobbyFor("u1")!.members.some(m => m.id === "u9"), false);

    directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "g1", user_id: "u1", channel_id: null } });
    assert.equal(directory.lobbyFor("u1"), null);
    directory.apply({ t: "GUILD_DELETE", d: { id: "g2", unavailable: true } });
    assert.equal(directory.lobbyFor("u9"), null);
    directory.apply({ t: "GUILD_DELETE", d: { id: "g2" } });
    assert.equal(directory.lobbyFor("u9"), null);

    directory.apply({ t: "CHANNEL_UPDATE", d: { guild_id: "g1", id: "c2", name: "Renamed", type: 2 } });
    assert.equal(directory.lobbyFor("u2")!.channelName, "Renamed");
});

test("Discord integration is disabled without a bot token and client id", async () => {
    const off = createDiscordIntegration({ botToken: "", clientId: "", verify: async () => null });
    assert.equal(off.configured, false);
    assert.equal(off.clientId, null);
    assert.equal(off.botReady(), false);
    await off.close();

    const noToken = createDiscordIntegration({ clientId: "123456789012345678" });
    assert.equal(noToken.configured, false);
    await noToken.close();

    const noClient = createDiscordIntegration({ botToken: "x".repeat(40) });
    assert.equal(noClient.configured, false);
    await noClient.close();
});

test("Discord OAuth checks app, identify scope and expiry, and separates outages from invalid tokens", async () => {
    const token = "t".repeat(32);
    const auth = { application: { id: "12345" }, user: { id: "67890", username: "Sam" },
        scopes: ["identify"], expires: new Date(Date.now() + 90000).toISOString() };
    const check = (patch = {}) => verifyDiscordToken(token, "12345", async (url, init) => {
        assert.equal(String(url), "https://discord.com/api/v10/oauth2/@me");
        assert.equal(new Headers(init?.headers).get("authorization"), "Bearer " + token);
        return Response.json({ ...auth, ...patch });
    });
    assert.equal((await check())?.id, "67890");
    assert.equal(await check({ scopes: [] }), null);
    assert.equal(await check({ application: { id: "22222" } }), null);
    assert.equal(await check({ expires: new Date(0).toISOString() }), null);
    await assert.rejects(verifyDiscordToken(token, "12345", async () => new Response(null, { status: 503 })));
});

test("voice grants are role-bound and single use, channel moves revoke sockets, manual remains online", async t => {
    const directory = new VoiceDirectory();
    directory.apply({ t: "GUILD_CREATE", d: { id: "guild9", channels: [{ id: "chan1", type: 2 }, { id: "chan2", type: 2 }],
        voice_states: [{ user_id: "owner1", channel_id: "chan1", self_stream: true },
            { user_id: "viewer", channel_id: "chan1" }, { user_id: "other", channel_id: "chan2" }] } });
    let online = true;
    let change = () => {};
    const { base, wsUrl } = await startRelay(t, { discord: {
        configured: true, clientId: "12345678", botReady: () => online,
        verifyUser: async token => ({ id: token.split(".")[0]!, username: "Sam", handle: "handle_" + token.split(".")[0] }),
        nicknameFor: (guild, id) => directory.nicknameFor(guild, id),
        lobbyFor: id => directory.lobbyFor(id), onChange: fn => { change = fn; }, close: async () => {}
    } });
    const poll = async (id: string) => (await post(base, "/api/discord/lobby", {},
        { authorization: "Bearer " + id + "." + "t".repeat(24), "x-lookhere-lobby": "1" })).json;
    const key = "vc1_zKY9v_WZ5NeEUFISvVSkRQ";
    const request = (grant: string, join = true) => post(base, "/api/sessions" + (join ? "/join" : ""),
        { discoveryKey: key }, { authorization: "Bearer " + grant });
    assert.deepEqual((await poll("viewer")).lobby.streams, []);
    const host = await poll("owner1");
    assert.equal(host.lobby.streams.length, 1);
    assert.ok(host.hostGrant);
    directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "guild9", user_id: "unsigned",
        channel_id: "chan1", self_stream: true, member: { nick: "Has a nickname" } } });
    assert.equal((await poll("viewer")).lobby.streams.length, 1);
    assert.equal(directory.lobbyFor("viewer")?.streams.length, 2);
    const viewer = await poll("viewer");
    assert.equal(viewer.lobby.streams[0].ready, false);
    assert.equal(viewer.lobby.streams[0].handle, "handle_owner1");
    assert.equal(viewer.lobby.streams[0].name, "Sam");
    for (const id of ["owner1", "viewer"]) {
        directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "guild9", user_id: id,
            channel_id: "chan1", self_stream: id === "owner1", member: { nick: "Server Sam" } } });
    }
    const renamed = (await poll("viewer")).lobby.streams[0];
    assert.equal(renamed.name, "Server Sam");
    assert.equal(renamed.handle, "handle_owner1");
    assert.equal((await request(viewer.viewerGrant, false)).status, 403);
    assert.equal((await request(viewer.viewerGrant)).status, 404);
    const created = await request(host.hostGrant, false);
    assert.equal(created.status, 201);
    assert.equal((await request(host.hostGrant, false)).status, 403);
    const sessionId = created.json.sessionId;
    const h = await Client.authed(wsUrl, { role: "host", sessionId, token: created.json.hostToken });
    assert.equal((await request((await poll("other")).viewerGrant)).status, 403);
    assert.equal((await post(base, "/api/sessions/join", { discoveryKey: key })).status, 403);
    assert.equal((await poll("viewer")).lobby.streams[0].ready, true);
    const joined = await request(viewer.viewerGrant);
    assert.equal(joined.status, 200);
    assert.equal((await request(viewer.viewerGrant)).status, 403);
    const v = await Client.authed(wsUrl, { role: "viewer", sessionId, token: joined.json.viewerToken });
    const overlay = await Client.authed(wsUrl, { role: "overlay", sessionId, token: created.json.overlayToken });
    v.send({ t: "p", x: 0.5, y: 0.25 });
    await overlay.waitFor("p");
    const late = await request((await poll("viewer")).viewerGrant);
    const peer = await Client.authed(wsUrl, { role: "viewer", sessionId, token: late.json.viewerToken });
    assert.deepEqual(peer.ready.pointers, []);
    assert.equal(v.ready.self.name, renamed.name);
    assert.ok(v.ready.self.presenceId);
    assert.equal(peer.ready.self.presenceId, v.ready.self.presenceId);
    assert.notEqual(peer.ready.self.id, v.ready.self.id);
    v.send({ t: "p", x: 0.6, y: 0.25 });
    v.send({ t: "ping", x: 0.6, y: 0.25, n: 1 });
    await overlay.waitFor("p");
    await overlay.waitFor("ping");
    await peer.expectNo("p");
    await peer.expectNo("ping");
    directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "guild9", user_id: "viewer",
        channel_id: "chan1", member: { nick: null } } });
    change();
    const updated = await h.waitFor(m => m.t === "join" && m.viewer.name === "Sam");
    assert.equal(updated.viewer.presenceId, v.ready.self.presenceId);
    const stale = await poll("viewer");
    directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: "guild9", user_id: "viewer", channel_id: "chan2" } });
    change();
    assert.equal((await v.waitClosed()).reason, "voice_left");
    assert.equal((await request(stale.viewerGrant)).status, 403);
    assert.equal((await poll("viewer")).lobby.channelId, "chan2");
    assert.equal((await fetch(base + "/ready")).status, 200);
    online = false;
    change();
    assert.equal((await h.waitClosed()).reason, "voice_ended");
    assert.equal((await fetch(base + "/ready")).status, 503);
    assert.equal((await fetch(base + "/health")).status, 200);
    assert.equal((await poll("viewer")).lobby, null);
    assert.equal((await post(base, "/api/sessions", { discoveryKey: "ABCDEFGHJKLMNPQR" })).status, 201);
});

test("gateway identifies, detects a missing heartbeat ACK and resumes with replayed voice state", async t => {
    const gateway = new WebSocketServer({ host: "127.0.0.1", port: 0 });
    await new Promise<void>(resolve => gateway.once("listening", resolve));
    const address = gateway.address();
    assert.ok(address && typeof address === "object");
    const bot = new DiscordBot({ token: "fixture", gatewayUrl: "ws://127.0.0.1:" + address.port });
    t.after(() => { bot.close(); for (const ws of gateway.clients) ws.terminate(); gateway.close(); });
    let connections = 0;
    gateway.on("connection", ws => {
        connections++;
        const send = (payload: unknown) => ws.send(JSON.stringify(payload));
        send({ op: 10, d: { heartbeat_interval: 1000 } });
        ws.on("message", raw => {
            const msg = JSON.parse(raw.toString());
            if (msg.op === 2) {
                assert.equal(msg.d.intents, 129);
                send({ op: 0, s: 1, t: "READY", d: { session_id: "abc" } });
                send({ op: 0, s: 2, t: "GUILD_CREATE", d: { id: "g", channels: [{ id: "a", type: 2 }, { id: "b", type: 2 }],
                    voice_states: [{ user_id: "u", channel_id: "a" }] } });
            } else if (msg.op === 6) {
                assert.equal(msg.d.seq, 2);
                send({ op: 0, s: 3, t: "VOICE_STATE_UPDATE", d: { guild_id: "g", user_id: "u", channel_id: "b" } });
                send({ op: 0, s: 4, t: "RESUMED", d: {} });
            } else if (msg.op === 1 && connections > 1) send({ op: 11 });
        });
    });
    bot.start();
    for (let i = 0; i < 100 && !(connections > 1 && bot.isReady); i++) await new Promise(resolve => setTimeout(resolve, 50));
    assert.equal(connections, 2);
    assert.equal(bot.isReady, true);
    assert.equal(bot.directory.lobbyFor("u")?.channelId, "b");
});
