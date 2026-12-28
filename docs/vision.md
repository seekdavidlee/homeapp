---
title: HomeApp Vision person detection
description: Set up optional person detection and assign event actions to RTSP cameras.
---

## Start the optional HomeApp Vision service on Ubuntu

HomeApp runs independently of Vision. To trigger RTSP camera actions when
a person is detected, follow the [Vision setup guide](../vision/README.md).
Save and test the connection in **Actions > HomeApp Vision**. In
**Device integrations**, open a saved RTSP camera and choose **Person detected**
under **Event actions**, then select any saved action and save the assignment.
The same action can also be used with an ONVIF event on another camera.
Each camera shows its minimum confidence (default 60%). Select **Edit** next to
the percentage to change it, then select **Save confidence**. HomeApp samples
every two seconds while actions are assigned and pauses during fixed-duration recordings.
