import { definePluginSettings } from "@api/Settings";
import { OptionType, type PluginSettingComponentProps } from "@utils/types";

import { requestRuntimeResync } from "./bus";
import { DEFAULT_RELAY_URL } from "./protocol";
import { HotkeyRecorder } from "./ui/HotkeyRecorder";
import { LookHereSettingsAbout } from "./ui/SettingsAbout";

function HoldHotkeySetting(props: PluginSettingComponentProps) {
    const { holdHotkey } = settings.use(["holdHotkey"]);
    return <HotkeyRecorder {...props} label="Hold to point" value={holdHotkey} />;
}

function AltHotkeySetting(props: PluginSettingComponentProps) {
    const { altHotkey } = settings.use(["altHotkey"]);
    return <HotkeyRecorder {...props} label="Alternate hold to point" value={altHotkey} />;
}

export const settings = definePluginSettings({
    relayUrl: {
        type: OptionType.STRING, default: DEFAULT_RELAY_URL, hidden: true,
        description: "Managed relay"
    },
    captureMode: {
        type: OptionType.STRING, default: "auto", hidden: true, description: "Launcher capture selection"
    },
    region: {
        type: OptionType.STRING, default: "", hidden: true, description: "Physical screen rectangle"
    },
    showNames: {
        type: OptionType.BOOLEAN, default: true, description: "Show viewer names on pointers."
    },
    dot: {
        type: OptionType.BOOLEAN, default: false, description: "Use dots instead of arrows."
    },
    scale: {
        type: OptionType.SLIDER, default: 1, markers: [0.75, 1, 1.25, 1.5, 2], stickToMarkers: true,
        description: "Pointer size multiplier."
    },
    holdHotkey: {
        type: OptionType.COMPONENT,
        description: "Hold this key (or key combination) while hovering a stream to point.",
        default: "ShiftLeft",
        component: props => <HoldHotkeySetting {...props} />
    },
    altHotkey: {
        type: OptionType.COMPONENT,
        description: "Optional second hold-to-point hotkey. Press Clear to disable it.",
        default: "Backquote",
        component: props => <AltHotkeySetting {...props} />
    },
    allowViewerPointers: {
        type: OptionType.BOOLEAN,
        description: "Join LookHere sessions as a viewer when you watch a stream that uses LookHere.",
        default: true,
        onChange: requestRuntimeResync
    },
    defaultAccess: {
        type: OptionType.SELECT,
        description: "Who can point when your stream starts. Change it live from the stream menu.",
        options: [
            { label: "Everyone watching", value: "open", default: true },
            { label: "Invite code only", value: "code" },
            { label: "Locked (view only)", value: "locked" }
        ] as const
    },
    defaultMaxPointers: {
        type: OptionType.SELECT,
        description: "Maximum number of viewers that can point at the same time.",
        options: [
            { label: "1 pointer", value: 1 },
            { label: "2 pointers", value: 2 },
            { label: "4 pointers", value: 4 },
            { label: "8 pointers", value: 8, default: true },
            { label: "16 pointers", value: 16 }
        ] as const
    },
    cursorTimeout: {
        type: OptionType.SELECT,
        description: "Hide a pointer when it stops moving for this long.",
        options: [
            { label: "1.5 seconds", value: 1500 },
            { label: "2.5 seconds", value: 2500, default: true },
            { label: "4 seconds", value: 4000 },
            { label: "6 seconds", value: 6000 },
            { label: "8 seconds", value: 8000 }
        ] as const
    },
    autoLaunchOverlay: {
        type: OptionType.BOOLEAN,
        description: "Windows only: show remote pointers over your shared screen or app with the desktop overlay.",
        default: true,
        onChange: requestRuntimeResync
    },
    overlayMonitor: {
        type: OptionType.SELECT,
        description: "Monitor used when the overlay cannot match a shared application window.",
        options: [
            { label: "Monitor 1 (primary)", value: 1, default: true },
            { label: "Monitor 2", value: 2 },
            { label: "Monitor 3", value: 3 },
            { label: "Monitor 4", value: 4 },
            { label: "Monitor 5", value: 5 },
            { label: "Monitor 6", value: 6 },
            { label: "Monitor 7", value: 7 },
            { label: "Monitor 8", value: 8 }
        ] as const,
        onChange: requestRuntimeResync
    },
    overlayPath: {
        type: OptionType.STRING,
        description: "Optional full path to LookHereOverlay.exe. Leave empty to use the installed location.",
        default: "",
        placeholder: "%LOCALAPPDATA%\\LookHere\\LookHereOverlay.exe"
    }
});

export const settingsAboutComponent = LookHereSettingsAbout;
