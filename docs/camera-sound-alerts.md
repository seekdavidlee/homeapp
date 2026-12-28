---
title: Camera sound alerts
description: Configure browser chimes for ONVIF events, with or without video recording.
---

## Play a sound and record the same ONVIF event

1. Open [Actions](http://localhost:5180/actions), select **Add Play Sound action**,
   name it, choose a chime and volume, then **Test sound** and **Save action**.
2. In **Device integrations**, open the saved ONVIF device. Under **Event actions**,
   select its motion topic and the sound action. Set **Playback duration (seconds)**
   from 1 to 300 (default 2) and select **Save event action**. Repeat with the
   same topic and a [Save to Blob action](./event-recordings.md) to record video too.
   Recording quiet time is independent of sound duration.
3. Keep HomeApp open and connected on your laptop. Sound is on by default.
   If the browser blocks autoplay, click anywhere or press a key in HomeApp
   to allow future alerts. [Settings](http://localhost:5180/settings) remembers
   your choice across tabs and browser restarts for this site. Each open tab
   can play alerts, so keep one open to avoid duplicates. Recording continues
   without a browser.

The browser loops or cuts the sound to the selected duration. Motion updates
don't extend it. A motion-end notification rearms the next alert without
stopping playback. A new motion event restarts that sound rather than
overlapping it. Until the camera reports its first motion end, a 30-second
gap between motion notifications also rearms the alert. If the camera reports
that motion is idle on reconnect, the next motion can play an alert again.
Initialization and deletion notifications don't play a sound. Linux Docker
needs no audio device. The classic chime uses HomeApp's generated WAV. The bundled
[Doorbell by frosty ham](https://opengameart.org/content/doorbell) is
[CC0](https://creativecommons.org/publicdomain/zero/1.0/). Both work offline.
