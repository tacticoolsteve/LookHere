import assert from "node:assert/strict";
import { once } from "node:events";
import { spawn } from "node:child_process";
import { createInterface } from "node:readline";
import { setTimeout as delay } from "node:timers/promises";
import { createLookHereServer } from "../server/dist/src/server.js";

// Debug builds accept loopback. Production binaries pin the public relay.
const relay = createLookHereServer();
const port = await relay.listen(0);
const wsUrl = "ws://127.0.0.1:" + port + "/ws";
const sockets = [];
let child;
async function post(path, discoveryKey) {
    const res = await fetch("http://127.0.0.1:" + port + "/api/sessions" + path, {
        method: "POST", headers: { "Content-Type": "application/json" }, body: JSON.stringify({ discoveryKey })
    });
    assert.ok(res.ok);
    return res.json();
}
async function host(key) {
    const { sessionId, hostToken, overlayToken } = await post("", key);
    const ws = new WebSocket(wsUrl);
    sockets.push(ws);
    await once(ws, "open");
    ws.send(JSON.stringify({ t: "auth", role: "host", sessionId, token: hostToken }));
    assert.equal(JSON.parse((await once(ws, "message"))[0].data).t, "ready");
    return { sessionId, overlayToken };
}
try {
    const shared = await host("ABCDEFGHJKLMNPQR");
    await host("ABCDEFGHJKLMNPQS");
    const { sessionId, viewerToken } = await post("/join", "ABCDEFGHJKLMNPQS");
    const area = { x: 0, y: 0, width: 1280, height: 720 };
    child = spawn("desktop/bin/Debug/net10.0-windows/LookHere.exe", ["--overlay"],
        { windowsHide: true, stdio: ["pipe", "pipe", "inherit"] });
    const lines = createInterface({ input: child.stdout });
    const input = lines[Symbol.asyncIterator]();
    async function next() {
        const timer = setTimeout(() => child.kill(), 8000);
        try { return (await input.next()).value; }
        finally { clearTimeout(timer); }
    }
    const joined = once(sockets[1], "message", { signal: AbortSignal.timeout(8000) });
    child.stdin.write(JSON.stringify({ wsUrl, ...shared, region: area, viewer: { sessionId, viewerToken, area, cursorColor: "#FF63B4" } }) + "\n");
    const statuses = [await next(), await next()];
    assert.ok(statuses.includes("host-ready"));
    assert.deepEqual(JSON.parse(statuses.find(s => s !== "host-ready")), { t: "ready", canPoint: true, codeRequired: false });
    assert.equal(JSON.parse((await joined)[0].data).viewer.color, "#FF63B4");
    const state = next();
    sockets[1].send(JSON.stringify({ t: "config", enabled: false }));
    assert.equal(JSON.parse(await state).canPoint, false);
    await delay(500);
    assert.equal(relay.connectionCount(), 4);
    sockets[0].send(JSON.stringify({ t: "end" }));
    assert.equal(await next(), "host-ended");
    assert.equal(await next(), "host-offline");
    sockets[1].send(JSON.stringify({ t: "config", enabled: true }));
    assert.equal(JSON.parse(await next()).canPoint, true);
    const exited = once(child, "exit", { signal: AbortSignal.timeout(5000) });
    child.stdin.end();
    assert.equal((await exited)[0], 0);
    console.log("PASS simultaneous host and viewer overlay, status pipe, disconnect");
} finally {
    child?.kill();
    for (const ws of sockets) ws.close();
    await relay.close();
}
