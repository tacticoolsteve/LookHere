import assert from "node:assert/strict";
import { test } from "node:test";

import { MAX_SAMPLES, pushPointerSample, samplePointer, type PointerSample } from "../../plugin/interpolation";

test("pushPointerSample keeps a bounded ring of the newest samples", () => {
    const samples: PointerSample[] = [];
    for (let i = 0; i < 10; i++) pushPointerSample(samples, i / 10, i / 20, 1000 + i * 40);
    assert.equal(samples.length, MAX_SAMPLES);
    assert.equal(samples[0]!.x, 0.4);
    assert.equal(samples[samples.length - 1]!.x, 0.9);
});

test("pushPointerSample clears stale samples after a long pause", () => {
    const samples: PointerSample[] = [];
    pushPointerSample(samples, 0.1, 0.1, 1000);
    pushPointerSample(samples, 0.2, 0.2, 1400);
    assert.equal(samples.length, 2);
    pushPointerSample(samples, 0.9, 0.9, 2100);
    assert.equal(samples.length, 1);
    assert.equal(samples[0]!.x, 0.9);
});

test("samplePointer delays playback and linearly interpolates between bracketing samples", () => {
    assert.equal(samplePointer([], 5000, 90), null);

    const one: PointerSample[] = [{ x: 0.25, y: 0.75, at: 1000 }];
    assert.deepEqual(samplePointer(one, 5000, 90), { x: 0.25, y: 0.75 });

    const samples: PointerSample[] = [
        { x: 0, y: 0, at: 1000 },
        { x: 1, y: 0.5, at: 1100 },
        { x: 0.5, y: 1, at: 1200 }
    ];

    // target = now - 90
    assert.deepEqual(samplePointer(samples, 1050, 90), { x: 0, y: 0 });
    assert.deepEqual(samplePointer(samples, 1140, 90), { x: 0.5, y: 0.25 });
    // now = 1190 -> target = 1100, exactly the second sample
    assert.deepEqual(samplePointer(samples, 1190, 90), { x: 1, y: 0.5 });
    // now = 1240 -> target = 1150, halfway between the second and third samples
    assert.deepEqual(samplePointer(samples, 1240, 90), { x: 0.75, y: 0.75 });
    assert.deepEqual(samplePointer(samples, 2000, 90), { x: 0.5, y: 1 });
});

test("samplePointer returns the nearest sample for the default 50 ms delay", () => {
    const samples: PointerSample[] = [
        { x: 0.2, y: 0.2, at: 1000 },
        { x: 0.8, y: 0.6, at: 1040 }
    ];
    // now = 1020 -> target = 970, before the first sample
    assert.deepEqual(samplePointer(samples, 1020), { x: 0.2, y: 0.2 });
    // now = 1070 -> target = 1020, halfway between the samples
    assert.deepEqual(samplePointer(samples, 1070), { x: 0.5, y: 0.4 });
});
