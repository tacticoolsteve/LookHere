import { createHash } from "node:crypto";
import { request as httpRequest } from "node:http";
import type { Duplex } from "node:stream";
import { connect as connectTls } from "node:tls";
import { WebSocket } from "ws";

/**
 * Discord integration for the lookup relay.
 *
 * The relay can hold one official Discord bot connection (token stays on the server in the
 * DISCORD_BOT_TOKEN environment variable). It only reads voice states so the desktop app can
 * match people who are in the same guild voice channel. No message content, no member intent,
 * no gateway connection is made from the desktop app.
 *
 * Discord API limits that shape this code:
 * - Bots only see voice states of guilds they are in and channels they can view. Group DMs and
 *   DM calls are not visible. Those users keep the manual lobby code fallback.
 * - The GUILD_VOICE_STATES intent is not privileged; GUILD_MEMBERS is privileged and not used,
 *   so member names depend on the member object Discord attaches to voice state events.
 * - Voice state updates are push-only. The relay keeps a small in-memory cache and reconnects
 *   with backoff when the gateway closes.
 */

export interface DiscordUser {
    id: string;
    username: string;
    handle?: string;
    avatar?: string;
    expires?: number;
}

export interface LobbyMember {
    id: string;
    name: string;
    streaming: boolean;
}

export interface LobbyStream {
    handle?: string;
    userId: string;
    name: string;
}

export interface LobbyInfo {
    guildId: string;
    guildName: string | null;
    channelId: string;
    channelName: string | null;
    members: LobbyMember[];
    streams: LobbyStream[];
}

export interface DiscordDirectory {
    readonly configured: boolean;
    readonly clientId: string | null;
    botReady(): boolean;
    verifyUser(token: string): Promise<DiscordUser | null>;
    /** The same check over a connection to Discord that the person's own app provides. */
    verifyThrough?(token: string, carrier: Duplex): Promise<DiscordUser | null>;
    /** True while Discord does not answer this server and the last check of this sign-in is getting old. */
    needsCarrier?(token: string): boolean;
    lobbyFor(userId: string): LobbyInfo | null;
    nicknameFor?(guildId: string, userId: string): string | undefined;
    /** False while Discord has not re-sent a server's voice states, so a missing member proves nothing. */
    guildReady?(guildId: string): boolean;
    /** True shortly after a new bot login or a server outage, while voice states are still arriving. */
    syncing?(): boolean;
    onChange?(callback: () => void): void;
    close(): Promise<void>;
}

interface ChannelRecord {
    name: string;
    type: number;
}

interface VoiceRecord {
    nickname?: string;
    channelId: string | null;
    selfStream: boolean;
    name: string | null;
}

interface GuildRecord {
    id: string;
    name: string | null;
    channels: Map<string, ChannelRecord>;
    voice: Map<string, VoiceRecord>;
}

export const GATEWAY_INTENTS = (1 << 0) | (1 << 7); // GUILDS | GUILD_VOICE_STATES
export const GATEWAY_URL = "wss://gateway.discord.gg/?v=10&encoding=json";
const SYNC_WINDOW_MS = 30000;

function memberName(member: any): string | null {
    if (!member || typeof member !== "object") return null;
    const nick = typeof member.nick === "string" && member.nick.trim() ? member.nick.trim() : "";
    const user = member.user;
    const global = user && typeof user.global_name === "string" && user.global_name.trim() ? user.global_name.trim() : "";
    const username = user && typeof user.username === "string" && user.username.trim() ? user.username.trim() : "";
    const name = nick || global || username;
    return name ? name.slice(0, 64) : null;
}

/** In-memory cache of guild voice states, fed only by gateway events. */
export class VoiceDirectory {
    private readonly guilds = new Map<string, GuildRecord>();
    /** Servers the bot belongs to whose voice states are not known right now, and since when. */
    private readonly pending = new Map<string, number>();

    /** Starts over after a new bot login. Discord lists the servers first and sends each one afterwards. */
    reset(guilds?: unknown): void {
        this.guilds.clear();
        this.pending.clear();
        if (!Array.isArray(guilds)) return;
        for (const guild of guilds) if (typeof guild?.id === "string") this.pending.set(guild.id, Date.now());
    }

    isCurrent(guildId: string): boolean { return !this.pending.has(guildId); }

    syncing(now = Date.now()): boolean {
        // A server can stay unavailable for hours. Only recent gaps count as still arriving.
        for (const since of this.pending.values()) if (now - since < SYNC_WINDOW_MS) return true;
        return false;
    }

    guild(guildId: string): GuildRecord | undefined {
        return this.guilds.get(guildId);
    }

    apply(event: { t: string; d: any }): void {
        const d = event.d;
        if (!d || typeof d !== "object") return;
        switch (event.t) {
            case "GUILD_CREATE": return this.upsertGuild(d);
            case "GUILD_UPDATE": {
                const guild = this.guilds.get(String(d.id));
                if (guild) {
                    if (typeof d.name === "string") guild.name = d.name;
                    if (Array.isArray(d.channels)) this.replaceChannels(guild, d.channels);
                }
                return;
            }
            case "GUILD_DELETE": {
                // "unavailable" is a Discord outage. Without it the bot was removed from the server.
                const id = String(d.id);
                this.guilds.delete(id);
                if (d.unavailable === true) this.pending.set(id, Date.now());
                else this.pending.delete(id);
                return;
            }
            case "CHANNEL_CREATE":
            case "CHANNEL_UPDATE": {
                const guild = this.guilds.get(String(d.guild_id));
                if (guild && typeof d.id === "string" && typeof d.type === "number") {
                    guild.channels.set(d.id, { name: typeof d.name === "string" ? d.name : "", type: d.type });
                }
                return;
            }
            case "CHANNEL_DELETE": {
                const guild = this.guilds.get(String(d.guild_id));
                if (guild && typeof d.id === "string") {
                    guild.channels.delete(d.id);
                    for (const [id, state] of guild.voice) if (state.channelId === d.id) guild.voice.delete(id);
                }
                return;
            }
            case "VOICE_STATE_UPDATE": return this.voiceState(d);
            default: return;
        }
    }

    private upsertGuild(d: any): void {
        const id = String(d.id ?? "");
        if (!id) return;
        if (d.unavailable === true) {
            if (!this.pending.has(id)) this.pending.set(id, Date.now());
            return;
        }
        this.pending.delete(id);
        const guild: GuildRecord = {
            id,
            name: typeof d.name === "string" ? d.name : null,
            channels: new Map(),
            voice: new Map()
        };
        if (Array.isArray(d.channels)) this.replaceChannels(guild, d.channels);
        if (Array.isArray(d.voice_states)) {
            for (const state of d.voice_states) this.applyVoiceState(guild, state);
        }
        this.guilds.set(id, guild);
    }

    private replaceChannels(guild: GuildRecord, channels: any[]): void {
        const next = new Map<string, ChannelRecord>();
        for (const channel of channels) {
            if (channel && typeof channel.id === "string" && typeof channel.type === "number") {
                next.set(channel.id, { name: typeof channel.name === "string" ? channel.name : "", type: channel.type });
            }
        }
        guild.channels = next;
    }

    private voiceState(d: any): void {
        const guildId = String(d.guild_id ?? "");
        const userId = String(d.user_id ?? "");
        if (!guildId || !userId) return;
        let guild = this.guilds.get(guildId);
        if (!guild) {
            guild = { id: guildId, name: null, channels: new Map(), voice: new Map() };
            this.guilds.set(guildId, guild);
        }
        this.applyVoiceState(guild, d);
    }

    private applyVoiceState(guild: GuildRecord, d: any): void {
        const userId = String(d.user_id ?? "");
        if (!userId) return;
        const channelId = typeof d.channel_id === "string" ? d.channel_id : null;
        const name = memberName(d.member) ?? guild.voice.get(userId)?.name ?? null;
        if (!channelId) {
            guild.voice.delete(userId);
            return;
        }
        const nickname = d.member && Object.hasOwn(d.member, "nick")
            ? (typeof d.member.nick === "string" ? d.member.nick.trim() || undefined : undefined)
            : guild.voice.get(userId)?.nickname;
        guild.voice.set(userId, { channelId, selfStream: d.self_stream === true, name, nickname });
    }

    nicknameFor(guildId: string, userId: string): string | undefined {
        return this.guilds.get(guildId)?.voice.get(userId)?.nickname;
    }

    /** The voice lobby of one user as seen by the bot, or null when the user is not in a visible voice channel. */
    lobbyFor(userId: string): LobbyInfo | null {
        for (const guild of this.guilds.values()) {
            const self = guild.voice.get(userId);
            if (!self?.channelId) continue;
            const channel = guild.channels.get(self.channelId);
            if (!channel || ![2, 13].includes(channel.type)) continue;
            const members: LobbyMember[] = [];
            const streams: LobbyStream[] = [];
            for (const [id, state] of guild.voice) {
                if (state.channelId !== self.channelId) continue;
                const name = state.name ?? "Member";
                members.push({ id, name, streaming: state.selfStream });
                if (state.selfStream) streams.push({ userId: id, name });
            }
            return {
                guildId: guild.id,
                guildName: guild.name,
                channelId: self.channelId,
                channelName: channel?.name ?? null,
                members,
                streams
            };
        }
        return null;
    }
}

export interface DiscordBotOptions {
    token: string;
    gatewayUrl?: string;
    changed?: () => void;
    log?: (line: string) => void;
}

/** Minimal official gateway client: identify with GUILDS and GUILD_VOICE_STATES, keep voice states fresh. */
export class DiscordBot {
    readonly directory = new VoiceDirectory();
    private ws: WebSocket | null = null;
    private closed = false;
    private ready = false;
    private seq: number | null = null;
    private heartbeat: NodeJS.Timeout | null = null;
    private reconnectTimer: NodeJS.Timeout | null = null;
    private attempts = 0;
    private sessionId: string | null = null;
    private awaitingAck = false;
    private lastIdentify = 0;
    private helloTimer?: NodeJS.Timeout;
    private resumeUrl?: string;
    private readonly gatewayUrl: string;

    constructor(private readonly options: DiscordBotOptions) {
        this.gatewayUrl = options.gatewayUrl ?? GATEWAY_URL;
    }

    get isReady(): boolean {
        return this.ready;
    }

    start(): void {
        if (this.closed || this.ws) return;
        this.connect();
    }

    private log(line: string): void {
        this.options.log?.(line);
    }

    private connect(): void {
        if (this.closed) return;
        let socket: WebSocket;
        try {
            socket = new WebSocket(this.sessionId && this.resumeUrl ? this.resumeUrl : this.gatewayUrl, { handshakeTimeout: 15000 });
        } catch (error) {
            this.log(`discord gateway create failed: ${error instanceof Error ? error.message : "unknown"}`);
            this.scheduleReconnect();
            return;
        }
        this.ws = socket;
        this.ready = false;
        this.helloTimer = setTimeout(() => socket.terminate(), 30000);
        this.helloTimer.unref();
        this.log("discord gateway connecting");

        socket.on("message", data => {
            if (this.ws !== socket) return;
            this.handle(data.toString());
        });
        socket.on("close", (code) => {
            if (this.ws !== socket) return;
            this.ws = null;
            this.ready = false;
            this.clearHeartbeat();
            this.options.changed?.();
            this.log(`discord gateway closed (${code})`);
            if ([4004, 4007, 4009, 4010, 4011, 4012, 4013, 4014].includes(code)) this.sessionId = null;
            if (code === 4004 || code === 4010 || code === 4011 || code === 4012 || code === 4013 || code === 4014) {
                this.log("discord gateway configuration rejected, check token and intents then restart");
                return;
            }
            this.scheduleReconnect();
        });
        socket.on("error", error => {
            if (this.ws !== socket) return;
            this.log(`discord gateway error: ${error instanceof Error ? error.message : "unknown"}`);
        });
    }

    private scheduleReconnect(): void {
        if (this.closed || this.reconnectTimer) return;
        this.attempts++;
        const delay = Math.max(this.sessionId ? 0 : this.lastIdentify + 5500 - Date.now(),
            Math.min(60000, 1000 * (2 ** Math.min(this.attempts - 1, 6))));
        this.reconnectTimer = setTimeout(() => {
            this.reconnectTimer = null;
            this.connect();
        }, delay);
        this.reconnectTimer.unref?.();
    }

    private clearHeartbeat(): void {
        clearTimeout(this.helloTimer);
        if (this.heartbeat) clearTimeout(this.heartbeat);
        this.awaitingAck = false;
        this.heartbeat = null;
    }

    private send(payload: unknown): void {
        const socket = this.ws;
        if (!socket || socket.readyState !== WebSocket.OPEN) return;
        try {
            socket.send(JSON.stringify(payload));
        } catch {
            /* the close handler reconnects */
        }
    }

    private handle(text: string): void {
        let msg: any;
        try {
            msg = JSON.parse(text);
        } catch {
            return;
        }
        if (msg === null || typeof msg !== "object") return;
        if (typeof msg.s === "number") this.seq = msg.s;
        switch (msg.op) {
            case 10: {
                const interval = Number(msg.d?.heartbeat_interval);
                if (this.heartbeat || !Number.isFinite(interval) || interval < 1000) {
                    this.ws?.terminate();
                    return;
                }
                const beat = () => {
                    if (this.awaitingAck) { this.ws?.terminate(); return; }
                    this.awaitingAck = true;
                    this.send({ op: 1, d: this.seq });
                    this.heartbeat = setTimeout(beat, interval);
                    this.heartbeat.unref();
                };
                this.heartbeat = setTimeout(beat, Math.floor(interval * Math.random()));
                this.heartbeat.unref();
                if (this.sessionId && this.seq !== null) {
                    this.send({ op: 6, d: { token: this.options.token, session_id: this.sessionId, seq: this.seq } });
                    return;
                }
                this.seq = null;
                this.lastIdentify = Date.now();
                this.send({
                    op: 2,
                    d: {
                        token: this.options.token,
                        intents: GATEWAY_INTENTS,
                        properties: { os: process.platform, browser: "lookhere-relay", device: "lookhere-relay" }
                    }
                });
                return;
            }
            case 11: this.awaitingAck = false; return;
            case 1: {
                this.send({ op: 1, d: this.seq });
                return;
            }
            case 7: {
                // Discord asks for an immediate reconnect.
                this.ws?.terminate();
                return;
            }
            case 9: {
                if (msg.d !== true) this.sessionId = null;
                this.ws?.terminate();
                return;
            }
            case 0: {
                if (typeof msg.t !== "string") return;
                try {
                    if (msg.t === "READY" || msg.t === "RESUMED") {
                        clearTimeout(this.helloTimer);
                        if (msg.t === "READY") {
                            this.directory.reset(msg.d?.guilds);
                            this.sessionId = msg.d?.session_id ?? null;
                            const url = msg.d?.resume_gateway_url;
                            this.resumeUrl = typeof url === "string" && /^wss:\/\/[a-z0-9.-]+\.discord\.gg\/?$/i.test(url)
                                ? url.replace(/\/$/, "") + "/?v=10&encoding=json" : undefined;
                        }
                        this.ready = true;
                        this.attempts = 0;
                        this.log(msg.t === "READY" ? "discord gateway ready" : "discord gateway resumed");
                        this.options.changed?.();
                    } else {
                        this.directory.apply({ t: msg.t, d: msg.d });
                        if (this.ready && /^(VOICE_STATE_UPDATE|GUILD_CREATE|GUILD_DELETE|CHANNEL_DELETE)$/.test(msg.t)) this.options.changed?.();
                    }
                } catch (error) {
                    this.log(`discord event failed: ${error instanceof Error ? error.message : "unknown"}`);
                }
                return;
            }
            default:
                return;
        }
    }

    close(): void {
        this.closed = true;
        this.clearHeartbeat();
        if (this.reconnectTimer) clearTimeout(this.reconnectTimer);
        this.reconnectTimer = null;
        const socket = this.ws;
        this.ws = null;
        this.ready = false;
        try { socket?.close(1000, "shutdown"); } catch { /* ignore */ }
    }
}

export const DISCORD_API = "https://discord.com/api/v10";
/** Discord wants bots to name themselves in this form and may block those that do not. */
const USER_AGENT = "DiscordBot (relay, 1.0)";

/** Discord gave no usable answer, which says nothing about the token. */
export class DiscordUnavailable extends Error {
    /** @param retryAfterMs How long Discord asked to be left alone, or 0. */
    constructor(readonly reason: string, readonly retryAfterMs = 0) {
        super("Discord unavailable: " + reason);
    }
}

/** Hosting providers share their addresses between customers, and Cloudflare blocks an address for all of them. */
async function refusal(response: Response): Promise<DiscordUnavailable> {
    const text = (await response.text().catch(() => "")).slice(0, 8192).replace(/<[^>]*>/g, " ");
    const cloudflare = /error(?: code)?:?\s*(1\d{3})\b/i.exec(text)?.[1];
    const seconds = Number(response.headers.get("retry-after"));
    const wait = seconds > 0 ? Math.min(seconds, 3600) : response.status === 429 ? 60 : 0;
    return new DiscordUnavailable("HTTP " + response.status
        + (cloudflare ? ", blocked by Cloudflare (error " + cloudflare + ")" : "")
        + (wait ? ", asks to wait " + Math.ceil(wait) + " s" : ""), wait * 1000);
}

/** Checks an OAuth2 access token with the official /oauth2/@me endpoint. Never logs the token. */
export async function verifyDiscordToken(
    token: string,
    clientId: string,
    fetchImpl: typeof fetch = fetch
): Promise<DiscordUser | null> {
    if (typeof token !== "string" || token.length < 20 || token.length > 256 || /[\s]/.test(token)) return null;
    try {
        const response = await fetchImpl(`${DISCORD_API}/oauth2/@me`, {
            headers: { Authorization: `Bearer ${token}`, "User-Agent": USER_AGENT },
            signal: AbortSignal.timeout(6000)
        });
        // A token that Discord does not accept is always 401 here. 403 means this server is blocked, not the person.
        if (response.status === 401) return null;
        if (!response.ok) throw await refusal(response);
        const auth = await response.json() as any;
        if (auth?.application?.id !== clientId || !Array.isArray(auth.scopes) || !auth.scopes.includes("identify")
            || !(Date.parse(auth.expires) > Date.now())) return null;
        const body = auth.user;
        if (!body || typeof body.id !== "string" || !/^\d{5,32}$/.test(body.id)) return null;
        const username = typeof body.global_name === "string" && body.global_name.trim()
            ? body.global_name.trim()
            : typeof body.username === "string" && body.username.trim() ? body.username.trim() : "Discord user";
        return { id: body.id, username: username.slice(0, 64), handle: typeof body.username === "string" ? body.username : undefined, expires: Date.parse(auth.expires), ...(typeof body.avatar === "string" && /^(a_)?[a-f0-9]{32}$/.test(body.avatar) ? { avatar: body.avatar } : {}) };
    } catch (error) {
        if (error instanceof DiscordUnavailable) throw error;
        const { code, cause, name } = error as { code?: string; cause?: { code?: string; }; name?: string; };
        throw new DiscordUnavailable(cause?.code ?? code ?? name ?? "no answer");
    }
}

/**
 * Like fetch, over a connection to Discord that somebody else provides. Encryption starts here and ends at Discord,
 * and nothing is sent before Discord's certificate was verified. Whoever carries the bytes can neither read nor
 * change them.
 */
export function fetchThrough(carrier: Duplex, ca?: string): typeof fetch {
    return (input, init) => new Promise<Response>((resolve, reject) => {
        const url = new URL(String(input));
        const socket = connectTls({ socket: carrier, servername: url.hostname, ca, ALPNProtocols: ["http/1.1"] });
        const fail = (error: Error) => {
            reject(error);
            socket.destroy();
        };
        socket.on("error", fail);
        socket.on("close", () => reject(new Error("closed")));
        init?.signal?.addEventListener("abort", () => fail(new Error("timeout")));
        socket.once("secureConnect", () => {
            if (!socket.authorized) return fail(new Error("untrusted"));
            const request = httpRequest({
                createConnection: () => socket, host: url.hostname, path: url.pathname,
                headers: { ...init?.headers as Record<string, string>, Host: url.host, Accept: "application/json", Connection: "close" }
            }, response => {
                const parts: Buffer[] = [];
                let size = 0;
                response.on("data", (part: Buffer) => {
                    size += part.length;
                    if (size > 65536) fail(new Error("too large"));
                    else parts.push(part);
                });
                response.on("error", fail);
                response.on("end", () => {
                    try {
                        resolve(new Response(size ? Buffer.concat(parts) : null, { status: response.statusCode,
                            headers: { "retry-after": response.headers["retry-after"] ?? "" } }));
                    } catch (error) { reject(error); }
                });
            });
            request.on("error", fail);
            request.end();
        });
    });
}

/** How long a successful sign-in check stands in while Discord cannot answer. */
const TRUST_MS = 10 * 60 * 1000;
/** From this age on, the person's app is asked to carry a new check, so that the old one never runs out. */
const CARRY_AGE_MS = 4 * 60 * 1000;
const VERIFY_PATIENCE_MS = 2000;

export interface DiscordIntegrationOptions {
    botToken?: string;
    clientId?: string;
    log?: (line: string) => void;
    /** Test hook: replaces the real network token check. */
    verify?: (token: string) => Promise<DiscordUser | null>;
    /** Test hook: replaces the real gateway address. */
    gatewayUrl?: string;
    /** Test hook: the certificate of a simulated Discord. */
    ca?: string;
}

/** Wires the bot (server-side token) and OAuth user verification into one directory. */
export function createDiscordIntegration(options: DiscordIntegrationOptions = {}): DiscordDirectory & { start(): void; } {
    const botToken = options.botToken?.trim() || "";
    const clientId = options.clientId?.trim() || "";
    const configured = /^[0-9]{5,32}$/.test(clientId) && botToken.length >= 20;
    let changed: (() => void) | undefined;
    const bot = configured ? new DiscordBot({ token: botToken, gatewayUrl: options.gatewayUrl, log: options.log, changed: () => changed?.() }) : null;
    const verify = options.verify ?? ((token: string) => verifyDiscordToken(token, clientId));
    const cache = new Map<string, { user: DiscordUser; checkedAt: number; recheckAt: number; trustedUntil: number; }>();
    const checks = new Map<string, Promise<DiscordUser | null>>();
    /** Discord asked to be left alone until then. Asking anyway only makes a block last longer. */
    let pausedUntil = 0;
    let trouble = "";
    let troubleLoggedAt = 0;
    let carrierLoggedAt = 0;

    function noteFailure(error: unknown): void {
        const now = Date.now();
        const reason = error instanceof DiscordUnavailable ? error.reason : "no answer";
        if (error instanceof DiscordUnavailable && error.retryAfterMs > 0) pausedUntil = now + error.retryAfterMs;
        if (trouble && now - troubleLoggedAt < 60000) return;
        trouble = reason;
        troubleLoggedAt = now;
        options.log?.("Discord cannot confirm sign-ins right now: " + reason);
    }

    // The cache key is a hash; the raw token is never stored.
    const keyOf = (token: string) => createHash("sha256").update(token).digest("base64url");

    function remember(key: string, user: DiscordUser | null): void {
        cache.delete(key);
        if (!user) return;
        const now = Date.now();
        const limit = user.expires ?? Infinity;
        if (cache.size >= 200) cache.delete(cache.keys().next().value!);
        cache.set(key, { user, checkedAt: now, recheckAt: Math.min(now + 60000, limit), trustedUntil: Math.min(now + TRUST_MS, limit) });
    }

    function check(key: string, token: string): Promise<DiscordUser | null> {
        const running = checks.get(key);
        if (running) return running;
        if (Date.now() < pausedUntil) return Promise.reject(new DiscordUnavailable("waiting as Discord asked"));
        const started = verify(token).then(user => {
            if (trouble) options.log?.("Discord confirms sign-ins again");
            trouble = "";
            remember(key, user);
            return user;
        }).catch(error => {
            noteFailure(error);
            const known = cache.get(key);
            if (known) known.recheckAt = Math.min(Date.now() + 15000, known.trustedUntil);
            throw error;
        }).finally(() => checks.delete(key));
        checks.set(key, started);
        return started;
    }

    async function verifyThrough(token: string, carrier: Duplex): Promise<DiscordUser | null> {
        try {
            const user = await verifyDiscordToken(token, clientId, fetchThrough(carrier, options.ca));
            remember(keyOf(token), user);
            return user;
        } catch (error) {
            // Says something about that person's connection, not about this server.
            const now = Date.now();
            if (now - carrierLoggedAt > 60000) {
                carrierLoggedAt = now;
                options.log?.("a sign-in check through a person's own connection failed: "
                    + (error instanceof DiscordUnavailable ? error.reason : "no answer"));
            }
            throw error;
        }
    }

    function needsCarrier(token: string): boolean {
        if (!trouble) return false;
        const known = cache.get(keyOf(token));
        return !known || Date.now() - known.checkedAt > CARRY_AGE_MS;
    }

    async function verifyUser(token: string): Promise<DiscordUser | null> {
        // Avoid asking Discord on every 5-second lobby poll.
        const key = keyOf(token);
        const now = Date.now();
        const hit = cache.get(key);
        if (hit && hit.recheckAt > now) return hit.user;
        const checking = check(key, token);
        if (!hit || hit.trustedUntil <= now) return checking;
        // Discord can be slow or down for a while. A check from the last few minutes keeps people connected
        // meanwhile. When Discord does answer, a rejected token still ends access at once.
        let timer: NodeJS.Timeout | undefined;
        const late = new Promise<DiscordUser>(resolve => { timer = setTimeout(() => resolve(hit.user), VERIFY_PATIENCE_MS); });
        try {
            return await Promise.race([checking, late]);
        } catch {
            return hit.user;
        } finally {
            clearTimeout(timer);
        }
    }

    return {
        configured,
        clientId: configured ? clientId : null,
        botReady: () => bot?.isReady === true,
        verifyUser,
        verifyThrough,
        needsCarrier,
        // Never serve cached voice states while the gateway is down.
        nicknameFor: (guildId, userId) => bot?.directory.nicknameFor(guildId, userId),
        lobbyFor: (userId: string) => (configured && bot && bot.isReady ? bot.directory.lobbyFor(userId) : null),
        guildReady: guildId => bot?.isReady === true && bot.directory.isCurrent(guildId),
        syncing: () => bot?.isReady === true && bot.directory.syncing(),
        onChange: callback => { changed = callback; },
        start: () => bot?.start(),
        close: async () => { bot?.close(); }
    };
}
