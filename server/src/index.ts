import { createLookHereServer } from "./server.js";

const port = Number(process.env.PORT ?? 8787);
const host = process.env.HOST ?? "127.0.0.1";
const trustProxy = process.env.TRUST_PROXY === "1" || process.env.RENDER === "true";

if (!Number.isInteger(port) || port <= 0 || port > 65535) {
    console.error("Invalid PORT value");
    process.exit(1);
}

const lookhere = createLookHereServer({
    trustProxy,
    log: line => console.log(`[lookhere] ${line}`)
});

const boundPort = await lookhere.listen(port, host);
console.log(`[lookhere] relay listening on http://${host}:${boundPort} (health: /health)`);

let stopping = false;
async function shutdown(signal: string): Promise<void> {
    if (stopping) return;
    stopping = true;
    console.log(`[lookhere] ${signal} received, shutting down`);
    await lookhere.close();
    process.exit(0);
}

process.on("SIGINT", () => { void shutdown("SIGINT"); });
process.on("SIGTERM", () => { void shutdown("SIGTERM"); });
