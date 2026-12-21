# LookHere 0.3.3 preview

Point at a friend's Discord stream with **Left Shift**. The streamer sees your cursor over their shared screen or window. With the matching 0.3.3 relay and standalone clients, only the host receives your pointer coordinates and pings. A click sends a visual ping. You never control the streamer's mouse.

LookHere works **standalone** with the official Discord client. Vencord is optional.

**Preview rollout** — Use the matching 0.3.3 launcher, overlay and relay for host-only pointing. Verified stream lists need the signed-in filter on the relay. Older relays may still broadcast coordinates to other viewers.

[Download LookHere-Setup.exe](https://github.com/tacticoolsteve/LookHere/releases/latest/download/LookHere-Setup.exe) · [All releases and checksums](https://github.com/tacticoolsteve/LookHere/releases) · [Changelog](CHANGELOG.md)

![The LookHere Windows launcher](assets/home.png)

## Install on Windows x64

1. Both the streamer and anyone who wants to point need the Windows desktop version of Discord and LookHere.
2. Run **LookHere-Setup.exe**. It installs the launcher, the desktop overlay and the bundled packages for your account. No separate .NET runtime, terminal or server setup is needed.
3. Open **Standalone** in the launcher. If the desktop overlay shows *Not installed*, choose **Install overlay**.
4. To point in the standalone overlay, hold **Left Shift** while the Discord stream video is under your cursor. Left-click to ping.

The portable ZIP skips the shortcut and Windows installer steps. Extract the whole folder to a writable location. The individual EXEs, Plugin.zip and manifest.json in Releases are updater assets. The launcher always uses the official relay at `https://lookhere-relay.onrender.com/`.

## Standalone mode (no Vencord)

### Follow the large Discord video

1. New installs default to **Whole monitor**. Select the monitor showing Discord and choose **Watch** for the intended signed-in streamer. For automatic switching, select **Discord focus** instead. Existing watch area choices are preserved.
2. Both people sign in and enable automatic lobbies. The streamer selects the monitor or window being shared.
3. Click a stream in Discord so it becomes larger than the thumbnails. Wait for LookHere to connect, then hold **Left Shift** over the picture. Click to ping. Releasing Shift hides the ring. In Whole monitor mode, use Watch or Next stream to switch. Discord focus follows the large stream automatically.
4. For a manual code, enlarge the host's video first. The code fixes the recipient. The first detected large stream is used for placement. To switch hosts, stop watching and enter their code.

The launcher reads the English call tile accessibility labels and screen rectangles locally using Windows UI Automation. No screenshots are taken. Automatic mode uses the signed-in streamer's Discord username from the relay. It skips ambiguous grids, cameras and unverified names. If a tile cannot be read, use **Custom region** with **Watch**. Keep Discord at normal video zoom.

- **Discord sign-in** — On the **Standalone** tab, choose **Sign in**. Your browser opens Discord's consent page and returns to `http://127.0.0.1:47800/callback` on your PC. LookHere stores the resulting token with Windows DPAPI for your Windows user only. No client secret is used.
- **Automatic lobbies** — With *Find my voice channel and match streams automatically* on, LookHere asks the relay's Discord bot for your voice channel. When you start a stream (Go Live), LookHere becomes the host for that stream's lobby. Choose Watch to select a signed-in streamer. Leaving the channel clears that choice. Refresh requests an updated list. The share and watch areas are chosen on the Standalone tab: a whole monitor, a chosen window or a custom region.
- **Lobby codes** — Without Discord sign-in, choose **Share with lobby code**. LookHere shows a 16-character code like `ABCD-EFGH-JKLM-NPQR`. A viewer types that code under **Join with a lobby code** and chooses **Watch with code**. The host can clear all pointers and require the invite code (the separate code shown under the lobby code) before viewers can point.
- **Share and watch at the same time** — One overlay process draws your hosted session and your watched stream together. The overlay is click-through, never takes focus and is excluded from your own screen capture, so friends' pointers never show up in a stream you share. Keep the launcher open, or in the system tray (enable tray mode in Settings), while you share or watch.
- **Pointers and pings** — Viewers move over the watched stream, hold the hotkey (default Left Shift) and left-click to ping. The viewer overlay only sends pointers while Discord is the active window.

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

The official relay at `https://lookhere-relay.onrender.com/` is configured automatically by the launcher and overlay. Automatic voice lobbies with focus matching need relay **0.3.2** with these environment variables:

- `DISCORD_CLIENT_ID` — the Discord application's client ID (public clients use PKCE, no secret).
- `DISCORD_BOT_TOKEN` — a bot token from the same Discord Developer Portal application.

In the Discord Developer Portal, add `http://127.0.0.1:47800/callback` as a redirect URI for the application, and invite the bot to your server with permission to view the voice channels. The relay checks `/health` for its version; `render.yaml` lists the optional variables. Manual lobby codes work even when the bot is not configured and on older relays.

## Optional Vencord plugin

Install the plugin from **Plugin → Install and enable**. LookHere closes Discord, connects it to the bundled Vencord build and starts Discord again. The plugin adds an in-Discord stream menu (enable or pause pointers, pointer limits, clear, overlay toggle, access mode) and automatic stream detection inside Discord.

LookHere uses a **custom Vencord build** and the official Vencord Installer CLI. Third-party client modifications may violate Discord's terms. Use the software at your own discretion. A standard Vencord loader can be restored on removal. LookHere declines to replace unrecognized custom builds. If you maintain your own build, use the [source instructions](#build-from-source) to include LookHere alongside your other plugins.

Legacy plugin users can still point at other plugin streams. Automatic standalone lobbies have a separate membership check. Use the standalone launcher on both PCs for these lobbies. When the Vencord plugin is active, automatic standalone lobbies pause to avoid double pointers; the manual standalone controls still work.

## Point and ping

- **Viewer** — Watch the stream, move over its picture and hold **Left Shift** or **Backquote**. A small ring marks your own cursor. Left-click to ping. Release the key, leave the video, or switch windows to hide. The default inactivity timeout is 2.5 seconds. Move again to resume.
- **Streamer (plugin)** — In your stream's context menu, enable or pause pointers, limit simultaneous pointers to 1–16, clear them, toggle the overlay or choose who can point. **Invite code only** requires viewers to enter the eight-character code you share with them. **Locked** is read-only.
- **Streamer (standalone)** — On the Standalone tab, toggle **Require the invite code to point**, use **Clear pointers**, and read the lobby or invite code from the card. Viewers enter the invite code under the watch status to unlock pointing.
- **Bindings** — The launcher's Overlay tab offers common keys for the overlay in both modes. For other combinations in the plugin, use **Discord → Vencord → Plugins → LookHere → Record**. Extra keys cancel an exact match. Esc cancels recording. Use Clear to disable a binding. Typing in text fields does not activate pointing.
- **Appearance** — Choose arrow or dot, size and name visibility. Viewer colors are assigned per session. Name visibility is a display preference only.

![Overlay settings with automatic capture, monitor, activation key and pointer options](assets/overlay.png)

## Overlay settings

The **Overlay** tab holds options shared by standalone and plugin modes: start the overlay automatically, capture area for plugin streams, monitor, custom region, hold-to-point key, pointer size, viewer names and dots. With the plugin active, **Save changes** asks you to close Discord first. Without the plugin, standalone pointers pick up the new options right away.

| Capture mode (plugin) | When to use it |
| --- | --- |
| Automatic | Uses the visible window frame (title bar and borders included, as recorded in the stream) for a shared window, or the largest window of the shared process when Discord reports only a PID. Resolves a screen source ID to a display when available. The selected monitor is the fallback for unknown screens. |
| Monitor | Force the full display. The primary is first, then displays are sorted by horizontal and vertical position. |
| Custom region | Select the monitor and drag around the exact captured area, including any captured window chrome. Esc cancels. The rectangle stays fixed until you select it again. |

A minimized or inaccessible app can hide the overlay until its window is visible again. Exclusive fullscreen, protected games and capture tools that ignore Windows capture exclusion can hide or duplicate pointers. There is no game injection or anti-cheat bypass.

## Updates, repair and removal

The launcher checks the latest stable GitHub Release when opened. **Updates** shows installed and available versions, notes and download progress. Install individually or opt into automatic installation. The launcher downloads and verifies every file first, then closes Discord, applies plugin, overlay or setup changes and starts Discord again. Repair and Remove do the same. If Discord or the overlay does not close, quit it from the system tray and retry. Launcher updates run in a separate process and require a successful startup signal. The launcher checks the release tag, official URLs, protocol and minimum launcher version, and compares SHA-256 digests against GitHub asset metadata and the manifest. This trust model depends on the repository and GitHub account staying secure. Builds are unsigned.

An incomplete download cannot replace installed files. File changes use same-volume staging and backups for rollback on errors. A power failure during a multi-file change may require **Plugin → Repair** (or reinstall the overlay from the Standalone tab). The cached packages allow offline repair. Reinstall the setup package if the cache or launcher is damaged. Repair after a Discord upgrade if the plugin disappears.

Use **Plugin → Remove** to disconnect the managed build and remove the overlay while keeping the launcher. To remove everything, quit Discord and LookHere, including tray icons, then uninstall LookHere from Windows Settings; a full uninstall also removes the stored Discord sign-in token. To sign out of Discord earlier, use **Sign out** on the Standalone tab; this deletes the stored token. Vencord settings, themes, LookHere preferences, lobby settings and logs remain. Updates, Repair and Remove pause standalone sharing and stop the overlay before they change files or close Discord, then resume when done. A previous standard Vencord loader is restored only if it was saved during setup and its patcher still exists.

## Troubleshooting and privacy

- **Connecting or reconnecting** — The [Render relay](https://lookhere-relay.onrender.com/health) can take a minute to wake. LookHere retries with backoff during cold starts and reconnects when the network returns. Sessions are memory-only and disappear on relay restart. Re-enter an invite code after a new session starts.
- **No automatic lobby** — Check `/health` reports version 0.3.1, that the relay has the Discord bot configured (the Standalone tab says *Discord lobbies not set up on this relay* otherwise), that you signed in, and that the voice channel is visible to the bot. Join a voice channel and start a stream in Discord. Manual lobby codes work without any of this.
- **Sign-in window** — The browser returns to port 47800 on `127.0.0.1`. If another program holds that port, close it and try again. If the relay's Discord application changed, sign in again.
- **No pointers** — Check that both people have the overlay installed and running, the viewer watches the correct stream, the host allows pointers (invite-only needs the invite code), and the Discord window has focus. Only one watched stream is targeted at a time.
- **Diagnostics** — Use **Settings → Open logs**. Logs and the managed build live in `%LOCALAPPDATA%\LookHere`. The launcher supports optional Windows startup, tray mode and light theme.
- **Data sent** — HTTPS and WSS on the official relay's `/ws` route carry an opaque lookup key derived from Discord IDs (or a random manual lobby code), a display name, pointer coordinates, pings, permissions, stream aspect and ephemeral session credentials. During Discord sign-in, the OAuth access token is sent only in the `Authorization` header to the official relay's `/api/discord/lobby` over HTTPS and is checked against Discord `/oauth2/@me`; the relay does not store or log it. The token is stored on your PC with Windows DPAPI. The bot token never leaves the relay. No screen images, chat or window titles go to LookHere. The hosting provider sees connection IPs. The launcher also contacts GitHub for releases and Discord for sign-in and token refresh.
- **Access** — Role tokens are scoped to a session. The server checks pointer permissions, payload sizes, normalized positions, rate limits and failed invite attempts. It cannot independently verify Discord membership or names for manual lobby codes. Automatic rooms require one-use grants bound to a role and voice channel. The server rechecks live stream ownership and membership and closes sessions on voice loss. Legacy plugin rooms and manual codes rely on the lookup key. Use an invite code for trusted pointing. Read-only viewers can still receive names and pointer data.

## Build from source

Use Windows x64 with Node 24 or newer, Git, .NET 10 SDK and Inno Setup 6. From the repository root in PowerShell run

```powershell
npm ci
npm --prefix server ci
npm test
./scripts/package.ps1 -TestSetup
npm run test:video
npm run test:windows
./scripts/test-updater.ps1
```

`npm test` runs the relay and plugin tests. `npm run test:windows` runs the Windows integration tests against `release/bundle` from the package step (it covers installer rollback, Vencord CLI handling, overlay flags, standalone helpers, PKCE, DPAPI token storage, lobby parsing and overlay payloads).

Packaging checks out [Vencord 1.15.22](https://github.com/Vendicated/Vencord/tree/69557744dcd57933f60172bb725d8967eb2b1b9f), installs its pinned pnpm dependencies and verifies [Vencord Installer v1.5.3](https://github.com/Vencord/Installer/tree/v1.5.3). Build artifacts, the versioned manifest and SHA256SUMS.txt go to `release/assets`. GitHub Actions builds and tests these packages on Windows. Publish the entire asset set together under the matching v-prefixed tag.

Production configuration lives in `plugin/production.json`. For development only, run `npm --prefix server run build` and `npm --prefix server start`. Set `LOOKHERE_RELAY_URL=http://127.0.0.1:8787` in the build environment and pass `--dev` to the plugin build. Use a Debug overlay for local WS. Production builds require the official WSS route. Set `DISCORD_CLIENT_ID` and `DISCORD_BOT_TOKEN` for the local relay to try automatic lobbies; omit them to test manual lobby codes and client behavior. The [Render Blueprint](render.yaml) describes the single web service. Deployment is manual.

See [validation and benchmarks](VALIDATION.md) and the [changelog](CHANGELOG.md). LookHere source is [MIT licensed](LICENSE). The packaged Vencord build and installer include their respective GPL licenses. Their pinned source links above and the LookHere tag identify the sources used to build the package.
