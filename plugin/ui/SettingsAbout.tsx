import { Card } from "@components/Card";
import { Flex } from "@components/Flex";
import { Heading } from "@components/Heading";
import { Paragraph } from "@components/Paragraph";
import { Span } from "@components/Span";
import { LOOKHERE_VERSION } from "../protocol";
import { LookHereIcon } from "./Icons";

/** Custom panel shown at the top of LookHere's Vencord settings. */
export function LookHereSettingsAbout() {
    return (
        <Card className="lh-about">
            <Flex alignItems="center" gap="12px">
                <div className="lh-about-logo">
                    <LookHereIcon width={40} height={40} />
                </div>
                <div>
                    <Heading tag="h3" className="lh-about-title">LookHere</Heading>
                    <Paragraph className="lh-about-tagline">Stop explaining. Start pointing.</Paragraph>
                </div>
                <Span size="xs" className="lh-about-version">v{LOOKHERE_VERSION}</Span>
            </Flex>
            <Paragraph className="lh-about-text">
                Viewers hold their hotkey over a live stream to show a colored pointer and click pings.
                Pointers are visual only. LookHere never moves or clicks the streamer's mouse.
            </Paragraph>
            <Paragraph className="lh-about-text lh-about-muted">
                Desktop overlay, invite codes and pointer controls are in the LookHere section of the active
                stream's context menu. Light and dark themes follow Discord.
            </Paragraph>
        </Card>
    );
}
