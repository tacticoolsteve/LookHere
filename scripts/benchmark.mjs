// Run from the checkout on Windows. A synthetic cursor moves on the primary display.
import { spawn, execFileSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { once } from "node:events";
import { setTimeout as delay } from "node:timers/promises";
import { createLookHereServer } from "../server/dist/src/server.js";

const zigzag = process.argv.includes('--zigzag');
const wiggle = zigzag || process.argv.includes("--wiggle");
const server = createLookHereServer();
const base = "http://127.0.0.1:" + await server.listen(0);
const discoveryKey = randomBytes(16).toString("hex");
async function post(path, name = "Benchmark") {
    return (await fetch(base + "/api/sessions" + path, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ discoveryKey, name })
    })).json();
}
const session = await post("");
async function connect(role, token) {
    const ws = new WebSocket(session.wsUrl);
    await once(ws, "open");
    ws.send(JSON.stringify({ t: "auth", role, token, ...(wiggle && role === "viewer" ? { cursorColor: "#B49AFB" } : {}), sessionId: session.sessionId }));
    await once(ws, "message");
    return ws;
}
const host = await connect("host", session.hostToken);
const viewer = await connect("viewer", (await post("/join")).viewerToken);
const child = spawn(process.argv[2], [], { windowsHide: true, stdio: ["pipe", "ignore", "inherit"] });
child.stdin.write(JSON.stringify({ ...session, drawing: true }) + "\n");
function stats() {
    const output = execFileSync("powershell.exe", ["-NoProfile", "-Command",
        "$p=Get-Process -Id " + child.pid + "; @($p.TotalProcessorTime.TotalMilliseconds,$p.WorkingSet64) | ConvertTo-Json"], { windowsHide: true });
    const [cpu, ram] = JSON.parse(output);
    return { cpu, ram, at: performance.now() };
}
function report(from, to) {
    return { corePercent: +(100 * (to.cpu - from.cpu) / (to.at - from.at)).toFixed(2), workingMiB: +(to.ram / 1048576).toFixed(2) };
}
try {
    await delay(1500);
    if (server.connectionCount() !== 3) throw Error("Overlay didn't join");
    const start = stats();
    await delay(3000);
    const idle = stats();
    const sent = new Map(), latency = [];
    let bytes = 0;
    host.onmessage = e => {
        const msg = JSON.parse(e.data);
        if (msg.t === "p") {
            latency.push(performance.now() - sent.get(msg.x));
            bytes += Buffer.byteLength(e.data);
        }
    };
    for (let i = 0; i < 125; i++) {
        const x = (i + 1) / 250;
        sent.set(x, performance.now());
        viewer.send(JSON.stringify({ t: "p", x, y: 0.46 }));
        await delay(38);
    }
    const active = stats();
    viewer.send('{"t":"h"}');
    await delay(200);
    let drawFrames = 0, drawBytes = 0;
    host.onmessage = e => {
        const msg = JSON.parse(e.data);
        if (msg.t === "d") {
            drawFrames++;
            drawBytes += Buffer.byteLength(e.data);
        }
    };
    const drawStart = stats();
    const frames = wiggle ? 180 : 75;
    for (let i = 0; i < frames; i++) {
        const t = i / (frames - 1);
        const x = Math.round((zigzag ? 0.1 + 0.8 * Math.abs((i % 40) / 20 - 1) : wiggle ? 0.5 + 0.40 * Math.sin(t * Math.PI * 18) : 0.15 + 0.7 * t) * 10000) / 10000;
        const y = Math.round((zigzag ? 0.16 + 0.68 * Math.abs((i % 8) / 4 - 1) : wiggle ? 0.5 + 0.34 * Math.sin(t * Math.PI * 46) : 0.46 + 0.12 * Math.sin(t * Math.PI * 2)) * 10000) / 10000;
        viewer.send(JSON.stringify({ t: "d", s: 1, x, y }));
        await delay(32);
    }
    if (wiggle) await delay(100);
    const drawActive = stats();
    await delay(1200);
    const drawEnd = stats();
    latency.sort((a, b) => a - b);
    console.log(JSON.stringify({
        idle: report(start, idle),
        active: report(idle, active),
        drawing: report(drawStart, drawActive),
        drawingFade: report(drawActive, drawEnd),
        pointer: {
            frames: latency.length, receivedJsonBytes: bytes,
            relayMedianMs: +(latency[62] ?? 0).toFixed(3), relayP95Ms: +(latency[118] ?? 0).toFixed(3)
        },
        draw: { frames: drawFrames, receivedJsonBytes: drawBytes }
    }, null, 2));
} finally {
    child.stdin.end();
    host.close();
    viewer.close();
    await server.close();
}
