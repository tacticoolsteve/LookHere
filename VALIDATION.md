# LookHere validation

## 0.6.11 on Windows x64

- `npm test`: 47 relay tests pass. The relay itself did not change.
- `npm run test:standalone`: passes. `scripts/test-recovery.mjs` has a new scenario, 19 in total. The video moves far outside the main monitor and pointing continues without reconnecting. With one monitor chosen, pointing pauses while the video is elsewhere and returns with Automatic. The lobby test starts with settings from an older version that used Discord Focus and Custom Region.
- `npm run test:windows`: 119 checks pass, one of them new for the monitor choice.
- `scripts/package.ps1 -TestSetup`: passes.
- Not verified: dragging a real Discord window between monitors during a call, and a real call between two PCs. The tests simulate the video's position.

## 0.6.10 on Windows x64

- `npm test`: 47 relay tests pass. The relay itself did not change.
- `npm run test:standalone`: passes. In all 18 scenarios of `scripts/test-recovery.mjs`, two people point at each other without clicking Watch. Two scenarios are new. A removed friend stays removed through a new stream and a restart until Watch is clicked. Stop Watching holds until Watch Again or another channel.
- `npm run test:windows`: 118 checks pass. New ones cover the startup entry, also when it is switched off in Windows or its program was moved, and a rollback while a file is still in use.
- An isolated copy, started with `--startup` like Windows does, showed no window for 6 seconds and was at work. Opening LookHere again showed the window. Exiting without ever opening the window ended the program.
- `scripts/package.ps1 -TestSetup`: passes. An isolated copy of `scripts/test-updater.ps1` failed in one of four runs, because the previous version could not be restored while Windows still held the failed one. With the fix it passes in 12 of 12 runs.
- Not verified: a real Windows sign-in, a real Discord call between two PCs, and video detection in a live Discord window.

## 0.6.9 on Windows x64

- On December 22, 2026 the public relay answered every lobby request with `discord_unavailable`, also after restarts. With the new log it showed why: Discord answered the sign-in check with HTTP 429 and asked the relay to wait 2,366 seconds. That was the first check of a freshly started relay. The same request from a home connection got an answer at once. Render states that its outgoing addresses are shared by other services in the region.
- During that block, the updated relay still got no answer by itself. Through the app's own code on a home PC, Discord answered the check within 0.8 seconds, three times out of three. The sign-in was made up, so a rejection was the correct answer.
- `npm test`: 47 relay tests pass on Node 22, 24 and 26. New tests use a stand-in for Discord with its own certificate. They cover a blocked relay, rejected sign-ins, an app that answers in Discord's place, the renewal of an old check, misuse of the new connection, and the wait that Discord asks for.
- `npm run test:standalone`: passes. `scripts/test-recovery.mjs` has two new scenarios, 16 in total. In the first, Discord blocks the relay from the start, and two people share and point as usual, also after a relay restart. In the second, Discord confirms nobody for a while. LookHere says so, and both return without a click.
- `npm run test:windows` and `scripts/package.ps1 -TestSetup`: pass.
- Not verified: a real Discord call between two PCs, and video detection in a live Discord window.

## 0.6.8 on Windows x64

- Render's network answers WebSocket pings itself, does not pass on the relay's close codes, and reports a lost connection only after 20 seconds. When an app says goodbye, the relay notices that when it next sends something. This was measured on the public relay on December 22, 2026. It explains why one direction stayed dead: LookHere waited for a close code that never arrived. The same endless retry was then seen in the logs of a running 0.6.7 app. App and relay now use ordinary messages for both purposes.
- `npm test`: 40 relay tests pass on Node 22, 24 and 26. New tests cover the reason for a disconnect as a message, computers that are gone although their network answers pings, streams held while the Discord bot reconnects, a verified owner replacing a dead session, a reused invite code, viewers kept after a burst of messages, sign-in checks during a Discord outage, and a stopping relay that apps still hold spare connections to.
- `npm run test:standalone`: passes. The new `scripts/test-recovery.mjs` runs two people with the real app logic, overlay, relay and bot client against stand-ins for Discord, through a connection that behaves like Render's. It has 14 scenarios. Both people keep sharing and pointing without a click after a missed, moved or hidden video, a bot reconnect, an empty relay answer, a relay restart or crash, a restarted stream, 25 seconds without internet, a crashed app and a reopened app. Stop Sharing stays in effect, a friend who stops watching leaves the list, and leaving the call still disconnects. Six of the scenarios fail on that connection without the new messages.
- 0.6.7 failed nine of the ten scenarios that existed when it was measured. The failures included the one-sided state people reported: a friend could still point while your own choice to watch was gone.
- With the previous relay, the 0.6.8 app passes eight of nine scenarios adapted to it, so app and relay can be updated in either order. The ninth, a computer that disappears and comes back, needs the new relay.
- `npm run test:windows`: passes, with new checks for sign-in during Discord errors, a busy sign-in file, damaged settings and overlay layers.
- `scripts/package.ps1 -TestSetup`: passes. GitHub's build now also lets the published version update itself to the new build and tests a damaged and a failing update.
- Finding the video in a private, headless Edge page with Discord's labels: a check takes about 0.5 ms instead of 150 ms, and a moved or switched stream is noticed within about 0.3 seconds.
- On the public relay after the update to 0.6.8, the reason for a disconnect reaches an app within 0.1 seconds of its sign-in. The released app kept sharing and watching connections for 105 seconds, and a connection that did not answer the relay's checks was dropped.
- Not verified: a real Discord call between two PCs, and video detection in a live Discord window.

## 0.6.6 on Windows x64

Added raster checks for uniform brightness across rainbow joins at three ages, unchanged pixels before the first turn, and stable overlay placement when the stroke stays inside the allocated surface. The existing zigzag centerline and connected squiggle checks also pass.

The same 180-point local diagnostic runs as 0.6.5 measured 18.02% of one core and 88.27 MiB while drawing with --wiggle, and 9.72% and 88.09 MiB with --zigzag. Both received all 180 frames. These are single synthetic runs. CPU readings vary with system load. The tests do not establish how smooth live Discord streaming feels on another PC.

## 0.6.5 on Windows x64

Run the local benchmark described below with --wiggle or --zigzag after the executable path. Each mode sends 180 rainbow points at a nominal 32 ms interval. These are single runs with the same script and local relay. CPU is a percentage of one core during drawing. Memory is the overlay working set at the end of drawing.

| Motion | 0.6.4 CPU | 0.6.5 CPU | 0.6.4 MiB | 0.6.5 MiB | Received frames | JSON bytes |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Fast squiggle | 93.29% | 42.28% | 83.37 | 84.68 | 180 | 11818 |
| Sharp zigzag | 89.27% | 37.35% | 85.10 | 86.88 | 180 | 11079 |

The Windows tests sample the zigzag centerline at four fade ages and check pixel connectivity along a separate 80-point squiggle. The benchmark counts relay frames at the host socket. It does not measure displayed frame times or real Discord latency.

## 0.6.1 on Windows x64

- Stroke rendering now uses one centripetal Catmull-Rom curve per stroke, sampled along each input segment and drawn in 16 fade bands as continuous paths with flat joins. The per-segment round caps and single-point dots are gone.
- `npm run test:windows`: passes, including four new pixel tests: a single drawing point leaves no dot, joints in a multi-point line keep the same opacity with no darker beads, sparse circle points draw a curved arc instead of straight chords, and older parts of a stroke fade before newer parts. Existing drawing, tap-versus-hold, payload, update card, overlay and geometry tests pass.
- `npm --prefix server test`: 24/24 pass. `npm run test:standalone`: passes. `scripts/package.ps1 -TestSetup`: passes, including the isolated installer fixture and file digests for manifest 0.6.1. Release builds have 0 warnings.
- A rendered sample (a fading circle and a curved stroke) was inspected as a PNG: smooth curves, rounded newest tip, gradual fade, no visible dots or band edges.
- Three benchmark runs on 0.6.1: median idle CPU 0%, idle working set 53.57 MiB, moving pointer CPU 9.56%, drawing CPU 29.81% (runs 10.13%, 29.81%, 34.58%), fade tail 23.21% (0%, 23.22%, 23.21%), drawing working set 71.51 MiB. Pointer traffic is unchanged (5,345 bytes, 125 frames); drawing traffic is 4,915 bytes, 75 frames. CPU readings vary widely with machine load, so treat CPU figures as indicative.
- Relay protocol version stays 1. The 0.6.1 relay has no protocol changes.
- Not verified: live drawing on a real Discord stream from two PCs. Visual check used a synthetic offline image.

## 0.6.0 on Windows x64

### Automated checks run

- `npm --prefix server test`: 24 relay tests pass. New tests cover drawing relay to host, overlay, other viewers and the local echo, rejection of duplicate points, closed and host-only routing, Clear Pointers, permission denial, invite-code protected access, pointer upload limits, disconnect cleanup, automatic expiry of points after the fade window, and sustained drawing rates under the flood limit.
- `npm run test:windows`: passes, including new assertions for the default-on drawing payload, `DisplayHotkey`, `InstructionText` (enabled and disabled), all Update card states (idle, checking, confirmed update, no update), `DrawingState` fade, expiry, per-viewer removal, Clear, point and memory bounds, and the `DrawPress` tap-versus-hold state machine (short tap pings, hold starts one stroke, release stops without a ping, disabled drawing pings on press, hotkey loss stops drawing). Existing overlay, frame, geometry, DPAPI, lobby and payload tests pass.
- `npm run test:standalone`: passes. Two real Debug overlay processes and the launcher state machine ran on loopback with three simulated clients sharing and watching across channel switches and a relay restart.
- `scripts/package.ps1 -TestSetup`: built overlay, launcher publish, bundle, manifest (0.6.0), portable ZIP, installer and checksums; the isolated Inno Setup fixture passed setup and installed file digest checks.
- `dotnet build desktop/LookHere.csproj -c Release` and `dotnet build overlay/LookHereOverlay/LookHereOverlay.csproj -c Release`: 0 warnings.

### Local benchmark against 0.5.4

One Windows PC, loopback relay, one host socket, one viewer socket and one native overlay. The script samples process CPU time and working set with PowerShell. CPU is a percentage of **one core**. Idle lasts about three seconds. Pointer movement is 125 positions at 38 ms intervals. Drawing is 75 stroke frames at 32 ms intervals, followed by a 1.2 s fade window. Three alternating runs of each version were made; the table shows medians. CPU readings varied widely between runs (0.6.0 drawing CPU was 11.52%, 12.41% and 42.84%), so these are indicative only.

| Metric | 0.5.4 median | 0.6.0 median |
| --- | ---: | ---: |
| Idle CPU | 0% sampled | 0% sampled |
| Moving pointer CPU | 9.29% | 4.90% |
| Drawing CPU | 0.45% (drawing ignored) | 12.41% |
| Fade tail CPU | 0% | 19.95% |
| Idle working set | 53.41 MiB | 53.50 MiB |
| Moving pointer working set | 66.80 MiB | 66.82 MiB |
| Drawing working set | 59.36 MiB | 69.66 MiB |
| Pointer JSON received at host | 5,345 bytes | 5,345 bytes |
| Drawing JSON received at host | 4,915 bytes (old overlay ignores it) | 4,915 bytes |
| Local relay median | 0.334 ms | 0.309 ms |
| Local relay p95 | 0.549 ms | 0.505 ms |

Relay traffic for pointers and pings is unchanged. Drawing reuses the pointer frame, so a stroke sends at most one message per input tick and stays inside the existing socket rate limit. Idle CPU and memory are unchanged. Active drawing adds animation CPU and a few MiB of working set while strokes fade. Pointer-CPU differences between runs are within normal noise. Viewers connected to a relay older than 0.6.0 keep plain pointing because the relay does not announce drawing; a receiver with Enable Drawing off still sees other viewers' pointers move during strokes.

### Not verified here

1. **Live drawing on a real Discord stream.** Headless automated tests cover relay routing, bounds and state cleanup; no interactive two-PC session was run. Check stroke alignment, cursor color match, fade order, simultaneous viewers, rapid stream switching, disconnect cleanup and tap-versus-hold on real streams.
2. **Live Discord sign-in, bot and automatic discovery.** Simulated OAuth, Gateway and directory responses pass. A real browser consent, production bot token and two real Discord clients were not available here.
3. **Production relay deployment.** The public relay at https://lookhere-relay.onrender.com/health reports 0.5.4 until Render deploys the 0.6.0 branch. Drawing needs relay 0.6.0; older relays ignore the drawing message, so pointing and pinging keep working.
4. **Update card in a running window.** All states are unit-tested. A live update check from a newer GitHub release was not run because 0.6.0 is the release being published.
5. **Installer from a live install.** The normal installer was built with its launcher mutex; only the isolated fixture was executed here.

## 0.3.1 on Windows x64

- npm test passed 21 relay and 24 plugin tests plus the stream menu fixture. OAuth responses and Discord Gateway events were simulated, including a missing heartbeat ACK, session resume and replay. Membership tests cover role isolation, replay, wrong channels, revocation and bot downtime.
- npm run test:standalone used the real launcher state machine and two Debug overlay processes on loopback with a simulated Discord directory. Both users shared and watched, switched voice channels and recovered after the relay restarted. A separate overlay test checked the status pipe, permission updates and shutdown.
- npm run test:windows passed 45 assertions including isolated repair, uninstall, rollback, DPAPI and frame checks. The 96–192 DPI cases use calculated physical rectangles. npm run test:video passed Chromium at 150% scale.
- npm run package -- -TestSetup verifies an isolated Inno Setup installation and component digests. The test fixture uses a separate installation path and can run alongside an open launcher. Release installers still check the launcher mutex.
- Remaining checks require real Discord consent, a rotated production token, a deployed service, real Go Live streams, two PCs, mixed physical displays and a clean Windows installation. See [the checklist](DISCORD-SETUP.md). Version 0.3.0 remains on the manual protocol and cannot enter protected automatic rooms.

## 0.3.0 checks on Windows x64

### Automated checks run

- `npm --prefix server test`: 18 relay tests pass. New tests cover the host `meta` aspect broadcast and limits, `GET /api/discord/config`, `POST /api/discord/lobby` without Discord configuration, lobby lookup with a fake voice directory, voice state directory events, and `createDiscordIntegration` disabled cases.
- `npm run test:plugin`: plugin store, protocol, geometry and stream-menu patch tests pass with `LOOKHERE_VERSION = 0.3.0`.
- `npm run test:video`: Chromium video test passes (150% device scale, bars, resize, cover, two pointers, Shift, second document, cleanup).
- `npm run test:windows`: existing updater, installer rollback, Vencord CLI, overlay flag and frame tests pass, plus new standalone tests: discovery key matches the plugin formula (reference hashes computed with Node), manual lobby code format and validation, hotkey virtual keys, PKCE S256 RFC 7636 test vector and authorize URL, aspect fit / area JSON validation, window frame validation, DPAPI encryption at rest, DPAPI round trip, sign-out deletion, lobby JSON parsing and stream choice, viewer-only overlay payload, combined host+viewer payload and rejection of a viewer payload without a watch area.
- `./scripts/package.ps1` built plugin, overlay, launcher publish, bundle, manifest (0.3.0), portable ZIP, installer and SHA256SUMS. Manifest notes are 2.6 KB; component hashes match the assets; launcher and overlay report version 0.3.0.
- `dotnet build desktop/LookHere.csproj -c Release` and `dotnet build overlay/LookHereOverlay/LookHereOverlay.csproj -c Release`: 0 warnings.

### Not verified here (needs live services or hardware)

1. **Live Discord sign-in and bot.** No Discord application credentials were available. The OAuth2 PKCE flow was checked with a unit test and the loopback callback code was reviewed, but a real browser consent, token exchange, refresh and the gateway bot connection were not run. The redirect URI `http://127.0.0.1:47800/callback` must be registered in the Discord Developer Portal.
2. **Live automatic lobby matching.** The relay running at `https://lookhere-relay.onrender.com/health` still reports 0.1.0. Automatic lobbies need relay 0.3.0 deployed with `DISCORD_CLIENT_ID` and `DISCORD_BOT_TOKEN`. Manual lobby codes and basic sharing work against the 0.1.0 relay.
3. **Two-PC pointer placement in standalone mode.** One PC cannot show host and viewer views of the same Discord stream. Check center, corners, letterboxed and pillarboxed video, 125%/150% scale, ultrawide and mixed-DPI secondary monitors, Discord fullscreen and windowed stream views, window share mode and custom regions. Also confirm the pointer overlay does not appear in the stream you share.
4. **Simultaneous share and watch, lobby switching and disconnection.** With a second Discord account or PC: start and stop a stream, switch voice channels, watch two live streams and use Next stream, stop a stream while someone watches, switch the invite-only option while viewers are connected, and clear pointers.
5. **Overlay in installer and update flows from a live install.** `scripts/package.ps1 -TestSetup` could not run while the user's LookHere launcher was open (the installer fixture uses the same mutex). The packaged installer and portable ZIP were built, not installed here.
6. **Resource use.** No CPU/RAM/network benchmark was rerun for 0.3.0. The standalone loop polls the relay lobby every 5 s while signed in and the overlay only runs timers while pointers or pings are active, but this is not measured.

## 0.2.0 validation

## Automated checks on Windows x64

- `npm test` passed 13 relay tests and 24 plugin tests, plus the two-branch Discord stream-menu patch fixture. These cover cross-session token rejection, malformed and oversized messages, viewer and host reconnection, role and invite permissions, rate limits, geometry, hotkeys, pointer state and interpolation.
- `npm run test:video` exercised the plugin against canvas-backed HTML video in headless Chrome at 150% device scale. It covered letterbox and pillarbox rejection, cropping, resizing, Shift press and release, two remote cursors, switching to a second document and cleanup. Discord stores and the network sender were mocked.
- Vencord 1.15.22 built with the plugin. TypeScript checked its checkout with `--noEmit --skipLibCheck`.
- `./scripts/package.ps1 -TestSetup` compiled the installer and tested extraction and file hashes using a separate Inno build with shortcuts, launch and uninstall registration disabled. The normal installer was built with those features enabled.
- `npm run test:windows` ran the pinned Vencord installer against disposable Discord resources. It verified repair, migration, preservation of unrelated settings, restoration of the previous standard loader, custom build protection, removal, failed hash and file lock rollback. It also checked client bounds of a real moved/resized Windows form, negative origins, edge mapping and native overlay flags.
- `./scripts/test-updater.ps1` ran the separate updater in temporary folders with the packaged executable, interrupted staging and a replacement that could not signal startup. The latter two retained or restored the working launcher.
- `node scripts/smoke-relay.mjs --native` opened an invite-only session against the warm production relay running 0.1.0. It verified WSS delivery, disconnect hide, token reconnect, release and session end. The packaged overlay switched between an idle surface and a surface around the expected position in a 1200 × 900 custom rectangle. Two viewer-to-observer trips measured 71 ms each. This test uses a temporary session and synthetic data.

## Local benchmark

One Windows PC at 2560 × 1440, 125 synthetic movements at 38 ms intervals over loopback, one viewer and one native overlay. The script samples process CPU time and working set with PowerShell. CPU is a percentage of **one core**. The idle phase lasts about three seconds. These are single runs, not a capacity guarantee.

| Metric | 0.1.0 at 99447f2 | 0.2.0 development build |
| --- | ---: | ---: |
| Idle CPU | 0% sampled | 0% sampled |
| Moving CPU | 44.28% | 9.32% |
| Idle working set | 87.48 MiB | 59.90 MiB |
| Moving working set | 104.23 MiB | 72.84 MiB |
| Pointer JSON received at host | 5,345 bytes | 5,345 bytes |
| Host frames received | 125 | 125 |
| Local relay median | 0.274 ms | 0.267 ms |
| Local relay p95 | 0.498 ms | 0.440 ms |

Run `node scripts/benchmark.mjs path/to/LookHereOverlay.exe` after building the server. The test draws a synthetic pointer on the primary display. Use a framework-dependent Release build for each revision, adding `-p:DefineConstants=DEBUG` for the new overlay to permit the local socket. Never distribute that diagnostic build. The latency measurement ends at receipt by the host socket. It excludes display, interpolation and decode delays. Network counts exclude framing, TLS, keepalives and other clients. Widely separated pointers can require a much larger drawing surface.

## Manual checks still needed

1. Use two real Discord clients. Check the center, quarter points and four corners in windowed, maximized, fullscreen and popped-out calls. Confirm no input from the bars. Repeat on an ultrawide monitor and a secondary display with a different Windows scale.
2. Share a monitor, a moving app and a borderless game. Confirm mouse and keyboard input pass through, capture exclusion works, names remain distinct, and closing Discord stops the overlay. Check display changes and moving Discord between monitors.
3. Test sleep/resume, a genuine Render cold start and loss of network connectivity. Verify session recovery and permission changes.
4. Check first install and Windows uninstall registration on a clean machine, an upgrade from a prior public installer, and a future newer GitHub release. The isolated tests exercise the installer, update and rollback mechanisms without changing a live Discord installation.
