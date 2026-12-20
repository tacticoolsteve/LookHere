#!/usr/bin/env node
import { installPluginSource, resolveVencordDir } from "./lib.mjs";

function readArg(name) {
    const index = process.argv.indexOf(name);
    return index !== -1 ? process.argv[index + 1] : undefined;
}

if (process.argv.includes("--help") || process.argv.includes("-h")) {
    console.log("Usage: node scripts/install-plugin.mjs [--vencord <Vencord checkout>]");
    console.log("Copies plugin/ to <Vencord>/src/userplugins/lookhere. Also reads VENCORD_DIR.");
    process.exit(0);
}

try {
    const vencordDir = resolveVencordDir(readArg("--vencord"));
    console.log(`Vencord checkout: ${vencordDir}`);
    installPluginSource(vencordDir);
    console.log("Next: build Vencord from that checkout with its normal build command (pnpm build).");
} catch (error) {
    console.error(`Error: ${error.message}`);
    process.exit(1);
}
