LookHere 0.3.0 for Windows x64

LookHere now works without Vencord. The launcher, the desktop overlay and the relay can share and show pointers on Discord streams with the official Discord client only.

Standalone highlights:
- New Standalone tab in the launcher. Sign in with Discord, join a voice channel and start a stream (Go Live). LookHere finds your voice lobby, shares your stream and lets you watch other live streams in the same channel. Automatic lobby switching and disconnection follow your voice channel and streams.
- Lobby codes work without Discord sign-in: the host shares a 16-character code (for example ABCD-EFGH-JKLM-NPQR) and viewers enter it to watch. The host can clear pointers and require the invite code to point.
- One desktop overlay process draws host and viewer pointers together, so you can share and watch at the same time. Pointers are click-through, never take focus and are excluded from your own screen capture. Stream aspect is shared so pointers fit letterboxed videos. Aspect fit needs relay 0.3.0.
- Share area: whole monitor, a chosen window or a custom region. Watch area: whole monitor or a custom region around the Discord stream video. Pointing in standalone only works while Discord is the active window.
- Discord OAuth2 sign-in uses Authorization Code with PKCE in your browser and a loopback callback on 127.0.0.1:47800. No client secret is stored. Tokens are protected with Windows DPAPI and are sent only to the official relay over HTTPS.
- The Vencord plugin stays optional and compatible. When the plugin is active, automatic standalone lobbies pause to avoid double pointers; manual controls still work. Standalone hosts and plugin viewers in the same voice channel match through the same lobby key.
- Relay 0.3.0 adds /api/discord/config, /api/discord/lobby and stream aspect sharing. The official relay is still 0.1.0 at the time of this release. Automatic Discord sign-in lobbies, automatic lobby switching and aspect fit do not work until the relay is updated to 0.3.0 with DISCORD_CLIENT_ID and DISCORD_BOT_TOKEN set and http://127.0.0.1:47800/callback registered in the Discord Developer Portal. Manual lobby codes and basic sharing work now on relay 0.1.0; without the 0.3.0 relay, viewer pointers use the whole watch area.

Limits: Discord's official APIs do not show another user's stream capture source, so the standalone host picks the share area explicitly. DMs and group calls are not visible to the bot; use lobby codes there. Discord's stream resolution and layout must match the chosen share and watch areas; reselect the region if pointers are offset. Live Discord sign-in with a real bot and two-PC pointer placement are not verified yet. Windows builds are unsigned.

Open LookHere -> Standalone to use this version. Existing installations can use Updates. New users can run LookHere-Setup.exe.
