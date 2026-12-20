// Run from the checkout on Windows. A synthetic cursor moves on the primary display.
import { spawn, execFileSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { once } from "node:events";
import { setTimeout as delay } from "node:timers/promises";
import { createLookHereServer } from "../server/dist/src/server.js";

const server = createLookHereServer();
const base = "http://127.0.0.1:" + await server.listen(0);
const discoveryKey = randomBytes(16).toString("hex");
async function post(path) {
    return (await fetch(base + "/api/sessions" + path, {
        method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ discoveryKey, name: "Benchmark" })
    })).json();
}
const session = await post("");
async function connect(role, token) {
    const ws = new WebSocket(session.wsUrl);
    await once(ws, "open");
    ws.send(JSON.stringify({ t:"auth", role, token, sessionId: session.sessionId }));
    await once(ws, "message");
    return ws;
}
const host = await connect("host", session.hostToken);
const viewer = await connect("viewer", (await post("/join")).viewerToken);
const child = spawn(process.argv[2], [], { windowsHide:true, stdio:["pipe","ignore","inherit"] });
child.stdin.write(JSON.stringify(session)+"\n");
function stats() {
    const output = execFileSync("powershell.exe", ["-NoProfile","-Command",
        "$p=Get-Process -Id " + child.pid + "; @($p.TotalProcessorTime.TotalMilliseconds,$p.WorkingSet64) | ConvertTo-Json"], {windowsHide:true});
    const [cpu, ram] = JSON.parse(output);
    return {cpu, ram, at:performance.now()};
}
function report(from,to) {
    return {corePercent: 100*(to.cpu-from.cpu)/(to.at-from.at), workingMiB:to.ram/1048576};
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
            latency.push(performance.now()-sent.get(msg.x));
            bytes += Buffer.byteLength(e.data);
        }
    };
    for (let i=0;i<125;i++) {
        const x=(i+1)/250;
        sent.set(x,performance.now());
        viewer.send(JSON.stringify({t:"p",x,y:0.46}));
        await delay(38);
    }
    const active = stats();
    viewer.send('{"t":"h"}');
    latency.sort((a,b)=>a-b);
    console.log({idle:report(start,idle), active:report(idle,active), frames:latency.length,
        receivedJsonBytes:bytes, relayMedianMs:latency[62], relayP95Ms:latency[118]});
} finally {
    child.stdin.end();
    host.close();
    viewer.close();
    await server.close();
}
