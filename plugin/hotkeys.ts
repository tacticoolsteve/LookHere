export const MODIFIER_CODES = [
    "ControlLeft",
    "ControlRight",
    "AltLeft",
    "AltRight",
    "ShiftLeft",
    "ShiftRight",
    "MetaLeft",
    "MetaRight"
] as const;

const MODIFIER_ORDER = new Map<string, number>(MODIFIER_CODES.map((code, index) => [code, index]));
const MODIFIER_SET = new Set<string>(MODIFIER_CODES);

export function isModifierCode(code: string): boolean {
    return MODIFIER_SET.has(code);
}

/** Canonicalizes a set of pressed codes into "Modifier+Key" order. Returns null for unsupported sets. */
export function canonicalHotkey(codes: Iterable<string>): string | null {
    const unique = [...new Set(codes)].filter(code => typeof code === "string" && code.length > 0 && code.length <= 32);
    if (unique.length === 0 || unique.length > 4) return null;

    const modifiers: string[] = [];
    const regular: string[] = [];
    for (const code of unique) {
        if (MODIFIER_SET.has(code)) modifiers.push(code);
        else regular.push(code);
    }
    if (regular.length > 1) return null;
    modifiers.sort((a, b) => (MODIFIER_ORDER.get(a) ?? 99) - (MODIFIER_ORDER.get(b) ?? 99));
    return [...modifiers, ...regular].join("+");
}

export function parseHotkey(binding: string): string[] {
    return binding.split("+").map(part => part.trim()).filter(Boolean);
}

export function isValidHotkey(binding: string): boolean {
    const parts = parseHotkey(binding);
    return parts.length > 0 && canonicalHotkey(parts) !== null;
}

/** Exact match: every key in the binding must be down and no other key may be down. */
export function matchesHotkey(binding: string, pressed: ReadonlySet<string>): boolean {
    const parts = parseHotkey(binding);
    if (parts.length === 0 || pressed.size !== parts.length) return false;
    for (const part of parts) {
        if (!pressed.has(part)) return false;
    }
    return true;
}

export function matchesAnyHotkey(bindings: readonly string[], pressed: ReadonlySet<string>): boolean {
    for (const binding of bindings) {
        if (binding && matchesHotkey(binding, pressed)) return true;
    }
    return false;
}

const KEY_LABELS: Record<string, string> = {
    ShiftLeft: "Left Shift",
    ShiftRight: "Right Shift",
    ControlLeft: "Left Ctrl",
    ControlRight: "Right Ctrl",
    AltLeft: "Left Alt",
    AltRight: "Right Alt",
    MetaLeft: "Left Meta",
    MetaRight: "Right Meta",
    Backquote: "`",
    Space: "Space",
    Tab: "Tab",
    Enter: "Enter",
    Backspace: "Backspace",
    CapsLock: "Caps Lock"
};

export function describeHotkey(binding: string): string {
    const parts = parseHotkey(binding);
    if (parts.length === 0) return "Not set";
    return parts.map(code => {
        if (KEY_LABELS[code]) return KEY_LABELS[code];
        if (/^Key[A-Z]$/.test(code)) return code.slice(3);
        if (/^Digit[0-9]$/.test(code)) return code.slice(5);
        if (/^Numpad/.test(code)) return code.replace("Numpad", "Num ");
        if (/^F\d{1,2}$/.test(code)) return code;
        return code.replace(/([a-z])([A-Z])/g, "$1 $2");
    }).join(" + ");
}

export function isEditableTarget(target: EventTarget | null): boolean {
    if (!(target instanceof Element)) return false;
    return !!target.closest("input, textarea, select, [contenteditable=''], [contenteditable='true'], [role='textbox']");
}
