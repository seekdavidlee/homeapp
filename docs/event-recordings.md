---
title: Camera event recordings
description: Save ONVIF event recordings to Azure Blob Storage and review sessions and thumbnails.
---

## Save ONVIF event recordings to Azure Blob Storage

1. Open [Actions](http://localhost:5180/actions) and select **Add Save to Blob action**.
   Enter a name, a private Azure Blob container SAS URL with **Create** and
   **Write** permissions, and an optional folder prefix such as `cameras/front-door`.
2. Open the saved ONVIF device under **Device integrations**. Under **Event
   actions**, choose an **Event trigger**, then pick an existing **Action to run**
   and set **Quiet time (seconds)** before selecting **Save event action**.
   If no events are listed, make the device generate an event first.
   Each case-sensitive ONVIF topic is listed once.
   Initialization and deletion notifications don't trigger recordings.
3. Repeat to assign more actions, or select **Remove** next to a saved event
   action to unassign it. Saving an action for another event replaces its trigger
   on this device only. A device's selected actions share one H.264 recording
   stream. Recording prefers `mainStream`, then the first available H.264
   profile, regardless of the live **Default stream**. Clearing diagnostics
   doesn't remove known event types.

HomeApp records video-only MP4s. The quiet time defaults to 30 seconds and can
be set from 1 to 3,600 seconds per assignment. Each matching event resets the
countdown, so this is not a fixed clip length. To change it later, select the
same event and action again. The recorder starts a new MP4 at the first keyframe
at or after five minutes of continuous recording, or splits sooner if the recording buffer reaches its
size limit. This does not reset the quiet-time countdown.
Finalized clips are staged under `HOMEAPP_DATA_ROOT/action-recordings`
until Azure confirms the upload. Failed uploads are retried, even after restart
or after the action is unassigned. Watch disk space during outages. To rotate
a SAS, edit its action. Pending clips use the saved destination on retry.
SAS URLs are protected using the HomeApp keys. Use localhost or a secure
connection when entering them.

## Browse recording history

Open [Recordings](http://localhost:5180/recordings) to browse the newest six
triggered Save to Blob sessions at a time, or choose **View recordings** on an
action to see its own history. Select a tile to see the camera, event, time,
and all video parts in order. Recording times use the server's local time,
for example `2026-12-20 2:17 PM`. Repeated triggers within the quiet time extend
the same session. Use **Refresh** to check for new sessions or pending uploads.
History starts with new events after upgrading; existing blobs are not imported.
HomeApp stages recording metadata on disk and writes history in the background,
so SQLite locks don't block capture. Queued media keeps its metadata until
upload and a successful history update, allowing retries to rebuild missing
history after a database restore.

## View thumbnails and play recordings

When an event starts a recording, HomeApp stages its first decodable frame
(which can come from the buffered video just before the event) and uploads one
JPEG per session without waiting for the video to finish. The JPEG uses the
same Azure Blob container and folder prefix as the clips, and SQLite keeps
only its location.
The Linux Docker image includes FFmpeg; for a direct installation, install
`ffmpeg` on the application's `PATH` to generate stills. Without it, video
uploads and playback still work. HomeApp keeps staged frames and retries
thumbnail generation and upload; watch disk space if failures persist.
To view uploaded stills or play video, add **Read**
to the action's container SAS while keeping **Create** and **Write**. Existing
upload-only SAS URLs can still upload. HomeApp serves both without exposing
the private SAS to the browser. If the blob is deleted in Azure, or the action
or its original container is no longer available, that media cannot be viewed.
