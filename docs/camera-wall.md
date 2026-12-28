---
title: Camera wall
description: View live camera feeds and configure camera rotation on the dashboard.
---

## Set up the camera wall

Live video requires an H.264 RTSP stream reachable from the HomeApp host.
[Save your cameras](./device-integrations.md) in **Device integrations**.

The camera wall keeps the main camera visible and cycles through the other
cameras by display name in a second tile. Choose **Set as main camera** on
a saved camera's **Devices** page. Until you choose one, or if the chosen
camera is deleted, the first camera by display name is used. With only one
camera, the second tile is hidden. With two cameras, both stay visible.
When the second tile rotates, its header shows which camera is next and a
progress ring fills until the switch. Both the countdown and rotation pause
while focus is inside the rotating tile and resume when focus leaves.
The next feed starts connecting five seconds before the switch. The current
feed stays visible until the next feed has video; if it is still not ready
five seconds after the countdown ends, rotation skips it. If focus enters
the tile after the countdown ends, the cutoff still applies, but the
dashboard waits for focus to leave before switching or skipping.
In **Settings**, set the rotation interval to **10–60 seconds** (default **30**).
Both settings are shared across dashboard sessions. Narrow screens stack the tiles.

## Open the read-only wall

For a full-width, read-only view without buttons, the sidebar, or the heading, open
<http://localhost:5180/dashboard>, or select **Camera wall** in the home sidebar.
If the wall loses its connection to HomeApp, it shows an inline notice at
the top and tries to reconnect automatically, without a Retry button.
Tab to the rotating camera tile to pause it, and move focus away to resume.
Open a camera's details from **Device integrations** for camera controls.
