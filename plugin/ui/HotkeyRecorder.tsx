import { Button } from "@components/Button";
import { Flex } from "@components/Flex";
import { Span } from "@components/Span";
import type { PluginSettingComponentProps } from "@utils/types";
import { useEffect, useRef, useState } from "@webpack/common";

import { canonicalHotkey, describeHotkey, isModifierCode } from "../hotkeys";

interface Props extends PluginSettingComponentProps {
    label: string;
    value: string;
}

/** Records a single key (including a lone modifier) or a modifier + key combination. */
export function HotkeyRecorder({ label, value, setValue }: Props) {
    const [recording, setRecording] = useState(false);
    const heldRef = useRef(new Set<string>());
    const capturedRef = useRef(false);

    useEffect(() => {
        if (!recording) return;

        const finish = () => {
            setRecording(false);
            heldRef.current.clear();
            capturedRef.current = false;
        };

        const onKeyDown = (event: KeyboardEvent) => {
            event.preventDefault();
            event.stopPropagation();
            if (event.repeat) return;

            if (event.code === "Escape" && heldRef.current.size === 0) {
                finish();
                return;
            }
            heldRef.current.add(event.code);
            if (!isModifierCode(event.code)) {
                const combo = canonicalHotkey(heldRef.current);
                if (combo) {
                    capturedRef.current = true;
                    setValue(combo);
                    finish();
                }
            }
        };

        const onKeyUp = (event: KeyboardEvent) => {
            event.preventDefault();
            event.stopPropagation();
            const wasHeld = heldRef.current.has(event.code);
            heldRef.current.delete(event.code);
            if (!wasHeld || capturedRef.current) return;

            // Releasing a modifier by itself records it as a lone modifier hotkey.
            if (isModifierCode(event.code) && heldRef.current.size === 0) {
                const combo = canonicalHotkey([event.code]);
                if (combo) {
                    capturedRef.current = true;
                    setValue(combo);
                }
                finish();
            }
        };

        const onBlur = () => finish();

        window.addEventListener("keydown", onKeyDown, true);
        window.addEventListener("keyup", onKeyUp, true);
        window.addEventListener("blur", onBlur);
        return () => {
            window.removeEventListener("keydown", onKeyDown, true);
            window.removeEventListener("keyup", onKeyUp, true);
            window.removeEventListener("blur", onBlur);
        };
    }, [recording, setValue]);

    const current = recording ? "Press a key or combo… (Esc cancels)" : (value ? describeHotkey(value) : "Not set");

    return (
        <div className="lh-hotkey-setting" data-lookhere-recorder>
            <Flex alignItems="center" gap="8px" flexWrap="wrap">
                <Span size="sm" weight="medium">{label}</Span>
                <code className="lh-hotkey-value" aria-live="polite">{current}</code>
                <div className="lh-hotkey-actions">
                    <Button
                        size="small"
                        variant={recording ? "primary" : "secondary"}
                        onClick={() => {
                            if (recording) setRecording(false);
                            else {
                                heldRef.current.clear();
                                capturedRef.current = false;
                                setRecording(true);
                            }
                        }}
                    >
                        {recording ? "Listening…" : "Record"}
                    </Button>
                    {!recording && value && (
                        <Button size="small" variant="secondary" onClick={() => setValue("")}>
                            Clear
                        </Button>
                    )}
                </div>
            </Flex>
        </div>
    );
}
