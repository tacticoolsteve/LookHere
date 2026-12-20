#!/usr/bin/env node
import { spawnSync } from "node:child_process";
import { copyFileSync, existsSync, mkdirSync, readFileSync, readdirSync, rmSync, statSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { rootDir } from "./lib.mjs";

const VERSION = JSON.parse(readFileSync(join(rootDir, "package.json"), "utf8")).version;
const vencordDir = join(rootDir, ".vencord-ref");
const vencordDist = join(vencordDir, "dist");
const overlayExe = join(rootDir, "overlay", "dist", "win-x64", "LookHereOverlay.exe");
const shareDir = join(rootDir, "scripts", "share");
const releaseDir = join(rootDir, "release");
const stagingDir = join(releaseDir, ".staging");
const cacheDir = join(releaseDir, ".cache");
const installerUrl = "https://github.com/Vencord/Installer/releases/latest/download/VencordInstallerCli.exe";

// Vencord's Discord desktop runtime files. Source maps and the desktop-client bundles are not needed.
const RUNTIME_FILES = ["patcher.js", "preload.js", "renderer.js", "renderer.css"];

function fail(message) {
    console.error(`Error: ${message}`);
    process.exit(1);
}

function copyText(source, destination) {
    const text = readFileSync(source, "utf8").replace(/\r?\n/g, "\r\n");
    mkdirSync(dirname(destination), { recursive: true });
    writeFileSync(destination, text, "utf8");
}

function copyTextDir(sourceDir, destinationDir, { skip = [] } = {}) {
    for (const entry of readdirSync(sourceDir, { withFileTypes: true })) {
        if (skip.includes(entry.name)) continue;
        const source = join(sourceDir, entry.name);
        const destination = join(destinationDir, entry.name);
        if (entry.isDirectory()) copyTextDir(source, destination);
        else copyText(source, destination);
    }
}

async function ensureInstaller() {
    const fromVencord = join(vencordDist, "Installer", "VencordInstallerCli.exe");
    if (existsSync(fromVencord) && statSync(fromVencord).size > 1_000_000) return fromVencord;

    const cached = join(cacheDir, "VencordInstallerCli.exe");
    if (existsSync(cached) && statSync(cached).size > 1_000_000) return cached;

    console.log("Downloading the official Vencord Installer CLI...");
    let response;
    try {
        response = await fetch(installerUrl);
    } catch (error) {
        fail(`Could not download VencordInstallerCli.exe: ${error.message}`);
    }
    if (!response.ok) fail(`Could not download VencordInstallerCli.exe (HTTP ${response.status}).`);
    const data = Buffer.from(await response.arrayBuffer());
    if (data.length < 1_000_000) fail("The downloaded Vencord Installer CLI is too small.");
    mkdirSync(cacheDir, { recursive: true });
    writeFileSync(cached, data);
    return cached;
}

function checkBuild() {
    const renderer = join(vencordDist, "renderer.js");
    const patcher = join(vencordDist, "patcher.js");
    if (!existsSync(renderer) || !readFileSync(renderer, "utf8").includes("LookHere")) {
        fail("LookHere is not in .vencord-ref/dist/renderer.js. Run `npm run build:plugin -- --vencord .vencord-ref` first.");
    }
    if (!existsSync(patcher) || !readFileSync(patcher, "utf8").includes("LookHereOverlay")) {
        fail("The overlay helper is not in .vencord-ref/dist/patcher.js. Run `npm run build:plugin -- --vencord .vencord-ref` first.");
    }
    if (!existsSync(overlayExe)) {
        fail("overlay/dist/win-x64/LookHereOverlay.exe was not found. Run `npm run build:overlay` first.");
    }
}

function stagePlugin(installerPath, stage, relayUrl) {
    const payload = join(stage, "payload");
    const dist = join(payload, "dist");
    mkdirSync(dist, { recursive: true });

    for (const name of RUNTIME_FILES) {
        const source = join(vencordDist, name);
        if (!existsSync(source)) fail(`Missing Vencord build file: ${source}`);
        copyFileSync(source, join(dist, name));
        const legal = `${name}.LEGAL.txt`;
        if (existsSync(join(vencordDist, legal))) copyFileSync(join(vencordDist, legal), join(dist, legal));
    }
    // Same as the official installer: stop Node from searching parent folders for a package.json.
    writeFileSync(join(dist, "package.json"), "{}", "utf8");

    mkdirSync(join(payload, "installer"), { recursive: true });
    copyFileSync(installerPath, join(payload, "installer", "VencordInstallerCli.exe"));

    const licenses = join(payload, "licenses");
    mkdirSync(licenses, { recursive: true });
    copyFileSync(join(rootDir, "LICENSE"), join(licenses, "LookHere-LICENSE.txt"));
    copyFileSync(join(vencordDir, "LICENSE"), join(licenses, "Vencord-LICENSE.txt"));
    copyFileSync(join(shareDir, "licenses", "Vencord-Installer-LICENSE.txt"), join(licenses, "Vencord-Installer-LICENSE.txt"));

    copyTextDir(shareDir, stage, { skip: ["overlay", "licenses"] });
    if (relayUrl) {
        // The installer uses this file to turn LookHere on and set the Relay URL for the friend.
        writeFileSync(join(stage, "relay-url.txt"), `${relayUrl}\r\n`, "utf8");
    }
}

function stageOverlay(stage) {
    mkdirSync(stage, { recursive: true });
    copyFileSync(overlayExe, join(stage, "LookHereOverlay.exe"));
    copyTextDir(join(shareDir, "overlay"), stage);
    // scripts/install-overlay.ps1 works in both the source checkout and this package.
    copyText(join(rootDir, "scripts", "install-overlay.ps1"), join(stage, "install-overlay.ps1"));
}

function zipFolder(source, destination) {
    const result = spawnSync(
        "powershell.exe",
        [
            "-NoProfile", "-ExecutionPolicy", "Bypass",
            "-File", join(rootDir, "scripts", "zip-folder.ps1"),
            "-Source", source,
            "-Destination", destination
        ],
        { stdio: "inherit" }
    );
    if (result.error) fail(result.error.message);
    if (result.status !== 0) fail(`Could not create ${destination}.`);
    if (!existsSync(destination)) fail(`Zip was not created: ${destination}`);
}

function sizeMb(path) {
    return `${(statSync(path).size / (1024 * 1024)).toFixed(1)} MB`;
}

function relayUrlFromArgs() {
    const args = process.argv.slice(2);
    let raw = process.env.LOOKHERE_RELAY_URL ?? "";
    for (let i = 0; i < args.length; i++) {
        if (args[i] === "--relay-url") raw = args[i + 1] ?? "";
        else if (args[i].startsWith("--relay-url=")) raw = args[i].slice("--relay-url=".length);
        else if (args[i] === "--help" || args[i] === "-h") {
            console.log("Usage: node scripts/build-share.mjs [--relay-url https://your-relay.example.com]");
            process.exit(0);
        }
    }
    raw = raw.trim();
    if (!raw) return null;
    let url;
    try {
        url = new URL(raw);
    } catch {
        fail("--relay-url must be a valid http:// or https:// URL.");
    }
    if (url.protocol !== "http:" && url.protocol !== "https:") fail("--relay-url must start with http:// or https://.");
    if (url.username || url.password) fail("--relay-url must not contain credentials.");
    return url.toString().replace(/\/+$/, "");
}

const relayUrl = relayUrlFromArgs();

checkBuild();
const installerPath = await ensureInstaller();

rmSync(stagingDir, { recursive: true, force: true });
mkdirSync(releaseDir, { recursive: true });
const pluginZip = join(releaseDir, `LookHere-${VERSION}-Plugin-win64.zip`);
const overlayZip = join(releaseDir, `LookHere-${VERSION}-Overlay-win64.zip`);
try {
    const pluginStage = join(stagingDir, `LookHere-${VERSION}`);
    const overlayStage = join(stagingDir, `LookHere-${VERSION}-Overlay`);
    stagePlugin(installerPath, pluginStage, relayUrl);
    stageOverlay(overlayStage);
    zipFolder(pluginStage, pluginZip);
    zipFolder(overlayStage, overlayZip);
} finally {
    rmSync(stagingDir, { recursive: true, force: true });
}

console.log("");
if (relayUrl) console.log(`Relay URL in the package: ${relayUrl} (the installer turns LookHere on and sets it).`);
else console.log("No --relay-url given: the friend must turn on LookHere and set the Relay URL by hand.");
console.log(`Plugin package: ${pluginZip} (${sizeMb(pluginZip)})`);
console.log(`Overlay package: ${overlayZip} (${sizeMb(overlayZip)})`);
console.log("Send the plugin zip to your friend. The overlay zip is optional.");
