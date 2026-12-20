import { INTERPOLATION_DELAY_MS } from "./protocol";

export interface PointerSample {
    x: number;
    y: number;
    at: number;
}

export const MAX_SAMPLES = 6;

export function pushPointerSample(samples: PointerSample[], x: number, y: number, at: number): void {
    const last = samples[samples.length - 1];
    // A long pause means old samples are useless for interpolation.
    if (last && at - last.at > 600) samples.length = 0;
    samples.push({ x, y, at });
    if (samples.length > MAX_SAMPLES) samples.splice(0, samples.length - MAX_SAMPLES);
}

/**
 * Samples the two positions that bracket (now - interpolationDelay).
 * The delay hides network jitter and gives the renderer two real samples to move between.
 */
export function samplePointer(samples: readonly PointerSample[], now: number, delayMs = INTERPOLATION_DELAY_MS): { x: number; y: number; } | null {
    const count = samples.length;
    if (count === 0) return null;
    const target = now - delayMs;
    const first = samples[0]!;
    const last = samples[count - 1]!;
    if (count === 1 || target <= first.at) return { x: first.x, y: first.y };
    if (target >= last.at) return { x: last.x, y: last.y };

    for (let i = 1; i < count; i++) {
        const a = samples[i - 1]!;
        const b = samples[i]!;
        if (target > b.at) continue;
        const span = b.at - a.at;
        const t = span <= 0 ? 1 : Math.max(0, Math.min(1, (target - a.at) / span));
        return {
            x: a.x + (b.x - a.x) * t,
            y: a.y + (b.y - a.y) * t
        };
    }
    return { x: last.x, y: last.y };
}
