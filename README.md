# LookHere 0.4

Point at a friend's Discord stream without controlling their mouse. Both people use LookHere alongside Discord on Windows x64.

[Download the installer](https://github.com/tacticoolsteve/LookHere/releases/latest/download/LookHere-Setup.exe) or extract the [portable ZIP](https://github.com/tacticoolsteve/LookHere/releases/latest/download/LookHere-Portable.zip). Windows builds are unsigned.

## Get started

Open **Streams** and sign in on both PCs. Join the same Discord voice channel with the LookHere bot present. For DMs or private calls use a lobby code.

**Updates** installs the app and overlay together. On 0.3.x update **Launcher** only. The extra overlay and instructions-only Plugin.zip support older updaters. If you used the managed Vencord integration, quit Discord and choose **Disconnect Old Integration** on Streams before reopening Discord.

Change the pointer key, size and names in **Settings**. Use **Reconnect** on Streams if a session stalls.

### Follow the large Discord video

1. New installs default to **Whole monitor**. Select the monitor showing Discord and choose **Watch** for the intended signed-in streamer. For automatic switching, select **Discord focus** instead. Existing watch area choices are preserved.
2. Both people sign in and enable automatic lobbies. The streamer selects the monitor or window being shared.
3. Click a stream in Discord so it becomes larger than the thumbnails. Wait for LookHere to connect, then hold **Left Shift** over the picture. Middle-click to ping. Releasing Shift hides the ring. In Whole monitor mode, use Watch or Next stream to switch. Discord focus follows the large stream automatically.
4. For a manual code, enlarge the host's video first. The code fixes the recipient. The first detected large stream is used for placement. To switch hosts, stop watching and enter their code.

The launcher reads the English call tile accessibility labels and screen rectangles locally using Windows UI Automation. No screenshots are taken. Automatic mode uses the signed-in streamer's Discord username from the relay. It skips ambiguous grids, cameras and unverified names. If a tile cannot be read, use **Custom region** with **Watch**. Keep Discord at normal video zoom.

- **Discord sign-in** — On the **Streams** tab, choose **Sign in**. Your browser opens Discord's consent page and returns to `http://127.0.0.1:47800/callback` on your PC. LookHere stores the resulting token with Windows DPAPI for your Windows user only. No client secret is used.
- **Automatic lobbies** — With *Find streams in my voice channel automatically* on, LookHere asks the relay's Discord bot for your voice channel. When you start a stream (Go Live), LookHere becomes the host for that stream's lobby. Choose Watch to select a signed-in streamer. Leaving the channel clears that choice. Refresh requests an updated list. The share and watch areas are chosen on the Streams tab: a whole monitor, a chosen window or a custom region.
- **Lobby codes** — Without Discord sign-in, choose **Use lobby code**. LookHere shows a 16-character code like `ABCD-EFGH-JKLM-NPQR`. A viewer types that code under **Join with a lobby code** and chooses **Watch with code**. The host can clear all pointers and require the invite code (the separate code shown under the lobby code) before viewers can point.
- **Share and watch at the same time** — One overlay process draws your hosted session and your watched stream together. The overlay is click-through, never takes focus and is excluded from your own screen capture, so friends' pointers never show up in a stream you share. Keep the launcher open, or in the system tray (enable tray mode in Settings), while you share or watch.
- **Pointers and pings** — Viewers move over the watched stream, hold the hotkey (default Left Shift) and middle-click to ping. The viewer overlay only sends pointers while Discord is the active window.

### Align standalone pointers

Discord's official APIs do not tell LookHere which window or screen a stream shows. The standalone host selects the share area directly:

| Share area | Use it when |
| --- | --- |
| Whole monitor | Your Discord stream shows an entire screen. This maps exactly. |
| Window | Your stream shows one whole window. LookHere uses the visible window frame (title bar and borders included). |
| Custom region | Your stream shows a cropped area. Select exactly the rectangle the stream shows. |

For manual placement, viewers choose the whole monitor that shows the Discord stream, or a custom region drawn around the video picture. When the host reports the stream's aspect ratio, the viewer layer fits pointers into the letterboxed video inside the watch area. If pointers are offset, reselect the region around the video or share the whole monitor. Do not use cropping or borders encoded inside the stream video with region mode.

### Discord API limits

- The bot uses official gateway intents `GUILDS | GUILD_VOICE_STATES` only. It sees guild voice channels and streams that its Discord application can view. It cannot see DMs or group calls: use lobby codes there.
- LookHere never uses self-bots or user tokens. Only official OAuth2 and bot APIs are used.
- The bot only reports that a member is streaming and in which voice channel. It does not report the stream's capture source, resolution or crop. That is why the host and viewer pick areas explicitly.
- The host overlay and viewer overlay depend on the Discord window layout matching the selected areas. Exclusive fullscreen games, protected content and capture tools that ignore Windows capture exclusion can hide or duplicate pointers.

### Relay setup for automatic lobbies

The official relay at `https://lookhere-relay.onrender.com/` is configured automatically by the launcher and overlay. Automatic voice lobbies with focus matching need relay **0.4.0** with these environment variables:

- `DISCORD_CLIENT_ID` — the Discord application's client ID (public clients use PKCE, no secret).
- `DISCORD_BOT_TOKEN` — a bot token from the same Discord Developer Portal application.

In the Discord Developer Portal, add `http://127.0.0.1:47800/callback` as a redirect URI for the application, and invite the bot to your server with permission to view the voice channels. The relay checks `/health` for its version; `render.yaml` lists the optional variables. Manual lobby codes work even when the bot is not configured and on older relays.

## Build from source

Use Windows x64 with Node 24 or newer, Git, .NET 10 SDK and Inno Setup 6. From the repository root in PowerShell run

```powershell
npm ci
npm --prefix server ci
npm test
./scripts/package.ps1 -TestSetup
npm run test:standalone
npm run test:windows
./scripts/test-updater.ps1
```

Packages and checksums are written to release/assets. See [the changelog](CHANGELOG.md) and [license](LICENSE).
