import { createLookHereServer } from "../server/dist/src/server.js";
import { spawn } from "node:child_process";
import { once } from "node:events";
import { createInterface } from "node:readline";
import { setTimeout as delay } from "node:timers/promises";
import assert from "node:assert/strict";

let change, channelId = "First";
const streams = ["A", "B", "C"].map(userId => ({ userId, name: userId, handle: userId }));
const discord = {
    configured: true, clientId: "12345678", botReady: () => true,
    verifyUser: async token => ({ id: token[0], username: token[0], handle: token[0] }),
    lobbyFor: () => ({
        guildId: "guild", channelId, channelName: channelId, streams,
        members: streams.map(({ userId: id, name }) => ({ id, name, streaming: true }))
    }),
    onChange: fn => { change = fn; }, close: async () => {}
};
let relay = createLookHereServer({ discord });
const port = await relay.listen(0);
const seen = new Set();
const children = streams.map(({userId}) => {
    const child = spawn("tests/standalone/bin/Debug/net10.0-windows/Fixture.exe", [userId], {
        windowsHide: true, env: { ...process.env, TEST_PORT: String(port) }, stdio: ["pipe", "pipe", "inherit"]
    });
    createInterface({ input: child.stdout }).on("line", channel => seen.add(channel + userId));
    return child;
});
const exits = Promise.all(children.map(child => once(child, "exit")));
try {
    for (const channel of ["First", "Second", "Restarted"]) {
        for (let i = 0; i < 350 && !streams.every(s => seen.has(channel + s.userId)); i++) await delay(100);
        assert.ok(streams.every(s => seen.has(channel + s.userId)), "two-way viewing in " + channel);
        console.log("PASS three clients switching and sharing in " + channel);
        if (channel === "First") {
            channelId = "Second";
            change();
        } else if (channel === "Second") {
            await relay.close();
            await delay(1800);
            channelId = "Restarted";
            relay = createLookHereServer({ discord });
            await relay.listen(port);
        }
    }
    for (const child of children) child.stdin.end();
    for (const [code] of await exits) assert.equal(code, 0);
} finally {
    for (const child of children) if (child.exitCode === null) child.kill();
    await relay.close();
}
