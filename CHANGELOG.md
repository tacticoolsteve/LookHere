# Changelog

## 0.6.11

- LookHere now finds the monitor that shows Discord by itself, and follows when you move Discord to another one. You no longer have to choose it. Everyone starts with Automatic after the update. You can still limit LookHere to one monitor under Streams.
- Watch Area is gone, including Discord Focus and Custom Region. Only Monitor is left. Finding the video needs Discord set to English.
- Share Area is now one list, You Share, with your monitors and A Window. Custom Region is gone there too. If you used it, LookHere now shares the monitor you had chosen, so check the setting once.

## 0.6.10

- LookHere now watches everyone who streams in your voice channel by itself. You no longer have to open LookHere and click Watch. Enlarge a stream in Discord and point. This works for friends who start streaming later, too.
- Remove still takes a friend off, and Stop All takes off everyone. They stay off while you are in that voice channel, also after a restart of LookHere, until you click Watch or Watch Again. LookHere forgets this 30 minutes after you leave the channel, or two minutes with Custom Region.
- With Custom Region, LookHere watches by itself only while exactly one friend streams, because a fixed region cannot tell whose video it shows.
- Start LookHere With Windows now shows what Windows will really do. It used to look switched on even if LookHere was switched off in Task Manager or its program had been moved. Turning it on also turns it on in Windows, and LookHere corrects the entry after it was moved.
- If a new version does not start after an update, LookHere now reliably returns to the previous one. This could fail while Windows still held the new file.
- When Windows starts LookHere, it goes straight to the system tray. It used to open its window for a moment and waited until that was drawn.

## 0.6.9

- Fixed LookHere staying on Reconnecting, sometimes for more than half an hour, while Retry only showed Relay online for a moment. Discord refuses to answer the relay at times, because the relay's hosting provider shares its internet addresses with other customers. The relay then could not find out who you are and who is in your voice channel. It now asks Discord through LookHere on your own PC when that happens. The relay encrypts the request itself and verifies that Discord answers it, so nobody on the way can read or change it.
- If Discord does not answer there either, LookHere now says so. It used to blame the relay.

## 0.6.8

- Fixed calls in which only one of you could point. When the relay restarted or ended your stream, LookHere kept asking for the old one. Friends could not point at your screen again until you restarted LookHere, while you could still point at theirs. LookHere now starts a new stream by itself.
- LookHere remembers which friends you watch when the relay, the Discord bot, your internet or their stream is interrupted, and when LookHere restarts. You can point again without clicking Watch. The choice ends when you stop watching, change voice channels or none of them has streamed for 30 minutes, or two minutes with Custom Region.
- Sharing and watching stay connected while the Discord bot reconnects. This used to disconnect everyone in the call.
- Moving, resizing or hiding the Discord video, changing options and switching streams no longer restart the overlay, so pointers in the other direction keep working. A briefly undetected video no longer interrupts pointing.
- Invite codes survive interruptions, for you and for friends who already entered one.
- After a crash or a lost connection, LookHere takes your stream back within seconds. The old connection could block it for more than a minute, or for as long as Render kept it open.
- A friend who stops watching disappears from your list within 15 seconds, often sooner. It used to take 20.
- Stop Sharing stays in effect after a connection loss.
- Finding the Discord video takes much less work for Discord.
- Automatic updates wait until you finish sharing and watching.
- A temporary error at Discord no longer signs you out. LookHere starts with default settings if its settings file is damaged.

## 0.6.7

- LookHere now renews viewer access after a stream disappears and returns. Switching streams and reconnecting request fresh access. Joining by lobby code in Whole Monitor mode keeps the selected video even when automatic voice discovery is on. Stream status distinguishes waiting for a host from refreshing access.

## 0.6.6

- Drawing now blends colors along one continuous line. Joins keep the same brightness as the rest of the stroke while fading. Starting a turn leaves earlier ink in place. The viewer draws the cursor and ink together, and both overlays keep their position steady as a stroke grows.

## 0.6.5

- Fast strokes now keep sharp turns and join color changes with rounded edges. Local drawing samples movement between network updates. The overlay reuses its Windows drawing surface and skips the wide glow on fast sweeps.

## 0.6.4

- Choose Rainbow under Settings > Cursor Color for a soft five-second color cycle. Pings keep their starting color and drawings leave multicolor trails. Older versions see lavender.
- LookHere now monitors the incoming overlay separately from watching, retries stalled connections and recovers from repeated rendering failures. Drawing reuses temporary buffers.

## 0.6.3

- Record a keyboard key or mouse button for Hold To Point, Ping and Draw in Settings. Use separate bindings or share one button for Ping and Draw. Turn on Ping And Draw Without Holding Point to use either action on its own.

## 0.6.2

- Watch A Stream and Incoming Pointers now show the same Discord name in voice channels. LookHere uses the server nickname when available, then the global display name, then the username. Hover over a stream name to see the account handle.
- LookHere reuses session keys and checks for departed streamers when the roster changes, reducing repeated work while watching or sharing.

## 0.6.1

- Draw each stroke as one smooth curve instead of separate rounded line segments. Circles and corners look clean, with no dots or beads at joints.

## 0.6.0

- Draw temporary cursor trails by holding the middle mouse button while pointing. Strokes use your cursor color and fade over about three seconds.
- Add **Enable Drawing** to pointer settings, with dynamic hotkey instructions on Streams and Settings.
- Rework the Updates card: Check For Updates on the left, confirmed version on the right, and Update Now when an update is ready.
- Apply consistent Title Case to headings, buttons and setting labels.

## 0.5.4

- Fix duplicate incoming viewers when switching streams or reconnecting.

## 0.5.3

- Choose a persistent cursor color shared with the streamer.

## 0.5.2

- Show Save Changes only for unsaved pointer preferences.

## 0.5.1

- Honor automatic updates when reopening LookHere, enabling the setting and checking manually. Retry a failed background network check once.

## 0.5.0

- Select multiple friends in Whole Monitor mode and switch by enlarging their Discord video.
- Show a local ping ripple on middle-click.

## 0.4.3

- Refresh Streams, add avatars and incoming viewers, brand Windows icons, and use middle-click to ping.

## 0.4.2

- Refresh sidebar navigation and scrollbars. Add four themes and six accent colors in Settings.

## 0.4.1

- Simplify navigation, version display, update controls and settings.
- Use the monitor icon for Streams.

## 0.4.0

- Open directly to Streams and configure pointing in Settings.
- Wait for the video and host before joining. Recover stalled viewer connections and offer Reconnect.
- Bundle the overlay into LookHere.exe for one install and update.
- Retire the Discord plugin and retain managed integration removal in Settings.

## 0.3.3 preview

- Default to Whole monitor with explicit stream selection. Ignore an old saved target and avoid switching to another user when a streamer leaves.
- Use the enlarged Discord video rectangle on the selected monitor, including when sidebars and thumbnails are present. Use Custom region for unsupported layouts.
- Filter unverified accounts, add a lobby refresh button and limit standalone coordinates and pings to the host and host overlay on the updated relay.


## 0.3.2 preview

- Follow the largest Discord stream on any monitor using Windows accessibility labels. Match the focused tile to the streamer's verified Discord username when the updated relay is running.
- Keep the high-contrast ring visible while holding Shift. Use the current cursor location for pings.
- Preserve the selected stream during retries and update the home status without rebuilding the page.
- Keep whole-monitor, region and manual code options. Focus mode expects English call tile labels and an enlarged video.

## 0.3.1 - Standalone lobby access and simultaneous streams

- The overlay owns the viewer connection and reports status to the launcher. Sharing and watching can run together without replacing the viewer socket.
- Discord sign-in keeps PKCE and DPAPI. The relay checks application, scope and expiry, then issues separate single-use voice grants valid for 15 seconds. A 30-second membership lease refreshes through lobby polls. Channel changes, stopped streams and bot outages revoke access.
- Gateway heartbeat monitoring, session resume, fresh guild snapshots, relay retry and separate health and readiness routes support a single Render Free service.
- Added launcher connection indicators and Discord window hit testing. Tested host and viewer layers, negative monitor coordinates, aspect fitting, channel changes and relay restart.
- Update both standalone clients and the relay for automatic rooms. Version 0.3.0 lacks voice grants. Manual codes and optional plugin rooms remain available separately. See [setup](DISCORD-SETUP.md).

## 0.3.0 - Standalone Discord companion

### Added
- Standalone launcher flow that does not require Vencord: Discord OAuth2 sign-in (Authorization Code + PKCE S256, loopback redirect `http://127.0.0.1:47800/callback`, no client secret), voice lobby detection and automatic lobby sharing/watching.
- Manual lobby codes in `XXXX-XXXX-XXXX-XXXX` form as a fallback. They work without Discord sign-in and also on older relays.
- Viewer layer in the desktop overlay process: draws other viewers' pointers over a watched stream area, sends pointers, pings and a self ring, checks the hold-to-point hotkey through `GetAsyncKeyState`, and gates pointing to the Discord foreground window.
- Combined host + viewer overlay payload so one overlay process supports sharing and watching at the same time.
- Stream aspect sharing: host sends `meta` with its share area aspect; relay adds `aspect` to `ready` messages; the viewer layer fits letterboxed video (`Area.FitContent`).
- Relay endpoints `GET /api/discord/config` and `POST /api/discord/lobby` (Bearer OAuth token, verified against Discord `/users/@me` with a short cache, never stored or logged).
- Relay Discord bot integration: gateway intents `GUILDS | GUILD_VOICE_STATES`, voice channel and live stream directory, lobby lookup per Discord user (`DISCORD_CLIENT_ID`, `DISCORD_BOT_TOKEN` environment variables).
- Launcher Standalone tab: account sign in/out, lobby status, automatic lobby toggle, share area (monitor, window picker, custom region), invite-only pointing, viewer list and pointer count, live stream list with Watch / Next stream, manual lobby code entry, invite code unlock, watch area, overlay install shortcut.
- Window picker and window frame queries for standalone share areas.

### Changed
- Launcher pages are now Home, Standalone, Plugin, Overlay, Updates and Settings. The plugin page is optional.
- Overlay page saves without closing Discord when the Vencord plugin is not active, and standalone pointers pick up the new options right away.
- Relay service version is 0.3.0; protocol version stays 1 for backward compatibility.
- Automatic standalone lobbies pause while the Vencord plugin is active to avoid double pointers. Manual controls still work.

### Fixed
- Overlay page save no longer requires closing Discord for standalone-only users.
- Kept the 0.2.2 overlay frame alignment fix and the launcher update/rollback behavior.

### Known limits
- Discord's official APIs do not expose the capture source of another user's stream. Standalone hosts choose the share area explicitly and viewers choose the watch area; pointers align when both match the Discord stream layout.
- The bot only sees guild voice channels it can view. DMs and group calls need lobby codes.
- The viewer overlay only sends pointers while Discord is the active window.
- Automatic lobbies need relay 0.3.0 deployed with a Discord application. The live relay version is reported by `/health`.

## 0.2.2
- Overlay aligns pointers to the visible window frame of shared windows (title bar and borders included).
- Launcher closes and restarts Discord automatically for plugin, overlay and setup changes.
- Launcher update checks and rollback hardening; manifest notes read as UTF-8 text.

## 0.2.1
- Window frame alignment and bootstrap fixes.

## 0.2.0
- First public launcher, installer, updater, desktop overlay with capture exclusion and Vencord plugin.

## 0.1.0
- Initial relay, Vencord plugin and overlay prototype.
