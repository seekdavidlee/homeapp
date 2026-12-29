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

## Sign in through a trusted HTTPS reverse proxy

If Caddy or another reverse proxy serves HTTPS and connects to HomeApp over
HTTP, set the hostname that users open in their browser and the IP address
that HomeApp sees for its immediate proxy. For Caddy and HomeApp running on
the same machine with a loopback connection, use:

```dotenv
HOMEAPP_DASHBOARD_HOST=homeapp.example.test
HOMEAPP_TRUSTED_PROXY_IP=127.0.0.1
```

```caddyfile
homeapp.example.test {
    tls internal
    reverse_proxy 127.0.0.1:5180
}
```

Use a hostname that resolves to Caddy on your LAN and a TLS certificate
your browsers trust. With `tls internal`, that means trusting Caddy's local CA.
If the proxy runs in another container or on another host, use its stable
IPv4 or IPv6 address as seen by HomeApp, not the browser's address.

The proxy must preserve the browser-facing `Host` header, including any
non-default port, and set `X-Forwarded-Proto` from its own connection to the
browser, replacing any client-supplied value. Caddy does this by default.
HomeApp accepts that forwarded scheme from the configured IP only and still
checks the browser's origin against the scheme and host. It does not use a
forwarded host or client IP, so PIN attempt limits are shared by clients
connecting through the same proxy.

Leave `HOMEAPP_TRUSTED_PROXY_IP` unset or empty for direct LAN access. Only
trust an IP that untrusted clients cannot use to connect to HomeApp. Keep
the proxy and HomeApp restricted to the trusted LAN.
