#!/usr/bin/env node
import { spawnSync } from "node:child_process";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { installPluginSource, resolveVencordDir } from "./lib.mjs";

function readArg(name) {
    const index = process.argv.indexOf(name);
    return index !== -1 ? process.argv[index + 1] : undefined;
}

function run(command, args, cwd) {
    const result = spawnSync(command, args, { cwd, stdio: "inherit" });
    if (result.error) throw result.error;
    if (result.status !== 0) process.exit(result.status ?? 1);
}

if (process.argv.includes("--help") || process.argv.includes("-h")) {
    console.log("Usage: node scripts/build-plugin.mjs [--vencord <Vencord checkout>] [--dev]");
    console.log("Copies LookHere into Vencord, installs Vencord dependencies if needed, and runs the Vencord build.");
    process.exit(0);
}

try {
    const vencordDir = resolveVencordDir(readArg("--vencord"));
    console.log(`Vencord checkout: ${vencordDir}`);
    const target = installPluginSource(vencordDir);
    if (process.argv.includes("--dev") && process.env.LOOKHERE_RELAY_URL) {
        const { origin, protocol } = new URL(process.env.LOOKHERE_RELAY_URL);
        if (!["https:", "http:"].includes(protocol)) throw Error("Invalid development relay");
        writeFileSync(join(target, "production.json"), JSON.stringify({ origin, route: "/ws" }));
    }

    if (!existsSync(join(vencordDir, "node_modules"))) {
        const pkg = JSON.parse(readFileSync(join(vencordDir, "package.json"), "utf8"));
        const version = /^pnpm@([0-9][0-9A-Za-z.+-]*)$/.exec(pkg.packageManager ?? "")?.[1];
        const pnpmSpec = version ? `pnpm@${version}` : "pnpm";
        console.log("Installing Vencord dependencies (this can take a minute)...");
        if (process.platform === "win32") {
            const commandLine = `npx -y ${pnpmSpec} install --frozen-lockfile`;
            run(process.env.ComSpec || "cmd.exe", ["/d", "/s", "/c", commandLine], vencordDir);
        } else {
            run("npx", ["-y", pnpmSpec, "install", "--frozen-lockfile"], vencordDir);
        }
    }

    const buildScript = join(vencordDir, "scripts", "build", "build.mjs");
    if (!existsSync(buildScript)) throw new Error(`Vencord build script was not found at ${buildScript}`);

    const dev = process.argv.includes("--dev");
    console.log(`Building Vencord${dev ? " (dev mode)" : ""}...`);
    const buildArgs = ["--require=./scripts/suppressExperimentalWarnings.js", "scripts/build/build.mjs"];
    if (dev) buildArgs.push("--dev");
    if (process.argv.includes("--package")) buildArgs.push("--disable-updater");
    run(process.execPath, buildArgs, vencordDir);

    const renderer = join(vencordDir, "dist", "renderer.js");
    if (!existsSync(renderer) || !readFileSync(renderer, "utf8").includes("LookHere")) {
        console.error("Build finished, but LookHere was not found in Vencord's dist/renderer.js.");
        process.exit(1);
    }
    console.log(`Build OK. LookHere is included in ${join(vencordDir, "dist")}`);
    console.log("To install this local Vencord build into Discord desktop, run `pnpm inject` in the Vencord checkout.");
} catch (error) {
    console.error(`Error: ${error.message}`);
    process.exit(1);
}
