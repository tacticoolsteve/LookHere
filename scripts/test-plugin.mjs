#!/usr/bin/env node
import { spawnSync } from "node:child_process";
import { existsSync, mkdtempSync, readdirSync, readFileSync, rmSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { pathToFileURL } from "node:url";

import { rootDir } from "./lib.mjs";

async function loadEsbuild() {
    try {
        return await import("esbuild");
    } catch {
        const fallback = join(rootDir, ".vencord-ref", "node_modules", "esbuild", "lib", "main.js");
        if (existsSync(fallback)) return import(pathToFileURL(fallback).href);
        throw new Error("esbuild is required. Run `npm install` in the LookHere folder first.");
    }
}

const webpackStubPlugin = {
    name: "lookhere-test-stubs",
    setup(build) {
        build.onResolve({ filter: /^@webpack\/common$/ }, () => ({ path: "webpack-common", namespace: "lookhere-stub" }));
        build.onResolve({ filter: /^react\/jsx-runtime$/ }, () => ({ path: "react-jsx-runtime", namespace: "lookhere-stub" }));
        build.onLoad({ filter: /.*/, namespace: "lookhere-stub" }, args => {
            if (args.path === "react-jsx-runtime") {
                return {
                    contents: [
                        "const Fragment = Symbol.for('react.fragment');",
                        "const jsx = (type, props, key) => ({ $$typeof: Symbol.for('react.element'), type, props: props ?? {}, key: key ?? null });",
                        "export { Fragment, jsx, jsx as jsxs };"
                    ].join("\n"),
                    loader: "js"
                };
            }
            return {
                contents: [
                    "export const ApplicationStreamingStore = {};",
                    "export const ChannelRTCStore = {};",
                    "export const SelectedChannelStore = {};",
                    "export const UserStore = {};",
                    "function menuComponent(name) { const Component = props => ({ $$menuType: name, props }); Object.defineProperty(Component, 'name', { value: name }); return Component; }",
                    "export const Menu = { MenuItem: menuComponent('MenuItem'), MenuGroup: menuComponent('MenuGroup'), MenuCheckboxItem: menuComponent('MenuCheckboxItem'), MenuRadioItem: menuComponent('MenuRadioItem'), MenuSeparator: menuComponent('MenuSeparator') };"
                ].join("\n"),
                loader: "js"
            };
        });
    }
};

function testStreamMenuPatch() {
    const indexPath = join(rootDir, "plugin", "index.tsx");
    const fixturePath = join(rootDir, "tests", "fixtures", "stream-context-menu.js");
    const index = readFileSync(indexPath, "utf8");
    const fixture = readFileSync(fixturePath, "utf8");

    const findLiteral = /find:\s*('(?:[^'\\]|\\.)*')/.exec(index)?.[1];
    if (!findLiteral) throw new Error("Could not find the patch `find` string in plugin/index.tsx");
    const findValue = new Function(`"use strict"; return (${findLiteral});`)();
    if (!fixture.includes(findValue)) throw new Error(`Fixture does not contain the find string ${findValue}`);

    const regexLiterals = [...index.matchAll(/^\s*match:\s*(\/.*\/),\s*$/gm)].map(match => match[1]);
    if (regexLiterals.length !== 2) throw new Error(`Expected 2 patch replacement regexes, found ${regexLiterals.length}`);

    const canonicalizeRegex = literal => {
        const regex = new Function(`"use strict"; return (${literal});`)();
        // Mirrors Vencord's canonicalizeMatch: \i becomes an identifier pattern.
        const source = regex.source.replaceAll(/(\\*)\\i/g, (match, escapes) =>
            escapes.length % 2 === 0 ? `${escapes}(?:[A-Za-z_$][\\w$]*)` : match.slice(1));
        return new RegExp(source, regex.flags);
    };

    const pluginPath = 'Vencord.Plugins.plugins["LookHere"]';
    const injection = `$1${pluginPath}.renderStreamMenu(arguments[0]),`;
    let patched = fixture;
    for (const literal of regexLiterals) {
        const regex = canonicalizeRegex(literal);
        const next = patched.replace(regex, injection);
        if (next === patched) throw new Error(`Patch regex had no effect on the fixture: ${literal}`);
        patched = next;
    }

    const injections = patched.split(".renderStreamMenu(arguments[0])").length - 1;
    if (injections !== 2) throw new Error(`Expected 2 injected LookHere menus, found ${injections}`);
    if (!patched.includes(`children:[${pluginPath}.renderStreamMenu(arguments[0]),ef`)) {
        throw new Error("LookHere menu was not injected into the first (non-minimal) stream menu branch");
    }
    if (!patched.includes(`children:[${pluginPath}.renderStreamMenu(arguments[0]),ec`)) {
        throw new Error("LookHere menu was not injected into the second (minimal) stream menu branch");
    }

    // Discord's Menu API throws on any child that is not a Discord Menu item/group. The injected
    // entry point must stay a plain function that returns Menu.* elements, never a wrapper component.
    const menuGlue = readFileSync(join(rootDir, "plugin", "ui", "LookHereMenu.tsx"), "utf8");
    if (/ErrorBoundary/.test(index) || /ErrorBoundary/.test(menuGlue)) {
        throw new Error("The stream menu must not be wrapped in ErrorBoundary (Discord's Menu API rejects wrapper components).");
    }
    if (!/renderStreamMenu:\s*renderLookHereStreamMenu\b/.test(index)) {
        throw new Error("plugin/index.tsx must expose the plain renderLookHereStreamMenu function as renderStreamMenu");
    }
    if (!/export function renderLookHereStreamMenu\b/.test(menuGlue)) {
        throw new Error("plugin/ui/LookHereMenu.tsx must export renderLookHereStreamMenu as a plain function");
    }
    console.log("PASS stream menu patch: both self-stream menu branches receive the plain LookHere menu renderer.");
}

async function main() {
    const esbuild = await loadEsbuild();
    const testDir = join(rootDir, "tests", "plugin");
    const files = readdirSync(testDir).filter(name => name.endsWith(".test.ts")).sort();
    if (files.length === 0) throw new Error("No plugin test files found.");

    const tempDir = mkdtempSync(join(tmpdir(), "lookhere-plugin-tests-"));
    try {
        const outputs = [];
        for (const file of files) {
            const outfile = join(tempDir, file.replace(/\.ts$/, ".mjs"));
            await esbuild.build({
                entryPoints: [join(testDir, file)],
                outfile,
                bundle: true,
                platform: "node",
                format: "esm",
                jsx: "automatic",
                target: "node20",
                plugins: [webpackStubPlugin],
                logLevel: "warning"
            });
            outputs.push(outfile);
        }

        const result = spawnSync(process.execPath, ["--test", ...outputs], { stdio: "inherit" });
        if (result.status !== 0) process.exitCode = result.status ?? 1;
    } finally {
        rmSync(tempDir, { recursive: true, force: true });
    }

    testStreamMenuPatch();
}

main().catch(error => {
    console.error(`FAIL: ${error.message}`);
    process.exit(1);
});
