export interface RectLike {
    left: number;
    top: number;
    width: number;
    height: number;
}

export interface VideoSize {
    width: number;
    height: number;
}

/**
 * Computes where the actual video picture is inside a <video> element.
 * Handles object-fit, aspect ratio changes, fullscreen, and letterboxing.
 */
export function fitVideoContent(element: RectLike, videoWidth: number, videoHeight: number, objectFit: string): RectLike {
    if (!(videoWidth > 0) || !(videoHeight > 0) || !(element.width > 0) || !(element.height > 0)) {
        return { ...element };
    }

    const fit = objectFit || "contain";
    if (fit === "fill") return { ...element };

    const scaleX = element.width / videoWidth;
    const scaleY = element.height / videoHeight;
    let width: number;
    let height: number;

    switch (fit) {
        case "cover":
            width = videoWidth * Math.max(scaleX, scaleY);
            height = videoHeight * Math.max(scaleX, scaleY);
            break;
        case "none":
            width = videoWidth;
            height = videoHeight;
            break;
        case "scale-down": {
            const scale = Math.min(1, scaleX, scaleY);
            width = videoWidth * scale;
            height = videoHeight * scale;
            break;
        }
        case "contain":
        default: {
            const scale = Math.min(scaleX, scaleY);
            width = videoWidth * scale;
            height = videoHeight * scale;
            break;
        }
    }

    return {
        left: element.left + (element.width - width) / 2,
        top: element.top + (element.height - height) / 2,
        width,
        height
    };
}

/** Converts a client-space point into normalized stream coordinates, or null when it is in a letterbox bar. */
export function normalizePoint(clientX: number, clientY: number, content: RectLike): { x: number; y: number; } | null {
    if (!(content.width > 0) || !(content.height > 0)) return null;
    const x = (clientX - content.left) / content.width;
    const y = (clientY - content.top) / content.height;
    if (x < 0 || x > 1 || y < 0 || y > 1) return null;
    return { x, y };
}

/** Converts normalized stream coordinates to pixels relative to the video element's top-left corner. */
export function pointerPixelPosition(x: number, y: number, element: RectLike, content: RectLike): { x: number; y: number; } {
    const nx = Math.max(0, Math.min(1, x));
    const ny = Math.max(0, Math.min(1, y));
    return {
        x: content.left - element.left + nx * content.width,
        y: content.top - element.top + ny * content.height
    };
}

export function contrastTextColor(hex: string): "#0b0d12" | "#ffffff" {
    const match = /^#?([0-9a-f]{6})$/i.exec(hex.trim());
    if (!match) return "#ffffff";
    const value = Number.parseInt(match[1], 16);
    const r = (value >> 16) & 0xff;
    const g = (value >> 8) & 0xff;
    const b = value & 0xff;
    const luminance = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255;
    return luminance > 0.62 ? "#0b0d12" : "#ffffff";
}
