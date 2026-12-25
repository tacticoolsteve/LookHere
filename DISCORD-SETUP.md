# Discord and Render setup for LookHere 0.6.10

The existing web service runs the HTTP relay, WebSocket relay and one bot Gateway connection in a single Node process. Discord handles all media. LookHere uses voice state events without connecting to audio. No worker, database or new web service is required.

## 1. Prepare Discord

1. Open [the LookHere application](https://discord.com/developers/applications/1584265836531679425) in the Developer Portal. Under **Bot**, reset the previously exposed token before production use. Resetting invalidates the old token. Copy the replacement directly into the existing Render service's secret field. Never paste it into chat, source files, builds, screenshots or logs.
2. Under **OAuth2**, enable **Public Client** and add this exact redirect, including HTTP and path, with no trailing slash.

   `http://127.0.0.1:47800/callback`

   Save changes. The Windows launcher listens on loopback during sign-in. It uses authorization code, state, PKCE S256 and the single OAuth scope `identify`. The launcher protects the user's OAuth tokens with Windows DPAPI. Only the short-lived OAuth access token is sent to the relay for verification. While Discord refuses to answer the relay, the launcher opens a connection to discord.com for it. The relay runs the check over that connection with its own encryption and verifies Discord's certificate. The application secret and bot token never go to the launcher. Render needs neither `DISCORD_REDIRECT_URI` nor `DISCORD_CLIENT_SECRET`. Leave the existing secret untouched if another integration uses it.
3. Enable **Guild Install** under Installation. Leave **Requires OAuth2 Code Grant** off for the bot invite. Leave all three privileged Gateway toggles off. The code requests `GUILDS` (1) and `GUILD_VOICE_STATES` (128), total 129. Public Client and Public Bot are independent settings. A private bot can be installed by its owner.
4. A server manager with installation rights can use [Invite LookHere](https://discord.com/oauth2/authorize?client_id=1584265836531679425&scope=bot&permissions=1024&integration_type=0). The installation requests the `bot` scope and View Channels (1024). Check channel and category overrides for each intended voice channel. No administrator, connect, speak, message or privileged member permission is needed. Restrict the bot role to intended channels. Discord controls which voice events arrive. The relay checks actual voice membership for automatic streams.

## 2. Update the existing Render service after deployment approval

Check active sessions on /health and schedule a quiet window. Deploys disconnect WebSockets and reset memory. Changing environment values or the tracked branch may trigger a deploy. Use Save only where available until ready. Edit **lookhere-relay** in place. Do not create a second Blueprint or worker.

| Render field | Value |
| --- | --- |
| Service | lookhere-relay |
| Repository | https://github.com/tacticoolsteve/LookHere |
| Branch | codex/standalone-040 |
| Runtime / plan | Node / Free, one instance |
| Root Directory | server |
| Build Command | npm ci && npm run build |
| Start Command | npm start |
| Health Check Path | /health |
| Auto-Deploy | Off |
| NODE_VERSION | 22 |
| HOST | 0.0.0.0 |
| PORT | Provided by Render, leave unset |
| TRUST_PROXY | 1 |
| DISCORD_CLIENT_ID | 1584265836531679425 |
| DISCORD_BOT_TOKEN | Paste the newly reset token privately |
| DISCORD_CLIENT_SECRET | Unused |
| DISCORD_REDIRECT_URI | Unused, leave unset |

After approval, use **Manual Deploy → Deploy latest commit** on that branch. Confirm the commit matches the reviewed tag. The service URL stays https://lookhere-relay.onrender.com/. The existing render.yaml mirrors the single-service settings. The start command runs node dist/src/index.js. Example log lines follow. Port and order can vary.

```text
[lookhere] discord gateway connecting
[lookhere] Discord lobby matching enabled
[lookhere] relay listening on http://0.0.0.0:10000 (health: /health)
[lookhere] discord gateway ready
```

## 3. Check status and monitoring

- [Health](https://lookhere-relay.onrender.com/health) should return HTTP 200 with status ok, version 0.6.9 or later, configured true and botReady true. This remains available for manual lobbies during bot outages.
- `Discord cannot confirm sign-ins right now: HTTP 429, asks to wait 2366 s` in the Render log means that Discord blocks the address the relay shares with other Render customers. A restart does not help. LookHere 0.6.10 and newer keep working, older versions show Reconnecting until the wait is over. The log says when Discord confirms sign-ins again.
- [Readiness](https://lookhere-relay.onrender.com/ready) returns 503 when the configured bot is disconnected. Manual-only deployments return 200 with configured false. Check both flags. Gateway READY can precede initial guild snapshots.
- [Public Discord configuration](https://lookhere-relay.onrender.com/api/discord/config) should show clientId 1584265836531679425 and both flags true. Confirm the bot is online in the server member list. It remains outside the call.
- In UptimeRobot add an HTTP(s) GET monitor for https://lookhere-relay.onrender.com/health at a five-minute interval. Optionally monitor https://lookhere-relay.onrender.com/ready separately for bot interruptions. Avoid using /ready as the Render health check because restarting a working manual relay during Discord outages interrupts users.
- Render Free can sleep or restart. Monitoring provides no uptime guarantee. Check workspace usage and keep paid upgrades disabled. Running streams stay connected for up to a minute while the bot reconnects to Discord. Automatic clients retry, renew voice access and rejoin from fresh bot state. Manual hosts should keep the launcher open. If a code stops working after a restart, create and share a new one.

## 4. Test with friends

1. Update the launcher and overlay on both PCs to 0.6.10, then open Standalone. If using Vencord, disable the LookHere plugin for this test. Keep automatic matching enabled.
2. Sign in from both machines and enter the same server voice channel. Confirm the account, relay, bot and channel indicators. Have A go live and select the monitor, visible window including its frame, or exact captured region. B opens A's stream in Discord and marks the picture area. Allow a few five-second polls.
3. Hold Left Shift and click at center and corners. Check the bars ignore input and clicks pass through. Repeat on a second monitor at 125% or 150%, fullscreen, windowed, after resizing and with a different aspect ratio. Reselect a custom video region when the Discord layout moves. Confirm the pointer is absent from the outgoing video.
4. Start B's stream too. Each user should see one viewer and be able to point at the other's stream. Move B alone to another channel. The old stream must stop accepting input. Move A to B and verify matching resumes. Stop Go Live and leave voice.
5. Test a DM or group call using **Share With Lobby Code** and **Watch With Code**. Keep the 16-character code private. A separate invite code can restrict pointing. Test the same flow signed out. Manual lobbies and legacy plugin rooms do not verify Discord membership.

## Troubleshooting

| Symptom | Action |
| --- | --- |
| Old version or routes return 404 | Check the deployed branch, root and build log. Publishing a GitHub release does not update Render. |
| configured false | Verify both Discord variables on this service and restart after saving. |
| Gateway 4004 | Reset the bot token, replace the secret and restart. Check that client ID and bot are from the same app. |
| Gateway 4013 or 4014 | Check the deployed intents are 129. Correct configuration and restart. Fatal configuration errors stop retries. |
| Sign-in fails | Check Public Client, the exact loopback URI and port 47800. Sign out and retry. Check that the browser opens on the same PC. |
| No automatic match or HTTP 426 | Update both clients and the relay, check the bot installation, channel permissions, Go Live and plugin status. Use codes for DMs. |
| Pointer seems offset | Match the host's capture frame and viewer's video region. Reselect after layout changes. Try borderless mode for exclusive fullscreen. |
| Render sleeps or Discord disconnects | Allow a cold start and Gateway synchronization. If the relay is healthy, use manual codes during bot downtime. For rollback redeploy the previous known good commit on the same service. |

References include [Discord OAuth2](https://docs.discord.com/developers/topics/oauth2), [Gateway](https://docs.discord.com/developers/events/gateway), [permissions](https://docs.discord.com/developers/topics/permissions) and [Render Free limits](https://render.com/docs/free).
