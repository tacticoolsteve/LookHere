import type { IconProps } from "@utils/types";

/** LookHere logo: a pointer arrow and click ring on a Discord blurple tile. */
export function LookHereIcon({ height = 20, width = 20, className }: IconProps) {
    return (
        <svg
            width={width}
            height={height}
            className={className}
            viewBox="0 0 24 24"
            fill="none"
            aria-hidden="true"
            role="img"
        >
            <defs>
                <linearGradient id="lh-logo-tile" x1="2" y1="1" x2="22" y2="23" gradientUnits="userSpaceOnUse">
                    <stop stopColor="#7C8CFF" />
                    <stop offset="0.55" stopColor="#5865F2" />
                    <stop offset="1" stopColor="#3C45B5" />
                </linearGradient>
            </defs>
            <rect x="1.5" y="1.5" width="21" height="21" rx="6.5" fill="url(#lh-logo-tile)" />
            <circle cx="16.7" cy="7.4" r="3.2" stroke="#EB459E" strokeWidth="1.7" strokeLinecap="round" strokeDasharray="13.5 7" />
            <path
                d="M6.6 5.7 L16.4 12.6 L11.7 13.6 L14 18.1 L12.1 19 L9.8 14.5 L6.6 17.4 Z"
                fill="#ffffff"
                stroke="#ffffff"
                strokeWidth="0.6"
                strokeLinejoin="round"
            />
        </svg>
    );
}
