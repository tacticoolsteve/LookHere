import assert from "node:assert/strict";
import { generateKeyPairSync, randomBytes, sign } from "node:crypto";
import { createServer as createHttpsServer } from "node:https";
import { connect } from "node:net";
import type { TestContext } from "node:test";
import { WebSocket, WebSocketServer, type ClientOptions } from "ws";

import { createLookHereServer, type LookHereServer, type LookHereServerOptions } from "../src/server.js";

export interface Started {
    relay: LookHereServer;
    base: string;
    wsUrl: string;
    port: number;
}

export async function startRelay(t: TestContext, options: LookHereServerOptions = {}): Promise<Started> {
    const relay = createLookHereServer({ heartbeatMs: 10000, ...options });
    const port = await relay.listen(0, "127.0.0.1");
    t.after(async () => { await relay.close(); });
    return { relay, base: `http://127.0.0.1:${port}`, wsUrl: `ws://127.0.0.1:${port}/ws`, port };
}

export async function post(base: string, path: string, body: unknown, headers: Record<string, string> = {}): Promise<{ status: number; json: any; }> {
    const res = await fetch(base + path, {
        method: "POST",
        headers: { "content-type": "application/json", ...headers },
        body: typeof body === "string" ? body : JSON.stringify(body)
    });
    const text = await res.text();
    let json: any = null;
    try { json = text ? JSON.parse(text) : null; } catch { json = text; }
    return { status: res.status, json };
}

export function discoveryKey(): string {
    return randomBytes(18).toString("base64url");
}

export interface Gateway {
    url: string;
    logins: number;
    resumes: number;
    /** Whether a dropped bot connection may continue, and whether a new login receives the server right away. */
    resumable: boolean;
    sendsServer: boolean;
    send(payload: unknown): void;
    event(type: string, d: unknown): void;
    close(): void;
}

/** A stand-in for Discord's gateway with one server. It speaks only what the bot client needs. */
export async function startGateway(guild: () => { id: string; }): Promise<Gateway> {
    const server = new WebSocketServer({ host: "127.0.0.1", port: 0 });
    await new Promise<void>(resolve => server.once("listening", resolve));
    const address = server.address();
    assert.ok(address && typeof address === "object");
    let sequence = 0;
    const gateway: Gateway = {
        url: `ws://127.0.0.1:${address.port}`, logins: 0, resumes: 0, resumable: true, sendsServer: true,
        send: () => { },
        event: (type, d) => gateway.send({ op: 0, s: ++sequence, t: type, d }),
        close: () => { for (const ws of server.clients) ws.terminate(); server.close(); }
    };
    server.on("connection", ws => {
        gateway.send = payload => ws.send(JSON.stringify(payload));
        gateway.send({ op: 10, d: { heartbeat_interval: 41250 } });
        ws.on("message", raw => {
            const message = JSON.parse(raw.toString());
            if (message.op === 1) gateway.send({ op: 11 });
            if (message.op === 2) {
                gateway.logins++;
                gateway.event("READY", { session_id: "session", guilds: [{ id: guild().id, unavailable: true }] });
                if (gateway.sendsServer) gateway.event("GUILD_CREATE", guild());
            }
            if (message.op === 6) {
                if (!gateway.resumable) { gateway.send({ op: 9, d: false }); return; }
                gateway.resumes++;
                gateway.event("RESUMED", {});
            }
        });
    });
    return gateway;
}

/** A fresh certificate for one name, so that no private key has to be kept with the tests. */
function certificate(name: string): { key: string; cert: string; } {
    const { privateKey, publicKey } = generateKeyPairSync("ec", { namedCurve: "prime256v1" });
    const der = (tag: number, ...parts: Buffer[]): Buffer => {
        const { length } = Buffer.concat(parts);
        return Buffer.concat([Buffer.from(length < 128 ? [tag, length] : [tag, 0x82, length >> 8, length & 255]), ...parts]);
    };
    const hex = (text: string) => Buffer.from(text, "hex");
    const day = (offset: number) => der(0x17, Buffer.from(new Date(Date.now() + offset * 86400000).toISOString().replace(/^20|[-:T]|\.\d+/g, "")));
    const ecdsaWithSha256 = der(0x30, hex("06082a8648ce3d040302"));
    const subject = der(0x30, der(0x31, der(0x30, hex("0603550403"), der(0x0c, Buffer.from(name)))));
    const alternativeName = der(0x30, hex("0603551d11"), der(0x04, der(0x30, der(0x82, Buffer.from(name)))));
    const content = der(0x30, der(0xa0, hex("020102")), hex("020101"), ecdsaWithSha256, subject, der(0x30, day(-1), day(1)), subject,
        publicKey.export({ type: "spki", format: "der" }), der(0xa3, der(0x30, alternativeName)));
    const whole = der(0x30, content, ecdsaWithSha256, der(0x03, hex("00"), sign("sha256", content, privateKey)));
    return {
        key: privateKey.export({ type: "pkcs8", format: "pem" }).toString(),
        cert: "-----BEGIN CERTIFICATE-----\n" + whole.toString("base64").replace(/.{64}/g, "$&\n") + "\n-----END CERTIFICATE-----\n"
    };
}

export interface FakeDiscord {
    port: number;
    ca: string;
    /** The sign-ins it was asked about. */
    asked: string[];
    close(): void;
}

/** A stand-in for discord.com that knows the people the test names. Its certificate counts only for relays that get `ca`. */
export async function startDiscord(identify: (token: string) => { id: string; username: string; } | null, application = "12345678"): Promise<FakeDiscord> {
    const { key, cert } = certificate("discord.com");
    const asked: string[] = [];
    const server = createHttpsServer({ key, cert }, (req, res) => {
        const token = String(req.headers.authorization).slice("Bearer ".length);
        asked.push(token);
        const known = req.url === "/api/v10/oauth2/@me" && req.headers.host === "discord.com";
        const user = known ? identify(token) : null;
        res.writeHead(user ? 200 : known ? 401 : 404, { "content-type": "application/json" });
        res.end(JSON.stringify(user ? { application: { id: application }, scopes: ["identify"], user,
            expires: new Date(Date.now() + 86400000).toISOString() } : { message: "refused" }));
    });
    await new Promise<void>(resolve => server.listen(0, "127.0.0.1", resolve));
    const address = server.address();
    assert.ok(address && typeof address === "object");
    return { port: address.port, ca: cert, asked, close: () => { server.close(); server.closeAllConnections(); } };
}

/** What the app does for the relay: open a connection to Discord and pass bytes on until the relay says how the check went. */
export function carrySignIn(relay: string, token: string, discordPort: number): Promise<{ result: string | null; passedOn: Buffer; }> {
    return new Promise((resolve, reject) => {
        const discord = connect(discordPort, "127.0.0.1");
        const ws = new WebSocket(relay, { headers: { authorization: "Bearer " + token } });
        const passedOn: Buffer[] = [];
        let result: string | null = null;
        discord.on("error", () => { });
        discord.on("data", data => { if (ws.readyState === WebSocket.OPEN) ws.send(data); });
        ws.on("message", (data: Buffer, binary) => {
            if (!binary) { result = JSON.parse(data.toString()).result; return; }
            passedOn.push(data);
            discord.write(data);
        });
        ws.on("error", reject);
        ws.on("close", () => { discord.destroy(); resolve({ result, passedOn: Buffer.concat(passedOn) }); });
    });
}

interface Waiter {
    predicate: (msg: any) => boolean;
    resolve: (msg: any) => void;
    reject: (err: Error) => void;
    timer: NodeJS.Timeout;
    where: string;
}

export class Client {
    readonly ws: WebSocket;
    ready: any = null;
    closeInfo: { code: number; reason: string; } | null = null;
    private readonly queue: any[] = [];
    private readonly waiters: Waiter[] = [];
    private readonly all: any[] = [];

    private constructor(ws: WebSocket) {
        this.ws = ws;
        ws.on("message", raw => {
            const msg = JSON.parse(raw.toString());
            this.all.push(msg);
            const index = this.waiters.findIndex(w => w.predicate(msg));
            if (index >= 0) {
                const [waiter] = this.waiters.splice(index, 1);
                if (waiter) {
                    clearTimeout(waiter.timer);
                    waiter.resolve(msg);
                }
            } else {
                this.queue.push(msg);
            }
        });
        ws.on("close", (code, reason) => {
            this.closeInfo = { code, reason: reason.toString() };
            for (const waiter of this.waiters.splice(0)) {
                clearTimeout(waiter.timer);
                waiter.reject(new Error(`socket closed before matching message: ${code} ${reason.toString()}`));
            }
        });
    }

    static async open(url: string, options: ClientOptions = {}): Promise<Client> {
        const ws = new WebSocket(url, options);
        const client = new Client(ws);
        await new Promise<void>((resolve, reject) => {
            ws.once("open", () => resolve());
            ws.once("error", reject);
        });
        return client;
    }

    static async authed(url: string, auth: Record<string, unknown>, options: ClientOptions = {}): Promise<Client> {
        const client = await Client.open(url, options);
        client.send({ t: "auth", ...auth });
        client.ready = await client.waitFor("ready");
        return client;
    }

    send(message: Record<string, unknown>): void {
        this.ws.send(JSON.stringify(message));
    }

    waitFor<T = any>(predicate: string | ((msg: any) => boolean), timeoutMs = 1500): Promise<T> {
        const fn = typeof predicate === "string" ? (m: any) => m.t === predicate : predicate;
        const index = this.queue.findIndex(fn);
        if (index >= 0) {
            const [msg] = this.queue.splice(index, 1);
            return Promise.resolve(msg);
        }
        if (this.closeInfo) return Promise.reject(new Error(`socket already closed: ${this.closeInfo.code}`));
        const where = new Error().stack ?? "";
        return new Promise<T>((resolve, reject) => {
            const timer = setTimeout(() => {
                const i = this.waiters.findIndex(w => w.timer === timer);
                if (i >= 0) this.waiters.splice(i, 1);
                reject(new Error(`timed out waiting for websocket message; queued=${JSON.stringify(this.queue)}\n${where}`));
            }, timeoutMs);
            this.waiters.push({ predicate: fn, resolve, reject, timer, where });
        });
    }

    async expectNo(predicate: string | ((msg: any) => boolean), waitMs = 120): Promise<void> {
        const fn = typeof predicate === "string" ? (m: any) => m.t === predicate : predicate;
        await new Promise(resolve => setTimeout(resolve, waitMs));
        assert.equal(this.queue.some(fn), false, `unexpected message in queue: ${JSON.stringify(this.queue)}`);
    }

    received(predicate: string | ((msg: any) => boolean)): boolean {
        const fn = typeof predicate === "string" ? (m: any) => m.t === predicate : predicate;
        return this.all.some(fn);
    }

    async waitClosed(timeoutMs = 1500): Promise<{ code: number; reason: string; }> {
        if (this.closeInfo) return this.closeInfo;
        return new Promise((resolve, reject) => {
            const timer = setTimeout(() => reject(new Error("timed out waiting for close")), timeoutMs);
            this.ws.once("close", (code, reason) => {
                clearTimeout(timer);
                resolve({ code, reason: reason.toString() });
            });
        });
    }

    close(): void {
        if (this.ws.readyState === WebSocket.OPEN || this.ws.readyState === WebSocket.CONNECTING) this.ws.close();
    }

    terminate(): void {
        this.ws.terminate();
    }
}
