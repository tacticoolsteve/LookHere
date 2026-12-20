// One private, short-lived session. No Discord data, identifiers or images.
import { randomBytes } from "node:crypto";
import { readFileSync } from "node:fs";
import { spawn, execFileSync } from "node:child_process";
import { setTimeout as delay } from "node:timers/promises";
import { once } from "node:events";
const {origin,route} = JSON.parse(readFileSync(new URL("../plugin/production.json",import.meta.url)));
const discoveryKey = randomBytes(18).toString("base64url");
const signal = AbortSignal.timeout(30000);
const clients=[];
let child;
function probe(mode) {
    if (child) execFileSync("tests/windows/bin/Debug/net10.0-windows/Windows.exe",["--probe",String(child.pid),mode],{stdio:"inherit",windowsHide:true});
}
async function post(path,body) {
    const response=await fetch(origin + "/api/sessions" + path,{
        method:"POST",headers:{"content-type":"application/json"},signal,redirect:"error",
        body:JSON.stringify({discoveryKey,...body})
    });
    if(!response.ok) throw Error("HTTP "+response.status);
    return response.json();
}
// Keep one listener installed so consecutive count + pointer frames can't race a re-subscription.
const waits = new WeakMap();
function wait(ws,type) {
    return new Promise((resolve,reject)=>{
        const cancel = () => reject(Error("Timed out waiting for " + type));
        signal.addEventListener("abort",cancel,{once:true});
        waits.set(ws,{type,receive(data) {
            signal.removeEventListener("abort",cancel);
            waits.delete(ws);
            resolve(data);
        }});
    });
}
async function connect(role,session,token) {
    const url=origin.replace("https:","wss:")+route;
    if(session.wsUrl!==url)throw Error("Relay returned unexpected socket endpoint");
    console.log("Connecting",role);
    const ws=new WebSocket(url);
    ws.addEventListener("close",e=>console.log(role,"closed",e.code));
    clients.push(ws);
    ws.onmessage=e=>{
        const data=JSON.parse(e.data);
        const pending=waits.get(ws);
        if(pending?.type===data.t)pending.receive(data);
    };
    await once(ws,"open",{signal});
    ws.send(JSON.stringify({t:"auth",role,sessionId:session.sessionId,token}));
    await wait(ws,"ready");
    return ws;
}
try {
    const start=performance.now();
    const health=await (await fetch(origin+"/health",{signal})).json();
    console.log("Health",health.status,health.version,Math.round(performance.now()-start),"ms, uptime",health.uptimeSeconds);
    const session=await post("",{config:{access:"code"}});
    const host=await connect("host",session,session.hostToken);
    const overlay=await connect("overlay",session,session.overlayToken);
    if(process.argv.includes("--native")){
        child=spawn("release/bundle/LookHereOverlay.exe",[],{windowsHide:true,stdio:["pipe","ignore","inherit"]});
        child.stdin.write(JSON.stringify({wsUrl:session.wsUrl,sessionId:session.sessionId,overlayToken:session.overlayToken,
            region:{x:200,y:100,width:1200,height:900}})+"\n");
        await delay(2300);
        probe("idle");
    }
    const joined=await post("/join",{name:"Test",code:session.joinCode});
    let viewer=await connect("viewer",joined,joined.viewerToken);
    for(let i=0;i<2;i++){
        let received=wait(overlay,"p");
        const t=performance.now();
        viewer.send(JSON.stringify({t:"p",x:.25,y:.75}));
        const p=await received;
        if(p.x!==.25||p.y!==.75)throw Error("Mapping");
        console.log("Pointer relay",Math.round(performance.now()-t),"ms");
        if(child){await delay(250);probe("active");}
        received=wait(overlay,"h");
        if(!i) viewer.close(); else viewer.send('{"t":"h"}');
        await received;
        if(child){await delay(250);probe("idle");}
        if(!i) viewer=await connect("viewer",joined,joined.viewerToken);
    }
    host.send('{"t":"end"}');
    await wait(overlay,"end");
    console.log("PASS create, join, disconnect hide, reconnect, release, end");
} finally { child?.stdin.end(); for(const client of clients)client.close(); }
