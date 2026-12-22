import assert from "node:assert/strict";
import { AsyncLocalStorage } from "node:async_hooks";
import { spawn } from "node:child_process";
import { mkdtemp, rm } from "node:fs/promises";
import net from "node:net";
import { availableParallelism, tmpdir } from "node:os";
import { join } from "node:path";
import { createInterface } from "node:readline";
import test, { describe } from "node:test";
import { setTimeout as delay } from "node:timers/promises";
import { createDiscordIntegration } from "../server/dist/src/discord.js";
import { createLookHereServer } from "../server/dist/src/server.js";
import { startGateway } from "../server/dist/test/helpers.js";

// Two people share with and point at each other, using the real app, overlay, relay and Discord bot client.
// Then something goes wrong, and both must be able to share and point again without a click.

const GUILD = "900001", CHANNEL = "900002";
const PEOPLE = { A: { id: "100001", name: "Alex" }, B: { id: "100002", name: "Blake" } };

async function until(check, what, timeoutMs = 30000) {
    const deadline = Date.now() + timeoutMs;
    while (!check()) {
        if (Date.now() > deadline) throw new Error("timed out waiting until " + (typeof what === "string" ? what : what()));
        await delay(20);
    }
}

/** One person's internet connection. It counts relay sockets and can go away like Wi-Fi does. */
async function connection(relayPort) {
    const pairs = new Set();
    const line = { sockets: 0, online: true, frozen: false };
    const server = net.createServer(app => {
        if (!line.online) { app.destroy(); return; }
        const relay = net.connect(relayPort(), "127.0.0.1");
        const pair = [app, relay];
        pairs.add(pair);
        app.once("data", first => { if (first.toString("latin1").startsWith("GET /ws")) line.sockets++; });
        for (const [from, to] of [[app, relay], [relay, app]]) {
            from.on("data", data => to.write(data));
            from.on("error", () => { });
            from.on("close", () => { pairs.delete(pair); if (!line.frozen) to.destroy(); });
        }
    });
    await new Promise(resolve => server.listen(0, "127.0.0.1", resolve));
    line.port = server.address().port;
    line.drop = () => { for (const pair of pairs) for (const socket of pair) socket.destroy(); };
    // Nothing arrives any more, and nobody is told.
    line.freeze = () => { line.frozen = true; for (const pair of pairs) for (const socket of pair) socket.pause(); };
    line.close = () => { line.frozen = false; line.drop(); server.close(); };
    return line;
}

class Person {
    constructor(key, friend, home) {
        this.id = PEOPLE[key].id;
        this.name = PEOPLE[key].name;
        this.key = key;
        this.friend = PEOPLE[friend];
        this.home = home;
    }

    async start(relayPort) {
        this.history = [];
        this.state = {};
        this.line = await connection(relayPort);
        this.app = spawn("tests/standalone/bin/Debug/net10.0-windows/Fixture.exe", [this.key, "--drive", this.home],
            { windowsHide: true, env: { ...process.env, TEST_PORT: String(this.line.port) }, stdio: ["pipe", "pipe", "inherit"] });
        this.exited = new Promise(resolve => this.app.once("exit", resolve));
        createInterface({ input: this.app.stdout }).on("line", text => {
            this.state = JSON.parse(text);
            this.history.push(this.state);
        });
    }

    does(command) { this.app.stdin.write(command + "\n"); }
    get connected() { return this.state.sharing === true && this.state.pointingAt === this.friend.id; }
    until(check, what, timeoutMs) {
        return until(() => check(this.state), () => this.name + " " + what + "; now " + JSON.stringify(this.state), timeoutMs);
    }

    async stop() {
        if (this.app.exitCode === null && this.app.signalCode === null) {
            this.app.stdin.end();
            if (!await Promise.race([this.exited.then(() => true), delay(6000)])) this.app.kill();
            await this.exited;
        }
        this.line.close();
    }
}

/** A voice call where both people stream. */
async function call(t) {
    const voice = new Map(Object.values(PEOPLE).map(({ id }) => [id, { user_id: id, channel_id: CHANNEL, self_stream: true }]));
    const gateway = await startGateway(() => ({
        id: GUILD, name: "Friends", channels: [{ id: CHANNEL, type: 2, name: "Voice" }], voice_states: [...voice.values()]
    }));
    // People whose next voice check gets the answer "not in a call".
    const world = { gateway, empty: new Set() };
    const checking = new AsyncLocalStorage();
    let relay, port = 0;
    world.startRelay = async () => {
        const discord = createDiscordIntegration({ botToken: "x".repeat(40), clientId: "12345678", gatewayUrl: gateway.url,
            verify: async token => ({ id: PEOPLE[token[0]].id, username: PEOPLE[token[0]].name, handle: PEOPLE[token[0]].name.toLowerCase() }) });
        const lobbyFor = discord.lobbyFor.bind(discord);
        relay = createLookHereServer({ discord: Object.assign(discord, {
            lobbyFor: id => checking.getStore() && world.empty.delete(id) ? null : lobbyFor(id)
        }) });
        const [answer] = relay.server.listeners("request");
        relay.server.removeAllListeners("request");
        relay.server.on("request", (req, res) => checking.run(req.url === "/api/discord/lobby", () => answer(req, res)));
        discord.start();
        port = await relay.listen(port);
    };
    world.stopRelay = () => relay.close();
    world.voice = (person, change) => {
        voice.set(person.id, { ...voice.get(person.id), ...change });
        gateway.event("VOICE_STATE_UPDATE", { guild_id: GUILD, ...voice.get(person.id) });
    };
    world.port = () => port;
    await world.startRelay();
    const homes = await Promise.all(["A", "B"].map(key => mkdtemp(join(tmpdir(), "LookHere-recovery-" + key + "-"))));
    const a = world.a = new Person("A", "B", homes[0]), b = world.b = new Person("B", "A", homes[1]);
    t.after(async () => {
        await Promise.all([a.stop(), b.stop()]);
        await relay.close();
        gateway.close();
        await Promise.all(homes.map(home => rm(home, { recursive: true, force: true, maxRetries: 5, retryDelay: 200 })));
    });
    await Promise.all([a, b].map(async person => {
        await person.start(world.port);
        // The only clicks in these tests: choose the friend and enlarge their stream.
        await person.until(s => s.sharing && s.live.includes(person.friend.id), "shares and sees the friend's stream");
        person.does("watch " + person.friend.id);
        person.does("video " + person.friend.name.toLowerCase());
    }));
    world.connected = timeoutMs => Promise.all([a, b].map(person => person.until(() => person.connected, "shares and points", timeoutMs)));
    await world.connected();
    return world;
}

/** Nothing may reconnect, restart or stop pointing, not even for a moment. */
async function undisturbed(world, action) {
    await delay(300);
    const before = [world.a, world.b].map(({ line, state, history }) => ({ sockets: line.sockets, overlays: state.overlays, seen: history.length }));
    await action();
    for (const [i, person] of [world.a, world.b].entries()) {
        assert.ok(person.connected, person.name + " lost the connection: " + JSON.stringify(person.state));
        assert.equal(person.line.sockets, before[i].sockets, person.name + " had to reconnect");
        assert.equal(person.state.overlays, before[i].overlays, person.name + "'s overlay restarted");
        const lost = person.history.slice(before[i].seen).find(s => !s.sharing || s.pointingAt !== person.friend.id);
        assert.equal(lost, undefined, person.name + " was interrupted: " + JSON.stringify(lost));
    }
}

describe("recovering without a click", { concurrency: Math.max(3, availableParallelism() >> 1), timeout: 240000 }, () => {
    test("a missed or moved video interrupts nobody", async t => {
        const world = await call(t);
        await undisturbed(world, async () => {
            world.a.does("miss 5");
            await delay(2500);
            world.a.does("move 40");
            world.b.does("move 25");
            await delay(1500);
        });
    });

    test("a hidden video pauses pointing and keeps the connection", async t => {
        const world = await call(t), { a, b } = world;
        const { sockets } = a.line, { overlays } = a.state;
        a.does("video none");
        await a.until(s => s.viewer === "focus", "waits for the video", 5000);
        await delay(4000);
        assert.ok(b.state.guests.includes(a.name), "still a guest while the video is hidden");
        a.does("video " + b.name.toLowerCase());
        await a.until(s => s.pointingAt === b.id, "points again", 2000);
        assert.deepEqual([a.line.sockets, a.state.overlays], [sockets, overlays]);
    });

    test("a Discord bot reconnect interrupts nobody", async t => {
        const world = await call(t), { gateway } = world;
        await undisturbed(world, async () => {
            gateway.send({ op: 7, d: null });
            await until(() => gateway.resumes === 1, "the bot resumed");
            await delay(3000);
            // Sometimes the bot has to log in again, and Discord takes a moment to send the server.
            gateway.resumable = gateway.sendsServer = false;
            const logins = gateway.logins;
            gateway.send({ op: 7, d: null });
            await until(() => gateway.logins > logins, "the bot logged in");
            await delay(6500);
            gateway.sendsServer = true;
            gateway.event("GUILD_CREATE", { id: GUILD, name: "Friends", channels: [{ id: CHANNEL, type: 2, name: "Voice" }],
                voice_states: Object.values(PEOPLE).map(({ id }) => ({ user_id: id, channel_id: CHANNEL, self_stream: true })) });
            await delay(6000);
        });
    });

    test("one empty answer from the relay interrupts nobody", async t => {
        const world = await call(t);
        await undisturbed(world, async () => {
            // Relays before 0.6.8 answered like this while the bot reconnected.
            world.empty.add(world.a.id).add(world.b.id);
            await until(() => world.empty.size === 0, "both apps got an empty answer");
            await delay(3000);
        });
    });

    test("a relay restart brings both back with the same invite code", async t => {
        const world = await call(t), { a, b } = world;
        a.does("invite-only");
        await b.until(s => s.needsCode && s.pointingAt === null, "needs a code");
        const { invite } = a.state;
        b.does("code " + invite);
        await world.connected();
        await world.stopRelay();
        await Promise.all([a, b].map(person => person.until(s => !s.sharing, "notices the relay is gone")));
        await delay(1500);
        await world.startRelay();
        await world.connected(45000);
        assert.equal(a.state.invite, invite, "friends keep the code they have");
    });

    test("a friend who restarts their stream is picked up again", async t => {
        const world = await call(t), { a, b } = world;
        const { overlays } = a.state, before = a.history.length;
        world.voice(b, { self_stream: false });
        await a.until(s => s.waitingFor === b.name, "waits for the friend");
        await b.until(s => !s.sharing, "stops sharing");
        assert.deepEqual(a.state.chosen, [b.id]);
        await delay(1000);
        world.voice(b, { self_stream: true });
        await world.connected();
        assert.ok(a.history.slice(before).every(s => s.sharing), "the other direction is not affected");
        assert.equal(a.state.overlays, overlays);
    });

    test("Stop Sharing stays stopped through interruptions", async t => {
        const world = await call(t), { a, b } = world;
        a.does("stop-sharing");
        await a.until(s => s.sharePaused && !s.sharing, "stops sharing");
        const stopped = a.history.length;
        a.line.drop();
        await delay(1000);
        await world.stopRelay();
        await delay(1500);
        await world.startRelay();
        await a.until(s => s.pointingAt === b.id, "points again", 45000);
        await delay(6000);
        assert.equal(a.history.slice(stopped).some(s => s.sharing), false, "sharing came back by itself");
        assert.ok(a.state.sharePaused);
    });

    test("losing the internet for 25 seconds", async t => {
        const world = await call(t), { a } = world;
        a.line.online = false;
        a.line.drop();
        await a.until(s => !s.sharing, "notices");
        await delay(25000);
        a.line.online = true;
        await world.connected(45000);
    });

    test("a crashed app gets its stream and its choice back", async t => {
        const world = await call(t), { a, b } = world;
        // The relay does not hear that the computer went away.
        a.line.freeze();
        a.app.kill();
        await a.exited;
        const lost = a.line;
        t.after(() => lost.close());
        await a.start(world.port);
        await a.until(s => s.sharing, "shares again", 15000);
        a.does("video " + b.name.toLowerCase());
        await world.connected();
    });

    test("closing and reopening the app keeps the choice", async t => {
        const world = await call(t), { a, b } = world;
        await a.stop();
        await b.until(s => s.pointingAt === null && s.guests.length === 0, "is alone", 15000);
        await a.start(world.port);
        await a.until(s => s.sharing, "shares again", 15000);
        a.does("video " + b.name.toLowerCase());
        await world.connected();
    });

    test("leaving the call still disconnects", async t => {
        const world = await call(t), { a, b } = world;
        world.voice(b, { channel_id: null, self_stream: false });
        await Promise.all([
            a.until(s => s.pointingAt === null && s.guests.length === 0, "is alone", 10000),
            b.until(s => !s.inCall && !s.sharing && s.pointingAt === null, "has left", 10000)
        ]);
        assert.equal(b.state.waitingFor, null);
        assert.ok(a.state.sharing);
    });
});
