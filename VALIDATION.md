# LookHere validation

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
2. Share a monitor, a moving app and a borderless game. Confirm mouse and keyboard input pass through, capture exclusion works, names remain distinct, and closing Discord stops the overlay. Check the manual region fallback and display changes.
3. Test sleep/resume, a genuine Render cold start and loss of network connectivity. Verify session recovery and permission changes.
4. Check first install and Windows uninstall registration on a clean machine, an upgrade from a prior public installer, and a future newer GitHub release. The isolated tests exercise the installer, update and rollback mechanisms without changing a live Discord installation.
