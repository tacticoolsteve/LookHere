import assert from "node:assert/strict";
import { test } from "node:test";

import { contrastTextColor, fitVideoContent, normalizePoint, pointerPixelPosition } from "../../plugin/geometry";

const close = (actual: number, expected: number, epsilon = 1e-6) =>
    assert.ok(Math.abs(actual - expected) <= epsilon, `expected ${actual} to be close to ${expected}`);

test("fitVideoContent keeps 16:9 video inside a square element with top and bottom letterboxing", () => {
    const rect = fitVideoContent({ left: 10, top: 20, width: 800, height: 800 }, 1920, 1080, "contain");
    close(rect.width, 800);
    close(rect.height, 450);
    close(rect.left, 10);
    close(rect.top, 195);
});

test("fitVideoContent pillarboxes a wide element and handles non-16:9 source ratios", () => {
    const wide = fitVideoContent({ left: 0, top: 0, width: 1000, height: 400 }, 1920, 1080, "contain");
    close(wide.width, 1920 * (400 / 1080));
    close(wide.height, 400);
    close(wide.left, (1000 - wide.width) / 2);
    close(wide.top, 0);

    const tall = fitVideoContent({ left: 0, top: 0, width: 600, height: 600 }, 1080, 1920, "contain");
    close(tall.width, 600 * (1080 / 1920));
    close(tall.height, 600);
    close(tall.left, (600 - tall.width) / 2);
    close(tall.top, 0);
});

test("fitVideoContent supports cover, fill, none and scale-down", () => {
    const element = { left: 0, top: 0, width: 800, height: 800 };

    const cover = fitVideoContent(element, 1920, 1080, "cover");
    close(cover.width, 1920 * (800 / 1080));
    close(cover.height, 800);
    close(cover.left, (800 - cover.width) / 2);
    close(cover.top, 0);

    assert.deepEqual(fitVideoContent(element, 1920, 1080, "fill"), element);

    const none = fitVideoContent(element, 640, 360, "none");
    assert.deepEqual(none, { left: 80, top: 220, width: 640, height: 360 });

    const scaleDownSmall = fitVideoContent(element, 400, 200, "scale-down");
    assert.deepEqual(scaleDownSmall, { left: 200, top: 300, width: 400, height: 200 });

    const scaleDownLarge = fitVideoContent(element, 1600, 800, "scale-down");
    close(scaleDownLarge.width, 1600 * 0.5);
    close(scaleDownLarge.height, 400);
    close(scaleDownLarge.top, 200);
});

test("fitVideoContent falls back to the element when video dimensions are not known yet", () => {
    const element = { left: 5, top: 6, width: 700, height: 400 };
    assert.deepEqual(fitVideoContent(element, 0, 0, "contain"), element);
    assert.deepEqual(fitVideoContent({ left: 0, top: 0, width: 0, height: 0 }, 1920, 1080, "contain"), {
        left: 0, top: 0, width: 0, height: 0
    });
});

test("normalizePoint accepts content and edge positions but rejects letterbox bars", () => {
    const content = { left: 100, top: 200, width: 800, height: 450 };
    assert.deepEqual(normalizePoint(500, 425, content), { x: 0.5, y: 0.5 });
    assert.deepEqual(normalizePoint(100, 200, content), { x: 0, y: 0 });
    assert.deepEqual(normalizePoint(900, 650, content), { x: 1, y: 1 });
    assert.equal(normalizePoint(500, 150, content), null);
    assert.equal(normalizePoint(99.9, 300, content), null);
    assert.equal(normalizePoint(500, 300, { left: 0, top: 0, width: 0, height: 100 }), null);
});

test("pointerPixelPosition maps normalized coordinates into the video element and clamps input", () => {
    const element = { left: 100, top: 50, width: 800, height: 800 };
    const content = { left: 100, top: 225, width: 800, height: 450 };
    assert.deepEqual(pointerPixelPosition(0.5, 0.5, element, content), { x: 400, y: 400 });
    assert.deepEqual(pointerPixelPosition(0, 0, element, content), { x: 0, y: 175 });
    assert.deepEqual(pointerPixelPosition(2, -1, element, content), { x: 800, y: 175 });
});

test("contrastTextColor picks readable text for bright and dark pointer colors", () => {
    assert.equal(contrastTextColor("#FEE75C"), "#0b0d12");
    assert.equal(contrastTextColor("#57F287"), "#0b0d12");
    assert.equal(contrastTextColor("#5865F2"), "#ffffff");
    assert.equal(contrastTextColor("#ED4245"), "#ffffff");
    assert.equal(contrastTextColor("not-a-color"), "#ffffff");
});
