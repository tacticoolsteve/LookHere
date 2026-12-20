# LookHere 0.2.2

Point at a friend's Discord stream with **Left Shift**. The streamer sees your cursor over their shared desktop or app. Other LookHere viewers see it in Discord. A click sends a visual ping. You never control the streamer's mouse.

[Download LookHere-Setup.exe](https://github.com/tacticoolsteve/LookHere/releases/latest/download/LookHere-Setup.exe) · [All releases and checksums](https://github.com/tacticoolsteve/LookHere/releases)

![The LookHere Windows launcher before installation](assets/home.png)

## Install on Windows x64

1. Both the streamer and anyone who wants to point need the Windows desktop version of Discord and LookHere.
2. Run **LookHere-Setup.exe**. It installs the launcher and bundled packages for your account. No separate .NET runtime, terminal or server setup is needed.
3. Open **Plugin → Install and enable** and confirm the Vencord installation. LookHere closes Discord, connects it to the bundled Vencord build and starts Discord again. This step is also how you upgrade an older LookHere installation. If Discord is missing, use the Discord download button first.
4. LookHere starts Discord for you. You can close the launcher while playing. The plugin starts the overlay when you share and closes it when the stream ends.

The portable ZIP skips the shortcut and Windows installer steps. Extract the whole folder to a writable location. Connecting to Discord still installs the plugin and overlay for your Windows account. The individual EXEs and Plugin.zip in Releases are updater assets.

LookHere uses a **custom Vencord build** and the official Vencord Installer CLI. Third-party client modifications may violate Discord's terms. Use the software at your own discretion. A standard Vencord loader can be restored on removal. LookHere declines to replace unrecognized custom builds. If you maintain your own build, use the [source instructions](#build-from-source) to include LookHere alongside your other plugins.

## Point and ping

- **Viewer** — Watch the stream, move over its picture and hold **Left Shift** or **Backquote**. A small ring marks your own cursor. Left-click to ping. Release the key, leave the video, or switch windows to hide. The default inactivity timeout is 2.5 seconds. Move again to resume.
- **Streamer** — In your stream's context menu, enable or pause pointers, limit simultaneous pointers to 1–16, clear them, toggle the overlay or choose who can point. **Invite code only** requires viewers to enter the eight-character code you share with them. **Locked** is read-only.
- **Bindings** — The launcher's Overlay tab offers common keys. For other combinations, use **Discord → Vencord → Plugins → LookHere → Record**. Extra keys cancel an exact match. Esc cancels recording. Use Clear to disable a binding. Typing in text fields does not activate pointing.
- **Appearance** — Choose arrow or dot, size and name visibility. Viewer colors are assigned per session. Name visibility is a display preference only.

![Overlay settings with automatic capture, monitor, activation key and pointer options](assets/overlay.png)

## Align the overlay

Choose **Overlay** with Discord closed, then **Save changes**. The app uses one normalized point for both the video and native overlay. It accounts for the decoded video dimensions, CSS object fit and position, and bars around the video. The Windows overlay maps the result to physical pixels using per-monitor DPI awareness.

| Capture mode | When to use it |
| --- | --- |
| Automatic | Uses the visible window frame (title bar and borders included, as recorded in the stream) for a shared window, or the largest window of the shared process when Discord reports only a PID. Resolves a screen source ID to a display when available. The selected monitor is the fallback for unknown screens. |
| Monitor | Force the full display. The primary is first, then displays are sorted by horizontal and vertical position. |
| Custom region | Select the monitor and drag around the exact captured area, including any captured window chrome. Esc cancels. The rectangle stays fixed until you select it again. |

A minimized or inaccessible app can hide the overlay until its window is visible again. If Discord exposes the wrong window in a multi-window app, switch to a manual mode. If the capture includes a title bar, crops, or black padding encoded **inside** the video, automatic placement can be off. LookHere never analyzes screen pixels. Re-select a region after moving the target or changing the display layout. Use **borderless fullscreen** or windowed mode. Exclusive fullscreen, protected games and capture tools that ignore Windows capture exclusion can hide or duplicate pointers. There is no game injection or anti-cheat bypass.

## Updates, repair and removal

The launcher checks the latest stable GitHub Release when opened. **Updates** shows installed and available versions, notes and download progress. Install individually or opt into automatic installation. The launcher downloads and verifies every file first, then closes Discord, applies plugin, overlay or setup changes and starts Discord again. Repair and Remove do the same. If Discord or the overlay does not close, quit it from the system tray and retry. Launcher updates run in a separate process and require a successful startup signal. The launcher checks the release tag, official URLs, protocol and minimum launcher version, and compares SHA-256 digests against GitHub asset metadata and the manifest. This trust model depends on the repository and GitHub account staying secure. Builds are unsigned.

An incomplete download cannot replace installed files. File changes use same-volume staging and backups for rollback on errors. A power failure during a multi-file change may require **Plugin → Repair**. The cached packages allow offline repair. Reinstall the setup package if the cache or launcher is damaged. Repair after a Discord upgrade if the plugin disappears.

Use **Plugin → Remove** to disconnect the managed build and remove the overlay while keeping the launcher. To remove everything, quit Discord and LookHere, including tray icons, then uninstall LookHere from Windows Settings. Vencord settings, themes, LookHere preferences and logs remain. A previous standard Vencord loader is restored only if it was saved during setup and its patcher still exists. An installation predating this feature might have no previous loader to restore.

## Troubleshooting and privacy

- **Connecting or reconnecting** — The [Render relay](https://lookhere-relay.onrender.com/health) can take a minute to wake. The launcher status is a health check. The stream menu shows actual session status. The plugin retries with backoff. Sessions are memory-only and disappear on relay restart. Re-enter an invite code after a new session starts.
- **No pointers** — Check that both people enabled LookHere, the viewer has selected the correct stream, the host allows pointers and the Discord window has focus. Only one watched stream is targeted at a time. Discord UI or store changes can affect stream detection, pop-outs and menu integration.
- **Diagnostics** — Use **Settings → Open logs**. Logs and the managed build live in `%LOCALAPPDATA%\LookHere`. The launcher supports optional Windows startup, tray mode and light theme.
- **Data sent** — HTTPS and WSS on the official relay's `/ws` route carry an opaque lookup key derived from Discord IDs, a display name, pointer coordinates, pings, permissions and ephemeral session credentials. No Discord credentials, chat, window titles or screen images go to LookHere. The hosting provider sees connection IPs. The launcher also contacts GitHub for releases.
- **Access** — Role tokens are scoped to a session. The server checks pointer permissions, payload sizes, normalized positions, rate limits and failed invite attempts. It cannot independently verify Discord membership or names. Anyone who can derive the lookup key can join an open session. Use an invite code for trusted pointing. Read-only viewers can still receive names and pointer data.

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

Packaging checks out [Vencord 1.15.22](https://github.com/Vendicated/Vencord/tree/69557744dcd57933f60172bb725d8967eb2b1b9f), installs its pinned pnpm dependencies and verifies [Vencord Installer v1.5.3](https://github.com/Vencord/Installer/tree/v1.5.3). The bundled build disables Vencord's own updater so it cannot replace the custom plugin. Build artifacts, the versioned manifest and SHA256SUMS.txt go to `release/assets`. GitHub Actions builds and tests these packages on Windows. Publish the entire asset set together under the matching v-prefixed tag.

For your own Vencord source tree, run `npm run build:plugin -- --vencord C:\path\to\Vencord` then use its normal install flow. This replaces only `src/userplugins/lookhere` in that checkout. The overlay can be built and installed separately with `npm run build:overlay` and `npm run install:overlay`.

Production configuration lives in `plugin/production.json`. For development only, run `npm --prefix server run build` and `npm --prefix server start`. Set `LOOKHERE_RELAY_URL=http://127.0.0.1:8787` in the build environment and pass `--dev` to the plugin build. Use a Debug overlay for local WS. Production builds require the official WSS route. The existing [Render Blueprint](render.yaml) deploys the server without changes.

See [validation and benchmarks](VALIDATION.md). LookHere source is [MIT licensed](LICENSE). The packaged Vencord build and installer include their respective GPL licenses. Their pinned source links above and the LookHere tag identify the sources used to build the package.
