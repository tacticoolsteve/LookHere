# LookHere

**Stop explaining. Start pointing.**

LookHere is a lightweight Windows companion for Discord screen sharing. Watch a friend's stream, hold your pointing hotkey and show them exactly where to look.

<p align="center">
  <img src="assets/logo.svg" width="100" alt="LookHere logo">
</p>

## Download

[**Download LookHere for Windows x64**](https://github.com/tacticoolsteve/LookHere/releases/latest/download/LookHere-Setup.exe) | [Portable ZIP](https://github.com/tacticoolsteve/LookHere/releases/latest/download/LookHere-Portable.zip) | [Latest release](https://github.com/tacticoolsteve/LookHere/releases/latest)

Existing users can update directly from **Updates** in LookHere. Windows builds are unsigned.

## Features

- Point, ping and draw temporary cursor trails on Discord streams without controlling a friend's mouse.
- Automatic watching: enlarge any LookHere stream in your voice channel and point, without clicking Watch.
- Share and watch simultaneously, with independent session statuses.
- Automatic stream matching in supported Discord voice channels.
- Lobby codes for DMs, group calls and servers without the LookHere bot.
- Discord profile pictures and a connected viewer list.
- Responsive Streams layout, collapsible area settings and a built-in overlay.
- Four themes (Dark, Midnight, Rose, Light) and six accent colors (Violet, Pink, Blue, Teal, Amber, Coral).

## Invite the Discord Bot

[**Add LookHere to your Discord server**](https://discord.com/oauth2/authorize?client_id=1584265836531679425&scope=bot&permissions=1024&integration_type=0)

A server manager can invite the bot. It requests View Channels permission so LookHere can match streams in voice channels.

## Get Started

1. Install LookHere on both computers and open **Streams**.
2. Sign in with Discord, join the same supported voice channel and enable **Automatically Find Streams In Voice Channel**.
3. Start sharing in Discord, then set your **Share Area** to match the monitor, window or region being streamed.
4. In **Whole Monitor**, select the monitor showing Discord. LookHere watches everyone who streams in your voice channel by itself. Enlarge a video in Discord to choose whom you point at. Use **Remove** to take a friend off, or **Stop All** for everyone. They stay off in that voice channel until you click **Watch** or **Watch Again**.
5. Hold **Left Shift** to point and **middle-click** to ping. Hold the **middle mouse button** while pointing to draw. Trails use your cursor color and fade after about three seconds. Release Shift to hide your pointer.

Choose Rainbow under Settings > Cursor Color for a soft five-second color cycle. Pings keep their starting color and drawings leave multicolor trails. Older versions see lavender.

Record a keyboard key or mouse button for Hold To Point, Ping and Draw in Settings. Use separate bindings or share one button for Ping and Draw. Turn on Ping And Draw Without Holding Point to use either action on its own. Press Esc to cancel recording. Select **Save Changes** to apply your bindings.

In **Settings**, you can change the pointing hotkey, pointer size, name visibility and **Enable Drawing**. If a session stalls, use **Reconnect** in Streams.

### DM Or Group Call

The host chooses **Share With Lobby Code** and sends their lobby code to the viewer. The viewer enters it under **DM Or Group Call** and selects **Watch With Code**. Discord sign-in is optional for lobby codes.

Hosts can clear incoming pointers and require a separate invite code for permission to point.

### Align Pointers

| Share Area | When to use it |
| --- | --- |
| Whole Monitor | Sharing an entire display in Discord. |
| Window | Sharing a specific window. |
| Custom Region | Sharing a cropped area. Select the exact rectangle being streamed. |

For watching, select the monitor displaying Discord. **Discord Focus** can follow the enlarged video automatically using English Discord accessibility labels. If the layout cannot be detected or pointers are offset, select **Custom Region** around the video itself.

## Privacy and Compatibility

LookHere uses Discord OAuth2 and the official bot APIs for automatic voice-channel matching. The desktop app reads the video layout locally through Windows UI Automation. Discord continues to handle the call and video stream. LookHere relays pointer coordinates and session metadata. The relay asks Discord who you are. If Discord does not answer the relay, LookHere connects it to Discord through your PC for that one question.

The desktop overlay is click-through and requires LookHere to stay running. Exclusive fullscreen games, protected content and some capture tools can affect overlay visibility. Use lobby codes for private calls, which the bot cannot inspect.

If upgrading from a managed Vencord integration, quit Discord and select **Disconnect Old Integration** on Streams before reopening Discord.

## Build From Source

Use Windows x64, Git, Node.js 24+, the .NET 10 SDK and Inno Setup 6.

```powershell
git clone --branch v0.6.10 https://github.com/tacticoolsteve/LookHere.git
Set-Location LookHere
npm ci
npm --prefix server ci
npm test
./scripts/package.ps1 -TestSetup
npm run test:windows
npm run test:standalone
```

Build artifacts and checksums are written to `release/assets`.

The official relay is hosted at [lookhere-relay.onrender.com](https://lookhere-relay.onrender.com/health). To self-host automatic matching, configure `DISCORD_CLIENT_ID` and `DISCORD_BOT_TOKEN` on the relay, register `http://127.0.0.1:47800/callback` as the Discord application redirect URI, and invite the bot to the server with access to its voice channels.

[Changelog](https://github.com/tacticoolsteve/LookHere/blob/v0.6.10/CHANGELOG.md) · [License](LICENSE)
