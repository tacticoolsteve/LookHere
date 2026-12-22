import assert from "node:assert/strict";
import { request } from "node:http";
import test, { describe, type TestContext } from "node:test";
import { WebSocket } from "ws";

import { createDiscordIntegration, DiscordUnavailable } from "../src/discord.js";
import { carrySignIn, post, startDiscord, startRelay } from "./helpers.js";

// Render shares its addresses between customers, and Discord blocks an address for all of them. On 2026-12-22 the relay
// got HTTP 429 with a wait of 2366 seconds, so nobody could use the lobby.

const TOKEN = "sam." + "t".repeat(28);
const SAM = { id: "100001", username: "sam" };

async function blockedRelay(t: TestContext, application?: string) {
    const web = await startDiscord(token => token === TOKEN ? SAM : null, application);
    t.after(() => web.close());
    const relayAsks = { count: 0, blocked: true };
    const log: string[] = [];
    const discord = createDiscordIntegration({ botToken: "x".repeat(40), clientId: "12345678", ca: web.ca, log: line => log.push(line), verify: async () => {
        relayAsks.count++;
        if (relayAsks.blocked) throw new DiscordUnavailable("HTTP 429, asks to wait 2366 s", 2366000);
        return SAM;
    } });
    const { base, port } = await startRelay(t, { discord });
    const address = `ws://127.0.0.1:${port}/discord`;
    return {
        web, relayAsks, log, address,
        lobby: (token = TOKEN) => post(base, "/api/discord/lobby", {}, { authorization: "Bearer " + token, "x-lookhere-lobby": "1" }),
        carry: (token = TOKEN, discordPort = web.port) => carrySignIn(address, token, discordPort)
    };
}

describe("signing in while Discord blocks the relay", () => {
    test("the person's own app connects the relay to Discord", async t => {
        const { lobby, carry, relayAsks, web, log } = await blockedRelay(t);
        const refused = await lobby();
        assert.deepEqual([refused.status, refused.json], [503, { error: "discord_unavailable", carry: true }]);
        const { result, passedOn } = await carry();
        assert.equal(result, "ok");
        assert.deepEqual(web.asked, [TOKEN]);
        assert.ok(passedOn.length > 200 && !passedOn.includes(TOKEN), "the app only sees encrypted bytes");
        const accepted = await lobby();
        assert.deepEqual([accepted.status, accepted.json.user.id, accepted.json.carry], [200, SAM.id, undefined]);
        assert.equal(relayAsks.count, 1, "the relay leaves Discord alone as long as it asked for");
        assert.ok(!log.join().includes(TOKEN));
    });

    test("Discord's no counts here too", async t => {
        const { lobby, carry } = await blockedRelay(t);
        const stranger = "eve." + "t".repeat(28);
        assert.equal((await carry(stranger)).result, "invalid_token");
        assert.equal((await lobby(stranger)).status, 503);
        const other = await blockedRelay(t, "87654321");
        assert.equal((await other.carry()).result, "invalid_token", "a sign-in for another application is worth nothing");
        assert.equal((await other.lobby()).status, 503);
    });

    test("an app cannot answer in Discord's place", async t => {
        const { lobby, carry, web, log } = await blockedRelay(t);
        const forger = await startDiscord(() => SAM);
        t.after(() => forger.close());
        assert.equal((await carry(TOKEN, forger.port)).result, "discord_unavailable");
        assert.deepEqual([forger.asked, web.asked], [[], []], "the sign-in is not even sent to somebody else");
        assert.match(log.at(-1)!, /own connection failed: \w+/);
        assert.equal((await lobby()).status, 503);
    });

    test("an old check is renewed while the lobby goes on working", async t => {
        t.mock.timers.enable({ apis: ["Date"], now: Date.now() });
        const { lobby, carry, web, relayAsks } = await blockedRelay(t);
        await lobby();
        await carry();
        t.mock.timers.tick(3 * 60 * 1000);
        assert.equal((await lobby()).json.carry, undefined);
        t.mock.timers.tick(2 * 60 * 1000);
        const old = await lobby();
        assert.deepEqual([old.status, old.json.user.id, old.json.carry], [200, SAM.id, true]);
        assert.equal((await carry()).result, "ok");
        assert.equal((await lobby()).json.carry, undefined);
        t.mock.timers.tick(9 * 60 * 1000);
        assert.equal((await lobby()).status, 200, "nine minutes after the renewal");
        t.mock.timers.tick(2 * 60 * 1000);
        assert.equal((await lobby()).status, 503, "without another renewal it runs out");
        // The block is over.
        relayAsks.blocked = false;
        t.mock.timers.tick(40 * 60 * 1000);
        const direct = await lobby();
        assert.deepEqual([direct.status, direct.json.carry], [200, undefined]);
        assert.equal(web.asked.length, 2);
    });

    test("only a signed-in app gets such a connection, and only for this", async t => {
        const { address, carry, lobby, web } = await blockedRelay(t);
        const status = (options = {}) => new Promise(resolve => {
            const ws = new WebSocket(address, options);
            ws.on("unexpected-response", (_request, response) => { resolve(response.statusCode); ws.terminate(); });
            ws.on("open", () => { resolve("open"); ws.terminate(); });
            ws.on("error", () => { });
        });
        assert.equal(await status(), 404);
        // Nothing that is no WebSocket handshake may hurt the relay.
        for (const headers of [{ upgrade: "websocket" }, { upgrade: "nonsense", "sec-websocket-key": "x", "sec-websocket-version": "99" }]) {
            const answer = await new Promise(resolve => request(address.replace("ws:", "http:"),
                { headers: { ...headers, connection: "Upgrade", authorization: "Bearer " + TOKEN } },
                response => { resolve(response.statusCode); response.resume(); }).on("error", resolve).end());
            assert.equal(answer, 400);
        }
        const talkative = new WebSocket(address, { headers: { authorization: "Bearer " + TOKEN } });
        talkative.on("open", () => talkative.send('{"t":"checked","result":"ok"}'));
        await new Promise(resolve => talkative.on("close", resolve));
        const nonsense = new WebSocket(address, { headers: { authorization: "Bearer " + TOKEN } });
        const answer = new Promise<string>(resolve => nonsense.on("message", (data, binary) => { if (!binary) resolve(data.toString()); }));
        nonsense.on("open", () => nonsense.send(Buffer.from("HTTP/1.1 200 OK\r\n\r\n")));
        assert.equal(await answer, '{"t":"checked","result":"discord_unavailable"}');
        assert.equal((await lobby()).status, 503);
        assert.deepEqual(web.asked, []);
        const many = await Promise.all(Array.from({ length: 24 }, () => status({ headers: { authorization: "Bearer " + TOKEN } })));
        assert.ok(many.includes("open") && many.includes(429), String(many));
        await assert.rejects(carry(), /429/);
    });
});
