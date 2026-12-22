import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { connect } from "node:net";
import test, { describe, type TestContext } from "node:test";
import type { ClientOptions } from "ws";

import { createDiscordIntegration, VoiceDirectory, type DiscordDirectory, type DiscordUser } from "../src/discord.js";
import type { LookHereServerOptions } from "../src/server.js";
import { Client, discoveryKey, post, startGateway, startRelay } from "./helpers.js";

// Each test reproduces one way people lost their connection, or their ability to point, before 0.6.8.

const GUILD = "900001", CHANNEL = "900002", ELSEWHERE = "900003";
const OWNER = "100001", VIEWER = "100002";
const sleep = (ms: number) => new Promise<void>(resolve => setTimeout(resolve, ms));

async function until(check: () => boolean | Promise<boolean>, what: string, timeoutMs = 9000): Promise<void> {
    const deadline = Date.now() + timeoutMs;
    while (!await check()) {
        if (Date.now() > deadline) throw new Error("timed out waiting until " + what);
        await sleep(10);
    }
}

function streamKey(owner: string): string {
    const input = ["lookhere", "v1", GUILD, CHANNEL, owner].join(":");
    return "vc1_" + createHash("sha256").update(input).digest().subarray(0, 16).toString("base64url");
}

const snapshot = (viewerChannel = CHANNEL) => ({
    id: GUILD, name: "Friends", channels: [{ id: CHANNEL, type: 2, name: "Voice" }, { id: ELSEWHERE, type: 2, name: "Other" }],
    voice_states: [{ user_id: OWNER, channel_id: CHANNEL, self_stream: true }, { user_id: VIEWER, channel_id: viewerChannel }]
});

const signIn = async (token: string): Promise<DiscordUser> => {
    const id = token.split(".")[0]!;
    return { id, username: "User " + id, handle: "handle" + id };
};

/** The requests and sockets a real app uses: poll the lobby, then host or watch with the permission it returned. */
function people(base: string, wsUrl: string) {
    const poll = (id: string) => post(base, "/api/discord/lobby", {}, { authorization: `Bearer ${id}.${"t".repeat(24)}`, "x-lookhere-lobby": "1" });
    const create = async (extra: Record<string, unknown> = {}) => post(base, "/api/sessions", { discoveryKey: streamKey(OWNER), ...extra },
        { authorization: "Bearer " + (await poll(OWNER)).json.hostGrant });
    const join = async (extra: Record<string, unknown> = {}) => post(base, "/api/sessions/join", { discoveryKey: streamKey(OWNER), ...extra },
        { authorization: "Bearer " + (await poll(VIEWER)).json.viewerGrant });
    const host = async (extra: Record<string, unknown> = {}, options: ClientOptions = {}, auth: Record<string, unknown> = {}) => {
        const created = await create(extra);
        assert.equal(created.status, 201);
        const { sessionId, hostToken, overlayToken } = created.json;
        return {
            socket: await Client.authed(wsUrl, { role: "host", sessionId, token: hostToken, ...auth }, options),
            overlay: await Client.authed(wsUrl, { role: "overlay", sessionId, token: overlayToken }),
            joinCode: created.json.joinCode as string
        };
    };
    const watch = async (extra: Record<string, unknown> = {}) => {
        const joined = await join(extra);
        assert.equal(joined.status, 200);
        return Client.authed(wsUrl, { role: "viewer", sessionId: joined.json.sessionId, token: joined.json.viewerToken });
    };
    return { poll, create, join, host, watch };
}

/** A relay whose view of the voice channel is controlled by the test. */
async function voiceRelay(t: TestContext, options: LookHereServerOptions = {}) {
    const directory = new VoiceDirectory();
    directory.apply({ t: "GUILD_CREATE", d: snapshot() });
    const bot = { online: true, notify: () => { } };
    const discord: DiscordDirectory = {
        configured: true, clientId: "12345678", botReady: () => bot.online, verifyUser: signIn,
        lobbyFor: id => bot.online ? directory.lobbyFor(id) : null,
        onChange: callback => { bot.notify = callback; }, close: async () => { }
    };
    const relay = await startRelay(t, { voiceSweepMs: 25, ...options, discord });
    return { ...relay, ...people(relay.base, relay.wsUrl), directory, bot };
}

/** The real bot client connected to a stand-in for Discord's gateway. */
async function gatewayRelay(t: TestContext) {
    const gateway = await startGateway(() => snapshot());
    const discord = createDiscordIntegration({ botToken: "x".repeat(40), clientId: "12345678",
        gatewayUrl: gateway.url, verify: signIn });
    const relay = await startRelay(t, { voiceSweepMs: 25, discord });
    t.after(gateway.close);
    discord.start();
    await until(() => discord.lobbyFor(OWNER) !== null, "the bot sees the voice channel");
    return { ...people(relay.base, relay.wsUrl), gateway, event: gateway.event, discord };
}

async function expectPointing(viewer: Client, overlay: Client, x: number): Promise<void> {
    viewer.send({ t: "p", x, y: 0.5 });
    await overlay.waitFor(m => m.t === "p" && m.x === x);
}

function expectOpen(...clients: Client[]): void {
    for (const client of clients) assert.equal(client.closeInfo, null);
}

describe("staying connected", { concurrency: true }, () => {
    test("a routine Discord reconnect disconnects nobody", async t => {
        const { host, watch, poll, gateway, discord } = await gatewayRelay(t);
        const owner = await host();
        const viewer = await watch();
        gateway.send({ op: 7 });
        await until(() => !discord.botReady(), "the bot disconnects");
        await expectPointing(viewer, owner.overlay, 0.1);
        const during = (await poll(VIEWER)).json;
        assert.deepEqual([during.botReady, during.lobby, during.viewerGrant], [false, null, undefined]);
        await until(() => discord.botReady(), "the bot returns");
        await sleep(100);
        assert.equal(gateway.resumes, 1);
        expectOpen(owner.socket, owner.overlay, viewer);
        await expectPointing(viewer, owner.overlay, 0.2);
        assert.equal((await poll(VIEWER)).json.lobby.streams[0].ready, true);
    });

    test("after a new bot login, streams wait until Discord has sent their server again", async t => {
        const { host, watch, poll, gateway, event, discord } = await gatewayRelay(t);
        const owner = await host();
        const viewer = await watch();
        Object.assign(gateway, { resumable: false, sendsServer: false });
        gateway.send({ op: 7 });
        await until(() => gateway.logins === 2 && discord.botReady(), "the bot logs in again");
        await sleep(100);
        expectOpen(owner.socket, viewer);
        // Without this the app would believe that its user had left the call.
        const during = (await poll(VIEWER)).json;
        assert.deepEqual([during.botReady, during.lobby], [false, null]);
        event("GUILD_CREATE", snapshot(ELSEWHERE));
        assert.equal((await viewer.waitClosed()).reason, "voice_left");
        await expectNoClose(owner.socket);
        assert.equal((await poll(OWNER)).json.botReady, true);
    });

    test("a server outage at Discord keeps its streams, removing the bot ends them", async t => {
        const { host, watch, poll, event } = await gatewayRelay(t);
        const owner = await host();
        const viewer = await watch();
        event("GUILD_DELETE", { id: GUILD, unavailable: true });
        await until(async () => (await poll(VIEWER)).json.botReady === false, "the outage arrives");
        await expectPointing(viewer, owner.overlay, 0.3);
        event("GUILD_CREATE", snapshot());
        await until(async () => (await poll(VIEWER)).json.lobby !== null, "the server returns");
        await expectPointing(viewer, owner.overlay, 0.4);
        event("GUILD_DELETE", { id: GUILD });
        assert.equal((await owner.socket.waitClosed()).reason, "voice_ended");
    });

    test("leaving the call during a bot outage takes effect as soon as the bot is back", async t => {
        const { host, watch, directory, bot } = await voiceRelay(t);
        const owner = await host();
        const viewer = await watch();
        bot.online = false;
        bot.notify();
        directory.apply({ t: "VOICE_STATE_UPDATE", d: { guild_id: GUILD, user_id: VIEWER, channel_id: ELSEWHERE } });
        await sleep(150);
        expectOpen(owner.socket, viewer);
        bot.online = true;
        bot.notify();
        assert.equal((await viewer.waitClosed()).reason, "voice_left");
        await expectNoClose(owner.socket);
    });

    test("streams end when the bot stays away", async t => {
        const { host, watch, create, bot } = await voiceRelay(t, { botGraceMs: 300 });
        const owner = await host();
        const viewer = await watch();
        const started = Date.now();
        bot.online = false;
        bot.notify();
        assert.equal((await create()).status, 403);
        assert.equal((await owner.socket.waitClosed()).reason, "voice_ended");
        assert.ok(Date.now() - started >= 290);
        assert.equal((await viewer.waitClosed()).code, 4004);
    });

    test("the backlog of a frozen connection does not disconnect the viewer", async t => {
        const { host, watch } = await voiceRelay(t);
        const owner = await host();
        const viewer = await watch();
        // About twelve seconds of drawing that arrives in one burst.
        for (let i = 0; i < 380; i++) viewer.send({ t: "d", s: 1, x: 0.5, y: 0.5 + (i % 40) / 100 });
        await sleep(150);
        await expectPointing(viewer, owner.overlay, 0.9);
        for (let i = 0; i < 1000; i++) viewer.send({ t: "p", x: 0.5, y: 0.5 });
        assert.equal((await viewer.waitClosed()).code, 4002);
    });

    test("an owner can restart a stream whose old connection is dead, but not take over a live one", async t => {
        const { host, watch, create, join } = await voiceRelay(t, { hostProbeMs: 500 });
        // This computer went to sleep: the connection still looks open, but nothing answers.
        const asleep = await host({}, { autoPong: false });
        const before = await watch();
        const restarted = await create();
        assert.equal(restarted.status, 201);
        assert.equal((await before.waitClosed()).code, 4004);
        assert.equal((await asleep.socket.waitClosed()).code, 4004);
        assert.equal((await join()).status, 404);
        const live = await Client.authed(asleep.socket.ws.url, { role: "host", sessionId: restarted.json.sessionId, token: restarted.json.hostToken });
        const viewer = await watch();
        const second = await create();
        assert.deepEqual([second.status, second.json.error], [409, "session_exists"]);
        await expectNoClose(live, viewer);
    });

    test("a computer that is gone cannot keep its stream, even when the network answers for it", async t => {
        const { base, wsUrl, host, create } = await voiceRelay(t, { hostProbeMs: 150, heartbeatMs: 400 });
        // Render answers pings itself, like this client does. Only the app can answer a message.
        const gone = await host({}, {}, { alive: true });
        assert.equal((await create()).status, 201);
        assert.equal((await gone.socket.waitFor("closed")).code, 4004);

        const key = discoveryKey();
        const created = (await post(base, "/api/sessions", { discoveryKey: key })).json;
        const auth = { role: "host", sessionId: created.sessionId, token: created.hostToken, alive: true };
        const answering = await Client.authed(wsUrl, auth);
        answering.ws.on("message", raw => { if (JSON.parse(raw.toString()).t === "alive") answering.send({ t: "alive" }); });
        await sleep(1000);
        expectOpen(answering);
        const quiet = await Client.authed(wsUrl, { role: "overlay", sessionId: created.sessionId, token: created.overlayToken, alive: true });
        await quiet.waitFor("alive");
        await quiet.waitClosed();
        expectOpen(answering);
    });

    test("a live app keeps its stream when it answers", async t => {
        const { host, create } = await voiceRelay(t, { hostProbeMs: 1000 });
        const live = await host({}, {}, { alive: true });
        live.socket.ws.on("message", raw => { if (JSON.parse(raw.toString()).t === "alive") live.socket.send({ t: "alive" }); });
        assert.equal((await create()).status, 409);
        await expectNoClose(live.socket);
    });

    test("every reason for a disconnect also arrives as a message", async t => {
        // Render does not pass close codes on. Without the message, apps up to 0.6.7 kept asking for a session that was gone.
        const { base, wsUrl } = await startRelay(t, { authTimeoutMs: 500 });
        const refused = async (auth: Record<string, unknown> | null) => {
            const client = await Client.open(wsUrl);
            if (auth) client.send({ t: "auth", ...auth });
            const { code, reason } = await client.waitFor("closed");
            assert.deepEqual(await client.waitClosed(), { code, reason });
            return [code, reason];
        };
        const { sessionId, hostToken } = (await post(base, "/api/sessions", { discoveryKey: discoveryKey() })).json;
        assert.deepEqual(await refused({ role: "host", sessionId: "A".repeat(22), token: hostToken }), [4004, "session_ended"]);
        assert.deepEqual(await refused({ role: "host", sessionId, token: "B".repeat(43) }), [4001, "bad_auth"]);
        assert.deepEqual(await refused(null), [4008, "auth_timeout"]);
        const old = await Client.authed(wsUrl, { role: "host", sessionId, token: hostToken });
        const host = await Client.authed(wsUrl, { role: "host", sessionId, token: hostToken });
        assert.deepEqual(await old.waitFor("closed"), { t: "closed", code: 4001, reason: "replaced" });
        host.send({ t: "end" });
        await host.waitFor("end");
        assert.equal((await host.waitFor("closed")).code, 4004);
    });

    test("a manual lobby is never taken over", async t => {
        const { base, wsUrl } = await startRelay(t, { hostProbeMs: 50 });
        const key = discoveryKey();
        const created = await post(base, "/api/sessions", { discoveryKey: key });
        const silent = await Client.authed(wsUrl, { role: "host", sessionId: created.json.sessionId, token: created.json.hostToken }, { autoPong: false });
        assert.equal((await post(base, "/api/sessions", { discoveryKey: key })).status, 409);
        await expectNoClose(silent);
    });

    test("a restarted invite-only stream keeps its invite code", async t => {
        const { host, watch, create } = await voiceRelay(t, { hostGraceMs: 500 });
        const invited = { config: { access: "code" } };
        const first = await host(invited);
        const viewer = await watch({ code: first.joinCode });
        assert.equal(viewer.ready.canPoint, true);
        first.socket.close();
        await viewer.waitClosed();
        const second = await host({ ...invited, joinCode: first.joinCode });
        assert.equal(second.joinCode, first.joinCode);
        assert.equal((await watch({ code: first.joinCode })).ready.canPoint, true);
        assert.equal((await watch()).ready.canPoint, false);
        second.socket.send({ t: "end" });
        await second.socket.waitClosed();
        const invalid = await create({ ...invited, joinCode: "not a code" });
        assert.match(invalid.json.joinCode, /^[A-Z2-9]{4}-[A-Z2-9]{4}$/);
        assert.notEqual(invalid.json.joinCode, first.joinCode);
    });
});

async function expectNoClose(...clients: Client[]): Promise<void> {
    await sleep(120);
    expectOpen(...clients);
}

test("a spare connection does not keep a stopped relay alive", async t => {
    const { relay, port } = await startRelay(t);
    // Apps and proxies open connections ahead of their next request. Node does not count those as idle.
    const accepted = new Promise(resolve => relay.server.once("connection", resolve));
    const spare = connect(port, "127.0.0.1").on("error", () => { });
    await accepted;
    const app = setInterval(() => spare.write("GET /health HTTP/1.1\r\nHost: relay\r\n\r\n"), 200);
    try {
        assert.equal(await Promise.race([relay.close().then(() => "closed"), sleep(4000).then(() => "still open")]), "closed");
    } finally {
        clearInterval(app);
        spare.destroy();
    }
});

describe("sign-in checks", () => {
    test("a running stream does not depend on the next sign-in check", async t => {
        t.mock.timers.enable({ apis: ["Date"], now: Date.now() });
        const { host, watch, poll } = await voiceRelay(t);
        const owner = await host();
        const viewer = await watch();
        // Discord cannot confirm the owner's sign-in for a while, so the 30 second permission runs out.
        t.mock.timers.tick(45000);
        await expectNoClose(owner.socket, owner.overlay, viewer);
        await expectPointing(viewer, owner.overlay, 0.6);
        const [stream] = (await poll(VIEWER)).json.lobby.streams;
        assert.deepEqual([stream.userId, stream.handle, stream.ready], [OWNER, "handle" + OWNER, true]);
    });

    test("a recent sign-in check stands in while Discord cannot answer", async t => {
        t.mock.timers.enable({ apis: ["Date"], now: Date.now() });
        let checks = 0;
        let answer: () => Promise<DiscordUser | null> = async () => ({ id: OWNER, username: "Sam" });
        const discord = createDiscordIntegration({ botToken: "x".repeat(40), clientId: "12345678", verify: () => { checks++; return answer(); } });
        const verify = () => discord.verifyUser("t".repeat(30));
        const outage = async () => { throw new Error("Discord unavailable"); };

        answer = outage;
        await assert.rejects(verify());
        answer = async () => ({ id: OWNER, username: "Sam" });
        assert.equal((await verify())?.id, OWNER);
        await verify();
        assert.equal(checks, 2);

        answer = outage;
        t.mock.timers.tick(61000);
        assert.equal((await verify())?.id, OWNER);
        await verify();
        assert.equal(checks, 3, "asks again only after a pause");

        t.mock.timers.tick(16000);
        answer = () => new Promise(() => { });
        const started = performance.now();
        assert.equal((await verify())?.id, OWNER);
        assert.ok(performance.now() - started < 4000, "a silent Discord must not hold up the lobby");
        await discord.close();
    });

    test("a rejected or old sign-in is never trusted", async t => {
        t.mock.timers.enable({ apis: ["Date"], now: Date.now() });
        let answer: () => Promise<DiscordUser | null> = async () => ({ id: OWNER, username: "Sam" });
        const discord = createDiscordIntegration({ botToken: "x".repeat(40), clientId: "12345678", verify: () => answer() });
        const verify = () => discord.verifyUser("t".repeat(30));
        await verify();
        t.mock.timers.tick(61000);
        answer = async () => null;
        assert.equal(await verify(), null);
        answer = async () => { throw new Error("Discord unavailable"); };
        await assert.rejects(verify(), "a rejection also forgets the earlier check");

        answer = async () => ({ id: OWNER, username: "Sam" });
        await verify();
        answer = async () => { throw new Error("Discord unavailable"); };
        t.mock.timers.tick(11 * 60 * 1000);
        await assert.rejects(verify());

        answer = async () => ({ id: OWNER, username: "Sam", expires: Date.now() + 5000 });
        await verify();
        answer = async () => { throw new Error("Discord unavailable"); };
        t.mock.timers.tick(6000);
        await assert.rejects(verify(), "an expired token stays expired");
        await discord.close();
    });
});
