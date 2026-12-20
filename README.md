# LookHere 0.1.0

**Stop explaining. Start pointing.**

LookHere is a custom Vencord plugin for Discord screen shares. Viewers hold a hotkey and point at anything on a live stream. The streamer and other viewers see colored cursors with Discord usernames and animated click pings. LookHere never moves or clicks anyone else's mouse.

The release has four parts:

1. **Vencord plugin** (`plugin/`) in TypeScript with a Discord-style menu in the stream controls, Discord settings, light/dark theme support, and an optional Windows desktop overlay helper.
2. **Relay server** (`server/`) in Node.js + TypeScript, with only the `ws` package. It is small enough for Render's free tier.
3. **Windows overlay** (`overlay/LookHereOverlay/`) in C# WinForms. It is transparent, click-through, topmost and never takes focus.
4. **Scripts and deployment files** for installing, building and testing.

![LookHere logo](assets/logo.svg)

---

## Features

- **Viewer pointers:** Hold a hotkey while hovering over the stream video. Your pointer appears for everyone in the session.
- **Pointing feedback:** While you hold the hotkey over the video, a small ring in your color shows around your cursor. Only you see this ring; other people see your normal pointer.
- **Real-time sync:** Pointer frames go over WebSocket at up to about 26 Hz. The in-Discord layer uses a 90 ms interpolation buffer for smooth movement; the Windows overlay smooths movement locally.
- **Colors and names:** Each viewer gets a unique color from a 32-color palette, plus their Discord display name. Label text switches between dark and white for contrast.
- **Click pings:** Left-click while pointing to send an expanding ring at that spot. You also see your own ping immediately.
- **Multiple pointers:** The streamer chooses a limit from 1 to 16 simultaneous pointers.
- **Streamer controls:** The LookHere section in your active stream's context menu has:
  - Enable pointers (on/off; off makes the session read-only)
  - Who can point: Everyone watching, Invite code only, or Locked (view only)
  - Max pointers: 1, 2, 4, 8 or 16
  - Copy invite code
  - Desktop overlay toggle
  - Clear pointers
  - Connection status and retry
- **Invite code:** In code mode, viewers without a valid code can watch but cannot point. They see a small LookHere code box on the video. Codes are 8 characters like `ABCD-EFGH`.
- **Custom hotkeys:** Record one key or a modifier combination in Vencord settings. Defaults are Left Shift and Backquote (`` ` ``). Matching is exact, so extra keys cancel pointing.
- **Auto-hide:** Pointers disappear when a viewer stops holding the hotkey, leaves the stream content, or stops moving for the streamer's pointer timeout (1.5 to 8 seconds). A stationary pointer hides and comes back on the next mouse move while the hotkey is still held.
- **Geometry handling:** Coordinates are normalized to the actual video picture, so scaling, aspect ratio, fullscreen and letterbox/pillarbox bars are handled. The 4-decimal coordinates keep frames small.
- **Desktop overlay (optional, Windows):** Shows the same remote pointers over the streamer's shared application window or selected monitor.
- **Privacy:** No Discord tokens, messages or account data are sent to the relay. Stream lookup uses an opaque hash. See [Security and privacy](#security-and-privacy).

Target release: **0.1.0**.

---

## Project layout

```
LookHere/
  plugin/                     Vencord userplugin source
    index.tsx                 Plugin entry, stream sync, menu patch
    native.ts                 Desktop CSP helper + overlay process control
    host.ts / viewer.ts       Streamer and viewer session managers
    overlayDom.ts             Pointer layer, name tags, pings, invite gate
    pointerInput.ts           Hold-to-point hotkey and pointer sender
    geometry.ts               Video content rect and coordinate mapping
    interpolation.ts          Sample buffer and delayed interpolation
    settings.tsx              Vencord settings and custom controls
    styles.css                Layer, gate, toast and settings styles
    ui/                       Menu, hotkey recorder, about card, logo icon
  server/                     WebSocket relay (Node.js, TypeScript)
  overlay/LookHereOverlay/    Windows desktop overlay (C#)
  scripts/                    Install and build scripts, plugin tests
  tests/                      Plugin unit tests and patch fixture
  assets/logo.svg             Logo
  render.yaml                 Render Blueprint
  package.json                Root scripts for building and testing
  LICENSE                     MIT
```

The plugin is copied into `Vencord/src/userplugins/lookhere` at build time. Nothing in Vencord is modified in place.

---

## Requirements

- **Node.js 22 or newer** (tested with Node 26).
- **Git** and a **Vencord source checkout** for the plugin. The build uses Vencord's current Node-based build script.
- **Windows 10/11 x64** for the desktop overlay. Building the overlay needs the **.NET 10 SDK**; the published exe is self-contained and does not need .NET on the target PC.
- A **Render** account (or any host for Node.js) if you want a relay on the internet. For testing alone, the local relay is enough.

---

## Quick start (local relay)

### 1. Start the relay

```bash
cd server
npm install
npm test          # builds and runs the relay integration tests
npm start         # listens on http://127.0.0.1:8787
```

Check it with `curl http://127.0.0.1:8787/health`. The response contains `"status":"ok"`.

The plugin's default Relay URL is `http://127.0.0.1:8787`, so local testing needs no setting change.

Optional relay environment variables:

| Variable | Default | Purpose |
| --- | --- | --- |
| `PORT` | `8787` | Listen port |
| `HOST` | `127.0.0.1` | Listen interface. Use `0.0.0.0` on Render |
| `TRUST_PROXY` | off | Set to `1` to use forwarded client IPs for rate limits |
| `RENDER` | off | `true` also enables trusted proxy handling |

### 2. Build the Vencord plugin

Clone the current Vencord source somewhere, then run from the LookHere folder:

```bash
npm install
npm run build:plugin -- --vencord ../Vencord
```

The script copies `plugin/` into `<Vencord>/src/userplugins/lookhere`, installs Vencord dependencies with its pinned pnpm version if needed, runs Vencord's build, and checks that `LookHere` is in `dist/renderer.js`.

- Add `--dev` to build a dev (unminified) Vencord.
- You can also set `VENCORD_DIR` instead of `--vencord`.
- `npm run install:plugin -- --vencord ../Vencord` only copies the plugin source.

The build was checked against Vencord commit `69557744dcd57933f60172bb725d8967eb2b1b9f` (2026-12-18).

### 3. Install the local Vencord build

From the Vencord checkout, use Vencord's normal install flow (`pnpm inject`, or run the Vencord Installer for that checkout). This points the Discord desktop app at your local build that includes LookHere. Restart Discord after installing.

> `pnpm inject` downloads the Vencord Installer and changes your Discord installation. It was **not** run as part of preparing this repository.

### 4. Enable LookHere

1. Open Discord desktop settings, go to **Vencord → Plugins**, and enable **LookHere**.
2. Open LookHere's settings. Confirm **Relay URL** matches your relay (`http://127.0.0.1:8787` for local).
3. Join a voice channel and start a stream.

**Important for remote relays:** Vencord builds Discord's Content Security Policy before the window loads. The LookHere native helper adds the saved relay origin (HTTP + WebSocket) at startup. When you change Relay URL, **restart Discord** once so the new origin is allowed. Without a restart, requests to the new relay URL may be blocked by CSP.

---

## Deploy the relay to Render

The repository includes `render.yaml` as a Render Blueprint.

1. Put the LookHere folder in a Git repository and push it to GitHub or GitLab.
2. In Render, choose **New → Blueprint** and select that repository. Render reads `render.yaml`.
3. The Blueprint creates one free Node web service with:
   - Root directory: `server`
   - Build command: `npm ci && npm run build`
   - Start command: `npm start`
   - Health check path: `/health`
   - Environment: `NODE_VERSION=22`, `HOST=0.0.0.0`, `TRUST_PROXY=1`, `RENDER=true`
4. When the deploy is live, open `https://<your-service>.onrender.com/health`. It must return HTTP 200 with `"status":"ok"`.
5. Copy the service URL into Vencord → LookHere → **Relay URL** (for example `https://lookhere-relay.onrender.com`), then **restart Discord**.
6. Every viewer must set the same Relay URL in their LookHere settings and restart Discord once.

Manual service settings (if you do not use the Blueprint) are the same as the list above.

### UptimeRobot

Create an HTTP(S) monitor with:

- URL: `https://<your-service>.onrender.com/health`
- Method: GET
- Expected status: 200
- Interval: 5 minutes (or your plan's smallest interval)

The health endpoint returns JSON with `status`, `version`, `uptimeSeconds`, `sessions`, `connections` and `time`. It does not require a key and is safe to poll.

### Render free-tier behavior

- Free web services sleep after a period of inactivity. The exact delay is controlled by Render.
- The first request after sleep can take many seconds. A UptimeRobot monitor reduces sleep periods.
- Deploys and restarts clear all sessions because the relay keeps state in memory.
- LookHere reconnects automatically: the host creates a new session if the old one ends while the stream is live, viewers retry and rejoin (they keep retrying every 5 seconds while the stream stays active, for example during a Render cold start), and the overlay reconnects or is relaunched by the plugin. Viewers may see a short reconnect message.
- Free instances have limited CPU and bandwidth. LookHere is light (small JSON frames, at most about 26 pointer frames per second per pointing viewer), but it is intended for small groups. The relay's own limits cap sessions at 500, viewers per session at 32, and simultaneous pointers per session at 16 (default 8).

---

## Using LookHere

### On the streamer's side

1. Start a screen share in a voice channel. LookHere creates a session for that stream automatically. No session is created when you are not streaming.
2. Open the context/options menu for your active stream. LookHere adds a section at the top with status and controls. (The patch targets the self-stream menu module identified by the `stream-settings-audio-enable` item.)
3. Set **Enable pointers**, **Who can point**, and **Max pointers**. Changes apply right away. Changing access, limits or pause clears current pointers, and existing viewers stay connected. Picking an option closes the stream menu; open it again to see the updated values.
4. Use **Copy invite code** to copy the code when using invite-code mode.
5. Pointers from viewers appear on your stream preview inside Discord. If you enable **Desktop overlay**, they also appear over the shared app or monitor.

If there is no session yet or the relay is busy, the menu shows the status and a **Retry connection** item.

### On the viewer's side

1. Watch a stream in the same voice channel while LookHere is enabled in settings.
2. LookHere joins the session automatically and matches the stream's owner. The host and viewer must use the same Relay URL.
3. Move the mouse over the stream video and **hold your hotkey** (default: Left Shift). A pointer is sent only while the hotkey matches exactly and you have permission to point. While pointing is active, a small ring in your color shows around your cursor on the video. Only you see this ring. It hides when your pointer hides (for example when you stop moving for the pointer timeout).
4. **Left-click** while pointing to send a click ping.
5. Release the hotkey to hide your pointer. Your own arrow pointer is not drawn inside the video; your normal OS cursor shows where you are. If you hold the hotkey while pointing is not allowed (paused, locked, invite code needed or pointer limit reached), a short message on the video tells you why.

If the streamer chose **Invite code only**, a small LookHere box appears at the top-left of the video. Enter the 8-character code and select **Join**. The box hides after the code is accepted.

### Hotkeys

- Default hold hotkey: **Left Shift** (`ShiftLeft`).
- Default alternate hotkey: **Backquote** (`` ` ``).
- Settings include a **Record** button. Press one key or a modifier + key combination. Press a modifier alone and release it to record that modifier alone. Press **Esc** to cancel recording. Use **Clear** to disable a hotkey.
- Hotkeys are exact: if you hold Left Shift and then press another key, the pointer hides until only the binding keys are held again.
- Keys are ignored while typing in Discord text fields, the invite-code box, or the hotkey recorder.
- When Discord loses focus, or you focus a text field, LookHere releases held keys so pointers never stick.

### LookHere settings

| Setting | Default | Notes |
| --- | --- | --- |
| Relay URL | `http://127.0.0.1:8787` | Must start with `http://` or `https://`. Restart Discord after changing it. |
| Hold to point | Left Shift | Custom recorder |
| Alternate hold to point | Backquote | Custom recorder; clear to disable |
| Join sessions as a viewer | On | Turn off to never join as a viewer |
| Who can point when my stream starts | Everyone watching | Everyone / Invite code only / Locked |
| Max pointers when my stream starts | 8 | 1, 2, 4, 8 or 16 |
| Pointer timeout | 2.5 seconds | 1.5, 2.5, 4, 6 or 8 seconds; hide after no movement |
| Auto-launch desktop overlay | Off | Windows desktop only |
| Overlay monitor | Monitor 1 (primary) | Used when no shared app window is found |
| Overlay path | empty | Optional full path to `LookHereOverlay.exe` |

Changes made in the stream menu are live and do not overwrite your defaults for the next stream.

### Pointer colors and auto-hide

- The relay assigns each viewer an unused color from a 32-color palette at join. Sessions allow up to 32 viewers, so every viewer gets a unique color. The desktop overlay uses the same colors.
- Remote cursor movement in the in-Discord layer is interpolated over a 90 ms delay at 60 fps, and only while at least one pointer is visible. With no pointers, no animation frames run. The Windows overlay uses 55 ms local smoothing while pointers or pings are active.
- The client sends pointer frames only when the position changes. It does not refresh a stationary pointer, so the relay hides it after the pointer timeout plus a small margin (250 ms, checked every 500 ms). Moving the mouse again sends a new frame and the pointer reappears. The relay runs the pointer sweep only while pointers exist.
- In the Windows overlay, animation runs at 60 fps only while pointers or pings move; static pointers do not use an animation timer.

---

## Desktop overlay (Windows)

The in-Discord pointer layer works on the stream video itself. The optional desktop overlay puts the same pointers directly over the shared screen or application, so the streamer does not have to watch the Discord preview.

### Build and install

On Windows with the .NET 10 SDK:

```powershell
npm run build:overlay
npm run install:overlay
```

- `build:overlay` publishes a self-contained single-file `overlay/dist/win-x64/LookHereOverlay.exe` (about 47 MB). It needs no .NET runtime on the target PC.
- `install:overlay` copies the exe to `%LOCALAPPDATA%\LookHere\LookHereOverlay.exe`. No administrator rights are needed.
- You can also pass `-Source` and `-Destination` to `scripts\install-overlay.ps1`, or set **Overlay path** in LookHere settings. The file name must be `LookHereOverlay.exe`.
- `scripts\build-overlay.ps1 -FrameworkDependent` builds a smaller exe that needs the .NET 10 Desktop Runtime.
- `LOOKHERE_OVERLAY_PATH` is also checked by the native helper.

### Behavior

- Enable **Desktop overlay** in the LookHere stream menu, or turn on **Auto-launch desktop overlay** in settings.
- The helper starts `LookHereOverlay.exe` with `windowsHide`, passes connection details as one JSON line on stdin, and keeps stdin open. Closing stdin tells the overlay to exit.
- Tokens go over stdin only. They are not in command-line arguments, and the helper does not log them.
- The overlay window is a layered, topmost, click-through, no-activate tool window. Mouse and keyboard input pass through it to the app below. It never takes focus and never captures input.
- **Placement:** If Discord reports the shared application's process ID, the overlay follows that process's main window bounds every 350 ms. If there is no usable window or PID, it covers the selected monitor. Monitors are ordered with the primary monitor first (Monitor 1), then by screen position.
- **Rendering:** The overlay draws cursor arrows, colored name pills, and expanding ping rings with GDI+ and updates the window with `UpdateLayeredWindow`. Movement is smoothed locally. It reconnects on its own with backoff (0.5 s to 5 s).
- **Exit:** It exits when the session ends, when its token is rejected or replaced, or when stdin closes (stream ends, plugin stops, host process closes).
- The helper reports overlay launch and exit errors, and the stream menu shows them as a hint. Overlay stdout and stderr go to `%LOCALAPPDATA%\LookHere\overlay.log`; the log is cleared at launch when it is larger than 256 KB.

### Overlay limitations

- Windows 10/11 x64 only. Built and tested for `win-x64`.
- Exclusive full-screen games and protected content may cover or block the overlay window.
- Window tracking is best-effort. It uses the shared PID that Discord exposes and that process's main window. Multi-window apps, elevated windows, windows changed after the stream starts, or unusual window borders can be placed slightly wrong. Full-screen shares usually have no PID and use the selected monitor. For reliable placement, share a single window or pick the correct monitor.
- The overlay covers only the shared window rectangle or one monitor. Pointers outside that area are clipped by the overlay window.
- The overlay was built and its startup/error paths were checked. It was **not visually tested on a live stream** during this release.

---

## Share with a friend (Windows)

`npm run build:share` packs a copy of the Vencord build in `.vencord-ref` for another Windows PC. It writes two zip files to `release/`. Add `-- --relay-url https://your-relay.example.com` (or set `LOOKHERE_RELAY_URL`) to put the relay address in the plugin package; the installer then turns LookHere on and sets the Relay URL for your friend:

- `LookHere-0.1.0-Plugin-win64.zip` (3.3 MB): the Vencord 1.15.22 build with LookHere, the official `VencordInstallerCli.exe`, `Install LookHere.cmd`, `Uninstall LookHere.cmd`, and `README.txt` for your friend. No Node.js, Git, or Vencord source is needed on the friend's PC.
- `LookHere-0.1.0-Overlay-win64.zip` (41.5 MB; the exe inside is about 47 MB): the optional `LookHereOverlay.exe` and `Install Overlay.cmd`.

What `Install LookHere.cmd` does:

1. Checks for a Discord desktop install with an `app.asar` under `%LOCALAPPDATA%` (`Discord`, `DiscordPTB` or `DiscordCanary`). If none is found, it stops before copying files.
2. Copies `payload\dist` and the installer to `%LOCALAPPDATA%\LookHere\Vencord`. If the package has `relay-url.txt` (written by `build:share --relay-url`), it merges `plugins.LookHere.enabled = true` and `plugins.LookHere.relayUrl` into `%APPDATA%\Vencord\settings\settings.json` and `%LOCALAPPDATA%\LookHere\Vencord\settings\settings.json`, keeps other settings and saves a `settings.json.lookhere-backup` copy when a settings file already exists. Both folders are needed: the installer starts Discord with `VENCORD_USER_DATA_DIR` set to its folder, while a normal Discord start reads `%APPDATA%\Vencord`. It writes the settings again after the installer returns, in case a running Discord saved its old settings while closing.
3. Runs `VencordInstallerCli.exe --install --branch auto` with `VENCORD_USER_DATA_DIR` set to `%LOCALAPPDATA%\LookHere\Vencord` and `VENCORD_DEV_INSTALL=1`. The official installer writes an `app.asar` that loads `%LOCALAPPDATA%\LookHere\Vencord\dist\patcher.js` and closes and reopens Discord if it was running. It needs no network. If the patch fails on a fresh install, the copied folder is removed.
4. Prints the next steps: when the package has `relay-url.txt`, LookHere is already on and set; close Discord fully and start it again. Without `relay-url.txt`, the friend must enable **LookHere**, set **Relay URL** and restart Discord.

`Uninstall LookHere.cmd` checks the newest `app.asar` of each Discord branch for the LookHere patcher path. If one is patched, it runs `VencordInstallerCli.exe --uninstall --branch <that branch>` to restore vanilla Discord. If none is patched (for example after a Discord update replaced `app.asar`, or when LookHere was never installed), it skips that step. In both cases it removes `%LOCALAPPDATA%\LookHere\Vencord` and `LookHereOverlay.exe`. Vencord settings in `%APPDATA%\Vencord` are kept. If the friend already had Vencord, they install it again from vencord.dev after uninstalling.

`npm run test:share` runs these scripts against temporary `LOCALAPPDATA` and `APPDATA` folders with a fake Discord install. It also checks that the installer merges the LookHere settings without removing other Vencord settings.

Notes for sharing:

- Before you send the zip, put the relay online once (see [Deploy the relay to Render](#deploy-the-relay-to-render)), then build the package with `npm run build:share -- --relay-url https://your-relay.onrender.com`. Your friend then only needs to run `Install LookHere.cmd` and restart Discord. Both people must use the same Relay URL. If you build without `--relay-url`, send the URL with the zip and the friend must set it in Vencord → LookHere settings and restart Discord. The default `http://127.0.0.1:8787` only works on a local PC. The relay is not in the zip.
- The plugin zip fits a normal Discord upload. The overlay zip is large; send it only if the friend will stream and wants pointers over the shared window.
- The build targets the main Discord desktop install found in `%LOCALAPPDATA%` (stable, then Canary, then PTB, via `--branch auto`). Discord updates can remove the patch; run `Install LookHere.cmd` again.
- The package includes the GPL-3.0 license texts for Vencord and the Vencord Installer in `payload\licenses`.

---

## Security and privacy

- **No Discord tokens.** LookHere never reads or sends Discord authentication tokens, messages or account credentials.
- **Opaque stream lookup.** Both sides derive `discoveryKey = base64url(sha256("lookhere:v1:" + guildId + ":" + channelId + ":" + ownerId).slice(0, 16))`. Raw Discord IDs do not go to the relay. The key is a lookup value, not an authorization secret.
- **Tokens.** The relay creates a 256-bit host token, overlay token and per-viewer token with `crypto.randomBytes`. Only SHA-256 hashes are stored in memory. Tokens travel in the first WebSocket message, not in the URL.
- **Access control.** The relay enforces pause, lock, invite-code and max-pointer rules. Viewers with a valid code get a new writable token. Failed-code lockout is tracked per client IP and applies only to coded attempts in invite-code mode: after 10 wrong codes in a 5-minute window, that IP's coded attempts get HTTP 429 until the window resets. Code-less joins still work as read-only viewers. Host controls require the host token. The overlay token is read-only.
- **Rate limiting.** Token buckets limit HTTP requests, session creation, joining and WebSocket messages. Flooding sockets are closed with code 4002. Message size and JSON shape are validated. Host IPs are trusted only when `TRUST_PROXY`/`RENDER` is enabled.
- **In-memory only.** No database. Sessions, viewers, pointers and rate-limit buckets are cleared on restart. Sessions expire after 12 hours. Disconnected viewers are kept for 15 seconds and the host for 20 seconds to allow reconnects.
- **What the relay sees:** the hashed discovery key, chosen display names, colors, invite codes, normalized coordinates, ping events and connection metadata (such as IP addresses, held only for rate limiting and not logged). It does not receive screen contents.
- **UI safety.** Pointer names and codes are inserted with DOM text nodes, not HTML. Relay fields are validated and length-limited.
- **No mouse control.** Pointers are visual overlays only. No code path moves the streamer's mouse or injects input.

---

## Protocol summary

HTTP endpoints on the relay:

| Method | Path | Purpose |
| --- | --- | --- |
| GET | `/health` | Health check for Render and UptimeRobot |
| GET | `/` | Service name, version, protocol and paths |
| POST | `/api/sessions` | Host creates a session for a `discoveryKey` |
| POST | `/api/sessions/join` | Viewer joins or upgrades with an invite code |

WebSocket endpoint: `/ws`. The first client message authenticates:

```json
{ "t": "auth", "role": "host | viewer | overlay", "sessionId": "...", "token": "..." }
```

Client messages: `config` (host), `clear` (host), `end` (host), `p` (viewer pointer), `h` (viewer hide), `ping` (viewer ping).

Server messages: `ready`, `state`, `join`, `leave`, `p`, `h`, `ping`, `count`, `clear`, `deny`, `end`.

Close codes: `4001` bad auth or replaced, `4002` rate limited, `4004` session ended or not found, `4007` client auth timeout, `4008` server auth timeout.

---

## Development and tests

From the LookHere folder:

```bash
npm install                 # root dev dependency: esbuild, used by plugin tests
npm run test:server         # build relay + run 12 integration tests
npm run test:plugin         # 22 unit tests + stream-menu patch fixture test
npm test                    # both
npm run build:overlay       # self-contained Windows overlay
npm run build:share         # friend zips in release/ (uses .vencord-ref/dist and the overlay exe)
npm run test:share          # share zip install/uninstall test against a fake Discord folder
```

The plugin tests cover:

- Video content fitting for contain, cover, fill, none, scale-down, non-16:9 sources, unknown dimensions, letterbox rejection, point mapping and label contrast.
- Sample buffering, stale-sample clearing, 90 ms delayed interpolation and boundary behavior.
- Hotkey canonicalization, exact matching, validation and display labels.
- Relay URL validation, coordinate rounding, palette assignment, discovery-key hashing against Node's SHA-256, and remote pointer/ping store pruning.
- Stream menu items: the builder returns only Discord Menu item/group elements (the rule Discord's Menu API enforces), wires each control to the host actions, shows the error and retry state, and returns nothing when Discord's menu components are not registered yet.
- The actual stream-menu patch regular expressions from `plugin/index.tsx`, applied to a trimmed fixture of Discord's self-stream context menu module (both normal and minimal branches), plus a check that the injected renderer stays a plain function without a wrapper component.

Manual checks also used `.vencord-ref` (a Vencord checkout) and extracted Discord web assets. Those folders are local scratch and are ignored by git.

### What was verified for 0.1.0

- Relay: `npm test` in `server/` passes all 12 integration tests, including malformed WebSocket upgrade rejection, per-IP code lockout with read-only joins, placeholder capacity cleanup, unique colors for a full session, auth, pause/lock/code modes, rate limits, grace periods, reconnect, overlay receive-only behavior and `/health`.
- Plugin logic: `npm run test:plugin` passes 22 tests and the stream-menu patch test.
- Vencord build: the plugin compiles under Vencord's TypeScript project with zero errors in `plugin/` files, and Vencord's dev and production builds succeed with LookHere included in `dist/renderer.js` and the native helper in `dist/patcher.js` / `dist/vencordDesktopMain.js`.
  - Vencord's full `tsc --noEmit` currently exits with an upstream conflict between `standalone-electron-types` and `electron` type definitions. That conflict is unrelated to LookHere and also appears without the plugin.
- Overlay: `dotnet build` and the self-contained single-file publish succeed with 0 warnings and 0 errors. The exe exits cleanly with a logged error when stdin is empty or the startup payload is invalid.
- Scripts: `install-plugin.mjs`, `build-plugin.mjs`, `build-overlay.ps1` and `install-overlay.ps1` were run; the overlay install script was tested against a temporary destination path.
- Share package: `npm run build:share -- --relay-url https://lookhere-relay.onrender.com` produced both zips with `relay-url.txt`; `npm run test:share` also checked that the installer enables LookHere and sets the Relay URL in both Vencord settings folders, keeps another plugin's settings and an existing LookHere setting, and writes the settings backup. With `npm run test:share` against a temporary `LOCALAPPDATA` and `APPDATA` with a fake Discord install: the install script installed the files, patched the fake `app.asar` to require `LookHere\Vencord\dist\patcher.js`, and patched a second time without error. The overlay installer copied the exe to the temporary location. The uninstall script restored the original `app.asar` and removed the installed files and overlay exe. The same flow also passed through `Install LookHere.cmd` and `Uninstall LookHere.cmd` with spaces in the folder path. A Canary-only fake install also patched and unpatch cleanly with the Canary branch. The uninstaller skipped the unpatch and still removed the files when the fake Discord was not patched by LookHere (simulated Discord update and no prior install), and the installer stopped before copying when the fake Discord folder had no `app.asar`.

### What was not verified for 0.1.0

- No live Discord call/stream session was run to click through the LookHere menu, view pointers in Discord, test invite-code entry, or confirm light/dark appearance.
- The overlay window was not shown on a desktop or checked against a real shared window or monitor. Its drawing, process tracking and layered-window behavior compile but were not visually tested.
- Render deployment and UptimeRobot monitoring were not run. `render.yaml` and the health endpoint follow Render's schema, but the live deploy is untested.
- The share package scripts were tested against fake Discord folders only. They were not run on another person's PC or against a real Discord install. Windows SmartScreen prompts for a downloaded zip were not exercised.
- Vesktop, browser Vencord and non-Windows desktops were not tested. The native relay whitelist and desktop overlay exist only in Vencord on Discord desktop; other clients may block the relay URL or lack the overlay and CSP helper.

---

## Known limitations

- **Discord UI changes:** The menu patch is tied to Discord's current self-stream menu module (`"stream-settings-audio-enable"` and its two Fragment return branches). A Discord UI update can stop the patch from applying. Vencord logs a "patch had no effect" warning in that case. The video layer looks for the stream video through Discord's `data-selenium-video-tile` attribute, then call-tile videos, then the largest visible video that belongs to no other participant. DOM changes may still require selector updates, and the largest-video fallback can pick the wrong video when several large videos are visible.
- **Desktop-only native features:** The CSP relay whitelist and the Windows overlay need `native.ts`, which Vencord loads only in Discord desktop. On Vesktop or browser Vencord, the relay URL may be blocked by CSP and the overlay is unavailable. If the relay is blocked, add its origin in Vencord's CSP settings (where available) and reload.
- **Relay URL restart:** Changing Relay URL requires a Discord restart so the startup CSP list includes the new origin.
- **No relay session without a host:** Viewers only join once the streamer's plugin creates a session. A viewer watching before the host's LookHere is ready retries briefly and then shows a message.
- **Read-only viewers and codes:** Existing viewers keep their connection when access changes, but pointers are cleared and permissions update. A viewer who enters a code gets a new token; the old read-only token's placeholder viewer can remain in the host's viewer list until its 15-second grace timer expires.
- **Host self-view:** If Discord hides your own stream preview, in-Discord pointers cannot be drawn on it. The desktop overlay still shows pointers if enabled.
- **Screen resolution changes:** The desktop overlay follows window or monitor bounds every 350 ms. Very fast window drags can lag slightly.
- **No persistent state:** Relay restarts, Render deploys and free-tier sleep drop sessions. Clients recover, but invite codes and host control changes reset to the host's saved defaults for a new session.
- **HTTP only for local relay:** Use HTTPS/WSS (Render provides this) for remote relays. Tokens travel in the WebSocket auth message and HTTP join/create bodies, so do not use plain HTTP across the internet.

---

## License

LookHere is released under the MIT License. See [LICENSE](LICENSE).

Vencord itself is licensed under GPL-3.0-or-later. This repository does not include Vencord source code. LookHere is a separate userplugin that runs inside a Vencord build.
