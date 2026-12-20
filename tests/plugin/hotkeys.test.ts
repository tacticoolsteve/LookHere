import assert from "node:assert/strict";
import { test } from "node:test";

import {
    canonicalHotkey,
    describeHotkey,
    isModifierCode,
    isValidHotkey,
    matchesAnyHotkey,
    parseHotkey
} from "../../plugin/hotkeys";

test("canonicalHotkey orders modifiers, removes duplicates and rejects multiple regular keys", () => {
    assert.equal(canonicalHotkey(["KeyA", "ShiftLeft", "ControlLeft"]), "ControlLeft+ShiftLeft+KeyA");
    assert.equal(canonicalHotkey(["AltLeft", "ShiftLeft", "KeyQ", "ShiftLeft"]), "AltLeft+ShiftLeft+KeyQ");
    assert.equal(canonicalHotkey(["ShiftLeft"]), "ShiftLeft");
    assert.equal(canonicalHotkey(["KeyA", "KeyB"]), null);
    assert.equal(canonicalHotkey([]), null);
    assert.equal(canonicalHotkey(["ControlLeft", "AltLeft", "ShiftLeft", "MetaLeft", "KeyA"]), null);
});

test("isValidHotkey and parseHotkey accept modifiers and one regular key", () => {
    assert.deepEqual(parseHotkey("ControlLeft + KeyC"), ["ControlLeft", "KeyC"]);
    assert.equal(isValidHotkey("ControlLeft+KeyC"), true);
    assert.equal(isValidHotkey("ShiftLeft"), true);
    assert.equal(isValidHotkey("KeyA+KeyB"), false);
    assert.equal(isValidHotkey(""), false);
});

test("matchesAnyHotkey uses exact key-set matching", () => {
    assert.equal(matchesAnyHotkey(["ShiftLeft"], new Set(["ShiftLeft"])), true);
    assert.equal(matchesAnyHotkey(["ShiftLeft"], new Set(["ShiftLeft", "KeyA"])), false);
    assert.equal(matchesAnyHotkey(["ControlLeft+KeyC"], new Set(["KeyC", "ControlLeft"])), true);
    assert.equal(matchesAnyHotkey(["ControlLeft+KeyC"], new Set(["KeyC", "ShiftLeft"])), false);
    assert.equal(matchesAnyHotkey(["", "Backquote"], new Set(["Backquote"])), true);
    assert.equal(matchesAnyHotkey(["", ""], new Set(["ShiftLeft"])), false);

    const pressed = new Set(["ShiftLeft", "KeyA"]);
    assert.equal(matchesAnyHotkey(["ShiftLeft"], pressed), false);
    assert.equal(matchesAnyHotkey(["ShiftLeft+KeyA", "Backquote"], pressed), true);
});

test("helper lookups describe keys for the settings UI", () => {
    assert.equal(isModifierCode("ShiftLeft"), true);
    assert.equal(isModifierCode("KeyA"), false);
    assert.equal(describeHotkey("ShiftLeft"), "Left Shift");
    assert.equal(describeHotkey("ControlLeft+KeyC"), "Left Ctrl + C");
    assert.equal(describeHotkey("Backquote"), "`");
    assert.equal(describeHotkey("ShiftLeft+Digit5"), "Left Shift + 5");
    assert.equal(describeHotkey("KeyM"), "M");
    assert.equal(describeHotkey(""), "Not set");
});
