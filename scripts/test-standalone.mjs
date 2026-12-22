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

    // Later lines update the running overlay. A layer keeps its connection for as long as its number stays the same.
    const own = await host("ABCDEFGHJKLMNPQT");
    const friends = [];
    for (const key of ["ABCDEFGHJKLMNPQU", "ABCDEFGHJKLMNPQV"]) {
        await host(key);
        friends.push({ socket: sockets.at(-1), key });
    }
    const watch = async ({ key }, layer) => {
        const joined = await post("/join", key);
        return { layer, sessionId: joined.sessionId, viewerToken: joined.viewerToken, area };
    };
    const heard = [];
    child = spawn("desktop/bin/Debug/net10.0-windows/LookHere.exe", ["--overlay"],
        { windowsHide: true, stdio: ["pipe", "pipe", "inherit"] });
    createInterface({ input: child.stdout }).on("line", line => heard.push(line));
    const show = payload => child.stdin.write(JSON.stringify({ wsUrl, ...payload }) + "\n");
    async function hears(check, what) {
        const deadline = Date.now() + 8000;
        while (!heard.some(check)) {
            assert.ok(Date.now() < deadline, what + "; heard " + JSON.stringify(heard));
            await delay(20);
        }
        await delay(300);
        heard.length = 0;
    }
    const sharing = { layer: 1, ...own, region: area }, first = await watch(friends[0], 2);
    show({ ...sharing, viewer: first });
    await hears((line, _, all) => all.includes("1 host-ready") && all.some(l => l.startsWith('2 {"t":"ready"')), "both layers connect");
    const connections = relay.connectionCount();
    const moved = { x: 40, y: 30, width: 640, height: 360 };
    show({ ...sharing, region: moved, scale: 1.5, drawing: false, viewer: { ...first, area: moved, paused: true } });
    child.stdin.write("not json\n");
    show({ ...sharing, viewer: first });
    await delay(600);
    assert.deepEqual(heard, [], "moving, pausing and options keep both connections");
    assert.equal(relay.connectionCount(), connections);

    friends[0].socket.send(JSON.stringify({ t: "end" }));
    await hears(line => line.startsWith('2 {"t":"end"'), "the friend's stream ends");
    show({ ...sharing, viewer: first });
    await delay(400);
    assert.deepEqual(heard, [], "an ended layer does not come back");
    show({ ...sharing, viewer: await watch(friends[1], 3) });
    await hears(line => line.startsWith('3 {"t":"ready"'), "the next stream connects");
    show(sharing);
    await delay(400);
    assert.deepEqual(heard, [], "your own sharing never reconnected");
    const closed = once(child, "exit", { signal: AbortSignal.timeout(5000) });
    child.stdin.end();
    assert.equal((await closed)[0], 0);
    console.log("PASS overlay updates in place, layers come and go independently");
} finally {
    child?.kill();
    for (const ws of sockets) ws.close();
    await relay.close();
}
