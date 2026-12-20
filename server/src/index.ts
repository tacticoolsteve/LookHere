import { createDiscordIntegration } from "./discord.js";
import { createLookHereServer } from "./server.js";

const port = Number(process.env.PORT ?? 8787);
const host = process.env.HOST ?? "127.0.0.1";
const trustProxy = process.env.TRUST_PROXY === "1" || process.env.RENDER === "true";

if (!Number.isInteger(port) || port <= 0 || port > 65535) {
    console.error("Invalid PORT value");
    process.exit(1);
}

const log = (line: string) => console.log(`[lookhere] ${line}`);

// Optional Discord integration. Without both values the relay works as before and the desktop app
// uses manual lobby codes. The bot token is read from the environment only and never sent to clients.
const discord = createDiscordIntegration({
    botToken: process.env.DISCORD_BOT_TOKEN,
    clientId: process.env.DISCORD_CLIENT_ID,
    log
});
if (discord.configured) {
    discord.start();
    log("Discord lobby matching enabled");
} else {
    log("Discord lobby matching not configured (manual lobby codes only)");
}

const lookhere = createLookHereServer({
    trustProxy,
    log,
    discord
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
