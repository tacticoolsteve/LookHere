LookHere 0.1.0 for Discord on Windows
=====================================

LookHere lets viewers point at things on a Discord stream.
Viewers hold a key and move the mouse. The streamer and other viewers
see a colored arrow with the viewer's name. LookHere never moves
anyone's mouse.

This package puts LookHere into a Vencord build (a Discord client mod)
and installs that build into Discord desktop for Windows.

What you need
-------------
- Windows 10 or 11 (64-bit).
- Discord desktop app. Vesktop and the browser version of Discord are
  not supported.
- The Relay URL from the person who sent you this package. The relay
  is a small server that passes pointers between you. Both people
  must use the same Relay URL.

Install
-------
1. Unzip the whole archive into a folder. For example:
   Documents\LookHere-0.1.0
   Do not run files from inside the zip.
2. Double-click "Install LookHere.cmd".
3. If Windows shows "Windows protected your PC", click "More info",
   then "Run anyway".
4. Wait for the black window to finish. It copies the files to
   %LOCALAPPDATA%\LookHere\Vencord, then patches Discord.
   If Discord is open, the installer closes it and starts it again.
   If Windows shows a second warning for VencordInstallerCli.exe,
   click "More info", then "Run anyway" again.
5. Start Discord. The installer turned on LookHere and set its Relay
   URL when this package includes "relay-url.txt".
   If LookHere is not on: open Settings > Vencord > Plugins, turn on
   LookHere, then put the Relay URL from the sender in
   Settings > Vencord > LookHere.
6. Close Discord fully (also from the tray icon) and start it again.
   LookHere needs this restart to allow the relay address.

Discord loads LookHere from %LOCALAPPDATA%\LookHere\Vencord.
Do not move or delete that folder while LookHere is installed.
Keep this package folder too. You need "Uninstall LookHere.cmd" from
it later.

If you already use Vencord, this package replaces it with this build
while installed. Other custom plugins are not included.

How to use LookHere
-------------------
Streamer:
1. Join a voice channel and start a stream.
2. Open the menu for your stream (right-click the stream preview).
   The LookHere section is at the top.
3. Use "Enable pointers", "Who can point", "Max pointers",
   "Copy invite code" and "Clear pointers". Picking an option closes
   the menu. Open it again to see the new values.
4. Turn on "Desktop overlay" to show pointers over the shared app or
   screen. This needs the optional overlay package.

Viewer:
1. Watch the stream in the same voice channel.
2. Move the mouse over the video and hold Left Shift. A small ring
   in your color appears around your cursor while pointing is active.
   Only you see this ring.
3. Your pointer appears for the other people.
4. Left-click while pointing to send a click ring.
5. Release Left Shift to hide your pointer.
6. If the streamer chose "Invite code only", type the code (like
   ABCD-EFGH) in the small box at the top-left of the video and
   click "Join".

You can change the keys in Settings > Vencord > LookHere.

Optional desktop overlay (Windows)
----------------------------------
The overlay shows pointers over the shared application window or
screen, outside the Discord window. It comes in a separate zip file:
LookHere-0.1.0-Overlay-win64.zip.
Unzip it, run "Install Overlay.cmd", then turn on "Desktop overlay"
in your stream menu. It is optional.

Uninstall
---------
Double-click "Uninstall LookHere.cmd" in this folder.
It removes Vencord and LookHere from Discord and restores normal
Discord. It also removes the overlay exe and the folder
%LOCALAPPDATA%\LookHere\Vencord.
If you already had Vencord before, install Vencord again from
https://vencord.dev after uninstalling.
If a Discord update already removed LookHere from Discord, this
still removes the remaining LookHere files.
Your Vencord settings stay in %APPDATA%\Vencord. You can delete that
folder yourself if you do not want them.

If something does not work
--------------------------
- "Discord desktop was not found": install Discord desktop for
  Windows first, then run "Install LookHere.cmd" again.
- Discord update: Discord updates can remove LookHere. Run
  "Install LookHere.cmd" again after the update.
- The LookHere menu is missing after changing Relay URL: close Discord
  fully and start it again.
- Connection error in the stream menu: check the Relay URL. The relay
  must be running. The streamer hosts the relay.
- Pointers do not appear: open the stream menu on the streamer's PC.
  "Live · 1 watching" or more means the viewer is connected. If it says
  "0 watching", the viewer is not connected: check that both PCs use
  the same Relay URL and that both restarted Discord after installing.
- "Pointers are paused/locked by the streamer" appears on the video:
  the streamer must allow pointing in the stream menu.
- The install window shows an error: read the red text. The window
  stays open until you press a key.

What is included
----------------
- A build of Vencord 1.15.22 with the LookHere 0.1.0 plugin.
  Vencord source: https://github.com/Vendicated/Vencord
  Vencord commit: 69557744dcd57933f60172bb725d8967eb2b1b9f
  Vencord is licensed under GPL-3.0-or-later.
- VencordInstallerCli.exe from the official Vencord Installer project:
  https://github.com/Vencord/Installer (GPL-3.0).
- LookHere plugin files. LookHere is licensed under MIT.
License texts are in payload\licenses.

Notes
-----
- Vencord is a third-party modification for Discord. Use it at your
  own choice.
- The installer needs no internet connection and no admin rights.
- The relay server is not included in this package.
