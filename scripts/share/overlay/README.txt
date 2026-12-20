LookHere 0.1.0 desktop overlay (Windows)
========================================

This optional helper shows LookHere pointers over the application
window or monitor that the streamer shares. It runs on top of other
windows and lets all mouse clicks pass through to the app below.

Install the main LookHere package first. The overlay needs the
LookHere plugin. The overlay works for the streamer (Windows desktop
Discord only). Viewers do not need it.

Install
-------
1. Unzip this whole archive into a folder.
2. Double-click "Install Overlay.cmd".
   It copies LookHereOverlay.exe to:
   %LOCALAPPDATA%\LookHere\LookHereOverlay.exe
3. In Discord, start a stream. Open your stream menu and turn on
   "Desktop overlay".
   You can also turn on "Auto-launch desktop overlay" in
   Settings > Vencord > LookHere.

Use the "Overlay monitor" setting to pick the monitor when the
overlay cannot find the shared app window. Monitor 1 is the primary
monitor.

Limits
------
- Windows 10/11 (64-bit) with Discord desktop only.
- Exclusive full-screen games and protected content can cover or
  block the overlay.
- The overlay covers one shared window or one monitor. Pointers
  outside that area are clipped.
- To remove the overlay, run "Uninstall LookHere.cmd" in the main
  LookHere package. It removes the overlay exe too.
