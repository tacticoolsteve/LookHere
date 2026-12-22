LookHere 0.6.9 for Windows x64

This release fixes LookHere staying on Reconnecting although the relay is online. Discord refuses to answer the relay at times, because the relay's hosting provider shares its internet addresses with other customers. LookHere could not find your voice channel until Discord answered again, which could take more than half an hour. The relay now asks Discord through LookHere on your own PC when that happens. The request is encrypted between the relay and Discord, so nobody on the way can read or change it.

If you come from 0.6.7 or older, you also get the fix for calls in which only one of you could point, and LookHere recovers by itself when the relay, your internet or a stream drops out. The changelog has the details.

Everyone in your call should update. Open Updates in LookHere, or exit LookHere from the system tray and start it again.
