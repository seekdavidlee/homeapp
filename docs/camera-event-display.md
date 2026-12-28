---
title: Camera event display
description: Show a camera temporarily on the full-width dashboard when an ONVIF event fires.
---

## Show a camera on the dashboard when an ONVIF event fires

1. Open [Actions](http://localhost:5180/actions), select **Add Show Camera on
   Dashboard action**, and set a **Display duration** from 5 to 60 seconds.
2. In **Device integrations**, open a saved ONVIF device. Under **Event actions**,
   select one of its reported events and the saved action.
3. Keep the full-width [`/dashboard`](http://localhost:5180/dashboard) open.
   The event's live camera appears in a centered dialog over the dashboard.
   The countdown shows when camera rotation will resume. Press **Escape** to
   dismiss the dialog sooner. A newer matching event takes
   over and starts its own countdown. Repeated updates from the same motion
   event don't restart the countdown.
   If the camera already has a player on the dashboard, the dialog reuses it
   instead of opening a second connection.
