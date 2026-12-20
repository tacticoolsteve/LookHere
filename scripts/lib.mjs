import { cpSync, existsSync, mkdirSync, readFileSync, rmSync } from "node:fs";
import { dirname, join, resolve } from "node:path";
import { fileURLToPath } from "node:url";

export const rootDir = resolve(dirname(fileURLToPath(import.meta.url)), "..");
export const pluginSourceDir = join(rootDir, "plugin");

export function resolveVencordDir(explicit) {
    const candidates = [];
    if (explicit) candidates.push(resolve(explicit));
    if (process.env.VENCORD_DIR) candidates.push(resolve(process.env.VENCORD_DIR));
    candidates.push(join(rootDir, ".vencord-ref"), resolve(rootDir, "..", "Vencord"), resolve(rootDir, "..", "vencord"));

    for (const candidate of candidates) {
        if (!existsSync(candidate)) continue;
        const pkgPath = join(candidate, "package.json");
        if (!existsSync(pkgPath)) continue;
        let pkg;
        try {
            pkg = JSON.parse(readFileSync(pkgPath, "utf8"));
        } catch {
            continue;
        }
        if (pkg.name !== "vencord" || !existsSync(join(candidate, "src"))) continue;
        return candidate;
    }

    throw new Error(
        "Could not find a Vencord source checkout. Pass --vencord <path> or set VENCORD_DIR to a Vencord repository."
    );
}

export function installPluginSource(vencordDir, { quiet = false } = {}) {
    const target = join(vencordDir, "src", "userplugins", "lookhere");
    mkdirSync(dirname(target), { recursive: true });
    rmSync(target, { recursive: true, force: true });
    cpSync(pluginSourceDir, target, {
        recursive: true,
        filter: source => !source.endsWith(".DS_Store") && !source.includes(`${join("tests", "")}`)
    });
    if (!quiet) console.log(`Copied LookHere plugin -> ${target}`);
    return target;
}
