---
title: ONVIF and RTSP device integrations
description: Add and manage cameras, choose default streams, and save snapshots.
---

## Manage device integrations

Choose **Device integrations** on the dashboard or open
<http://localhost:5180/integrations>.

1. Choose ONVIF or RTSP and enter a display name.
2. For ONVIF, enter a private LAN IP address or a full HTTP or HTTPS device
   service URL. The default path is `/onvif/device_service`. For RTSP, enter
   the full stream URL, such as `rtsp://192.168.1.20:554/live`.
3. ONVIF requires a username and password or verification code. For RTSP,
   enter credentials only if the stream requires them. To remove saved RTSP
   credentials, edit the device and clear both fields.
4. Select **Save device**. Use the left navigation to reopen a device for
   H.264 live video, snapshots, logs or **Edit device**. The integration type
   cannot be changed after saving; add a new device to use a different type.
5. On a saved ONVIF device, choose **Default stream** below the live video.
   The choice saves immediately and applies to live video in both dashboard
   views and device details. **Automatic**
   prefers `subStream` when available, then the first H.264 stream. The tile also
   uses automatic selection if the saved stream is no longer available.
6. To remove an integration, open the saved device and choose **Delete device**,
   then **Confirm delete**. HomeApp removes its credentials, logs, observed
   event topics, and action assignments from the live database. Shared actions,
   saved recordings, and existing backups are kept. If the device or its default
   stream changed in another session, reload the page before confirming again.

## Save camera snapshots

Open a saved camera's details and select **Save snapshot** to download a JPEG
to the viewing device.

## Monitor cameras and manage logs

HomeApp monitors saved ONVIF cameras even when no browser is open. Direct RTSP
connections run while viewing video or while Vision actions are assigned.
Recent logs survive restarts.
Clearing a log removes that category for the selected device for all viewers.
If SQLite is temporarily locked, existing monitors keep running and HomeApp
retries the configuration refresh automatically.

The default Windows location is `%LOCALAPPDATA%\HomeApp`. Docker stores the
database and keys under `/data/integrations` in the mounted volume. Restrict
access to both and back them up together. Anyone with dashboard access can
change devices. HTTP does not protect passwords in transit. Keep the dashboard
on localhost or a trusted network. See the [SQLite migration design](./database-migrations.md).
