---
title: PIN sign-in
description: Require a PIN on a trusted LAN and understand which dashboard content remains public.
---

## Require a PIN on the trusted LAN

Set these in `.env`, or pass that file to [Docker](../README.md#run-with-docker)
using `--env-file .env`:

```dotenv
HOMEAPP_AUTH_PIN=
HOMEAPP_AUTH_SESSION_HOURS=24
```

Replace the empty PIN with 4–6 digits. Leading zeros count. An empty or
omitted PIN leaves authentication disabled; the optional session lifetime is
in whole positive hours and defaults to 24 when omitted. Sign in again after
the session expires, after signing out, or after restarting HomeApp. The
session does not extend with activity. To end it early, open **Settings** and
select **Sign out** at the top.

`/dashboard` remains public, including its live camera feeds, sound, and
calendar. A live wall display keeps running when a PIN session expires or
signs out in another tab. Anyone who can reach it can see its contents. All
other HomeApp pages (including `/`), settings, and recording media require
sign-in when a PIN is configured. The sign-in flow and resources needed for
the wall display remain accessible.

HTTP exposes both the PIN and session cookie to interception. Publish
HomeApp only on a trusted LAN; do not forward its port or expose it to the
internet. Keep the PIN and `.env` out of version control.
