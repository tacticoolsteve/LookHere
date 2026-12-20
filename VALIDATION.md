# LookHere 0.2.0 validation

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
